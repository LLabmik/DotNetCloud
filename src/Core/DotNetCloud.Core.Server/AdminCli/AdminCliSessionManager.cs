using System.Diagnostics;
using System.Text;
using System.Text.Json;
using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Capabilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DotNetCloud.Core.Server.AdminCli;

/// <summary>Summary of a session for API responses.</summary>
public sealed record AdminCliSessionSummary(
    Guid SessionId,
    string CommandLine,
    string Risk,
    string State,
    long LastSeq,
    int? ExitCode,
    long? DurationMs,
    DateTime StartedAtUtc,
    DateTime? FinishedAtUtc);

/// <summary>A buffered SSE event for a session.</summary>
public sealed record AdminCliStreamEvent(long Seq, string Json);

/// <summary>Outcome of starting a command.</summary>
public sealed record AdminCliStartResult(
    bool Success,
    AdminCliSessionSummary? Session,
    string? ErrorCode,
    string? ErrorMessage)
{
    /// <summary>Creates a failure result.</summary>
    public static AdminCliStartResult Fail(string code, string message) => new(false, null, code, message);

    /// <summary>Creates a success result.</summary>
    public static AdminCliStartResult Ok(AdminCliSessionSummary session) => new(true, session, null, null);
}

/// <summary>
/// Owns all Admin CLI sessions. Processes are detached from HTTP/SSE requests, survive browser
/// disconnects, stream output into a per-session ring buffer + rotating log file, and finish
/// independently of clients.
/// </summary>
public sealed class AdminCliSessionManager
{
    private static readonly JsonSerializerOptions EventJsonOptions = new(JsonSerializerDefaults.Web);

    private readonly AdminCliOptions _options;
    private readonly AdminCliConfirmationService _confirmations;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly AdminCliOutputLog _outputLog;
    private readonly ILogger<AdminCliSessionManager> _logger;
    private readonly object _gate = new();
    private readonly Dictionary<Guid, AdminCliSession> _sessions = new();
    private readonly Dictionary<Guid, Guid> _userSessionIds = new();

    /// <summary>Initializes a new instance of the <see cref="AdminCliSessionManager"/> class.</summary>
    public AdminCliSessionManager(
        AdminCliOptions options,
        AdminCliConfirmationService confirmations,
        IServiceScopeFactory scopeFactory,
        AdminCliOutputLog outputLog,
        ILogger<AdminCliSessionManager> logger)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _confirmations = confirmations ?? throw new ArgumentNullException(nameof(confirmations));
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _outputLog = outputLog ?? throw new ArgumentNullException(nameof(outputLog));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>Starts a validated command for an administrator.</summary>
    public async Task<AdminCliStartResult> StartAsync(
        Guid userId,
        IReadOnlyList<string> roles,
        AdminCliParseResult parsed,
        string? confirmToken,
        CancellationToken cancellationToken = default)
    {
        if (!parsed.Success || parsed.Definition is null)
        {
            return AdminCliStartResult.Fail("INVALID_COMMAND", parsed.Error ?? "Invalid command.");
        }

        var availability = AdminCliEnvironment.GetAvailability(_options);
        if (!availability.Enabled)
        {
            return AdminCliStartResult.Fail("DISABLED", availability.Reason ?? "Admin CLI is disabled.");
        }

        if (!availability.Available || string.IsNullOrWhiteSpace(availability.CliPath))
        {
            return AdminCliStartResult.Fail("CLI_UNAVAILABLE", availability.Reason ?? "The dotnetcloud CLI binary is not available.");
        }

        if (parsed.Definition.Risk == AdminCliCommandRisk.Destructive
            && !_confirmations.TryConsume(userId, parsed.DisplayCommand, confirmToken))
        {
            return AdminCliStartResult.Fail("CONFIRMATION_REQUIRED", "This destructive command requires a confirmation token from the confirmation dialog.");
        }

        AdminCliSession session;
        lock (_gate)
        {
            // Reject while another command runs for this admin; a finished session is dismissed.
            if (_userSessionIds.TryGetValue(userId, out var existingId)
                && _sessions.TryGetValue(existingId, out var existing))
            {
                if (!existing.IsFinished)
                {
                    return AdminCliStartResult.Fail("SESSION_ACTIVE", "A command is already running. Wait for it to finish or cancel it first.");
                }

                _sessions.Remove(existing.Id);
                existing.Dispose();
            }

            var runningCount = _sessions.Values.Count(s => !s.IsFinished);
            if (runningCount >= Math.Max(1, _options.MaxConcurrentSessions))
            {
                return AdminCliStartResult.Fail("TOO_MANY_SESSIONS", "Too many Admin CLI sessions are running. Try again shortly.");
            }

            session = new AdminCliSession(userId, roles.ToArray(), parsed.Definition, parsed.DisplayCommand, parsed.Arguments, _options, _outputLog, _scopeFactory, _logger);
            _sessions[session.Id] = session;
            _userSessionIds[userId] = session.Id;
        }

        // Record history + audit start before spawning so failures are visible.
        await session.BeginAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            var startInfo = AdminCliEnvironment.CreateStartInfo(availability.CliPath, parsed.Arguments, _options, out _);
            session.StartProcess(startInfo);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to start Admin CLI process.");
            await session.FailToStartAsync("The dotnetcloud CLI process could not be started: " + ex.Message, cancellationToken).ConfigureAwait(false);
            return AdminCliStartResult.Fail("SPAWN_FAILED", "The dotnetcloud CLI process could not be started.");
        }

        return AdminCliStartResult.Ok(session.ToSummary());
    }

    /// <summary>Gets the current (running or finished-awaiting-dismissal) session for an admin.</summary>
    public AdminCliSessionSummary? GetCurrent(Guid userId)
    {
        lock (_gate)
        {
            if (_userSessionIds.TryGetValue(userId, out var sessionId)
                && _sessions.TryGetValue(sessionId, out var session))
            {
                return session.ToSummary();
            }
        }

        return null;
    }

    /// <summary>Gets a session if it belongs to the specified user.</summary>
    public AdminCliSessionSummary? GetOwnedSession(Guid userId, Guid sessionId)
    {
        lock (_gate)
        {
            return _sessions.TryGetValue(sessionId, out var session) && session.UserId == userId
                ? session.ToSummary()
                : null;
        }
    }

    /// <summary>Gets buffered events after a sequence number.</summary>
    public IReadOnlyList<AdminCliStreamEvent> GetEventsAfter(Guid sessionId, long afterSeq)
    {
        var session = Find(sessionId);
        return session?.GetEventsAfter(afterSeq) ?? [];
    }

    /// <summary>Waits until the session receives new events/finishes, the timeout elapses, or cancelled.</summary>
    public async Task<bool> WaitForChangeAsync(Guid sessionId, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var session = Find(sessionId);
        if (session is null)
        {
            return false;
        }

        return await session.WaitForChangeAsync(timeout, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Registers a new active SSE reader, superseding any previous reader.</summary>
    public CancellationTokenSource RegisterReader(Guid sessionId, CancellationToken requestAborted)
    {
        var session = Find(sessionId);
        var cts = CancellationTokenSource.CreateLinkedTokenSource(requestAborted);
        if (session is not null)
        {
            session.SwapReader(cts);
        }

        return cts;
    }

    /// <summary>Unregisters an SSE reader token source.</summary>
    public void UnregisterReader(Guid sessionId, CancellationTokenSource cts)
    {
        var session = Find(sessionId);
        session?.ReleaseReader(cts);
        cts.Dispose();
    }

    /// <summary>Sends a line of input to a running session.</summary>
    public async Task<(bool Success, string? Error)> SendInputAsync(Guid userId, Guid sessionId, string? text, CancellationToken cancellationToken = default)
    {
        var session = Find(sessionId);
        if (session is null || session.UserId != userId)
        {
            return (false, "Session not found.");
        }

        if (session.IsFinished)
        {
            return (false, "The command has already finished.");
        }

        var value = text ?? string.Empty;
        if (value.Length > 2048)
        {
            return (false, "Input is too long.");
        }

        if (value.Any(c => char.IsControl(c) && c != '\t'))
        {
            return (false, "Input contains control characters.");
        }

        var written = await session.WriteInputAsync(value, cancellationToken).ConfigureAwait(false);
        return written ? (true, null) : (false, "The command is no longer accepting input.");
    }

    /// <summary>Requests cancellation of a running session.</summary>
    public async Task<(bool Success, string? Error)> CancelAsync(Guid userId, Guid sessionId)
    {
        var session = Find(sessionId);
        if (session is null || session.UserId != userId)
        {
            return (false, "Session not found.");
        }

        if (session.IsFinished)
        {
            return (true, null);
        }

        await session.CancelAsync().ConfigureAwait(false);
        return (true, null);
    }

    /// <summary>Dismisses a finished session, or cancels and dismisses a running one.</summary>
    public async Task<bool> CloseAsync(Guid userId, Guid sessionId)
    {
        AdminCliSession? session;
        lock (_gate)
        {
            if (!_sessions.TryGetValue(sessionId, out session) || session.UserId != userId)
            {
                return false;
            }

            if (!session.IsFinished)
            {
                // Leave it in the registry so the exit handler finalizes history/audit; remove after.
                _ = Task.Run(async () =>
                {
                    await session.CancelAsync().ConfigureAwait(false);
                    for (var i = 0; i < 100 && !session.IsFinished; i++)
                    {
                        await Task.Delay(100).ConfigureAwait(false);
                    }

                    Remove(sessionId);
                });
                return true;
            }

            _sessions.Remove(sessionId);
            if (_userSessionIds.TryGetValue(userId, out var mapped) && mapped == sessionId)
            {
                _userSessionIds.Remove(userId);
            }
        }

        session.Dispose();
        return true;
    }

    /// <summary>Kills sessions that exceeded idle/max-runtime limits and prunes old finished sessions.</summary>
    public async Task SweepAsync()
    {
        List<AdminCliSession> sessions;
        lock (_gate)
        {
            sessions = _sessions.Values.ToList();
        }

        var now = DateTime.UtcNow;
        foreach (var session in sessions)
        {
            if (session.IsFinished)
            {
                if (session.FinishedAtUtc is { } finished
                    && now - finished > TimeSpan.FromMinutes(Math.Max(1, _options.FinishedSessionRetentionMinutes)))
                {
                    Remove(session.Id);
                    session.Dispose();
                }

                continue;
            }

            var idleLimit = TimeSpan.FromMinutes(Math.Max(1, _options.IdleTimeoutMinutes));
            if (now - session.LastActivityUtc > idleLimit)
            {
                await session.TimeoutAsync("IdleTimeout").ConfigureAwait(false);
                continue;
            }

            if (_options.MaxRuntimeMinutes > 0
                && now - session.StartedAtUtc > TimeSpan.FromMinutes(_options.MaxRuntimeMinutes))
            {
                await session.TimeoutAsync("MaxRuntime").ConfigureAwait(false);
            }
        }
    }

    /// <summary>Kills every running session (application shutdown).</summary>
    public async Task ShutdownAsync()
    {
        List<AdminCliSession> sessions;
        lock (_gate)
        {
            sessions = _sessions.Values.ToList();
        }

        foreach (var session in sessions)
        {
            if (!session.IsFinished)
            {
                await session.TimeoutAsync("Shutdown").ConfigureAwait(false);
            }

            session.Dispose();
        }

        lock (_gate)
        {
            _sessions.Clear();
            _userSessionIds.Clear();
        }
    }

    /// <summary>Kills a deleted user's session and clears their history.</summary>
    public async Task HandleUserDeletedAsync(Guid userId)
    {
        AdminCliSession? session = null;
        lock (_gate)
        {
            if (_userSessionIds.TryGetValue(userId, out var sessionId)
                && _sessions.TryGetValue(sessionId, out var found))
            {
                session = found;
            }
        }

        if (session is not null && !session.IsFinished)
        {
            await session.TimeoutAsync("UserDeleted").ConfigureAwait(false);
        }

        try
        {
            using var scope = _scopeFactory.CreateScope();
            var history = scope.ServiceProvider.GetRequiredService<AdminCliHistoryService>();
            await history.ClearAsync(userId).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to clear Admin CLI history for deleted user.");
        }
    }

    /// <summary>Marks stale history rows as interrupted (startup).</summary>
    public async Task ReconcileHistoryAsync()
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var history = scope.ServiceProvider.GetRequiredService<AdminCliHistoryService>();
            await history.MarkInterruptedAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to reconcile Admin CLI history on startup.");
        }
    }

    private AdminCliSession? Find(Guid sessionId)
    {
        lock (_gate)
        {
            return _sessions.TryGetValue(sessionId, out var session) ? session : null;
        }
    }

    private void Remove(Guid sessionId)
    {
        lock (_gate)
        {
            if (_sessions.TryGetValue(sessionId, out var session))
            {
                _sessions.Remove(sessionId);
                if (_userSessionIds.TryGetValue(session.UserId, out var mapped) && mapped == sessionId)
                {
                    _userSessionIds.Remove(session.UserId);
                }

                session.Dispose();
            }
        }
    }

    /// <summary>One running or finished command session.</summary>
    private sealed class AdminCliSession : IDisposable
    {
        private readonly AdminCliOptions _options;
        private readonly AdminCliOutputLog _outputLog;
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger _logger;
        private readonly AdminCliProcessRunner _runner = new();
        private readonly AdminCliAnsiTokenizer _stdoutTokenizer = new();
        private readonly AdminCliAnsiTokenizer _stderrTokenizer = new();
        private readonly List<BufferedEvent> _events = [];
        private readonly SemaphoreSlim _changed = new(0, 1);
        private readonly Stopwatch _stopwatch = Stopwatch.StartNew();
        private readonly object _stateGate = new();

        private CancellationTokenSource? _activeReader;
        private CancellationTokenSource? _pendingPromptTimer;
        private readonly StringBuilder _pendingLine = new();
        private int _ringBytes;
        private Guid? _historyEntryId;
        private bool _hasPartialLine;
        private bool _cancelRequested;
        private bool _timedOut;
        private bool _completing;
        private string _interruptStatus = "Cancelled";
        private bool _disposed;

        public AdminCliSession(
            Guid userId,
            string[] roles,
            AdminCliCommandDefinition definition,
            string commandLine,
            IReadOnlyList<string> arguments,
            AdminCliOptions options,
            AdminCliOutputLog outputLog,
            IServiceScopeFactory scopeFactory,
            ILogger logger)
        {
            Id = Guid.CreateVersion7();
            UserId = userId;
            Roles = roles;
            Definition = definition;
            CommandLine = commandLine;
            Arguments = arguments;
            _options = options;
            _outputLog = outputLog;
            _scopeFactory = scopeFactory;
            _logger = logger;
            StartedAtUtc = DateTime.UtcNow;
            LastActivityUtc = StartedAtUtc;
            State = "running";
            Status = "Running";

            _runner.OutputReceived += OnOutput;
        }

        public Guid Id { get; }
        public Guid UserId { get; }
        public string[] Roles { get; }
        public AdminCliCommandDefinition Definition { get; }
        public string CommandLine { get; }
        public IReadOnlyList<string> Arguments { get; }
        public DateTime StartedAtUtc { get; }
        public DateTime? FinishedAtUtc { get; private set; }
        public DateTime LastActivityUtc { get; private set; }
        public bool IsFinished { get; private set; }
        public int? ExitCode { get; private set; }
        public long? DurationMs { get; private set; }
        public string State { get; private set; }
        public string Status { get; private set; }
        public long LastSeq { get; private set; }

        public AdminCliSessionSummary ToSummary()
        {
            lock (_stateGate)
            {
                return new AdminCliSessionSummary(
                    Id, CommandLine, Definition.Risk.ToString(), State, LastSeq,
                    ExitCode, DurationMs, StartedAtUtc, FinishedAtUtc);
            }
        }

        public async Task BeginAsync(CancellationToken cancellationToken)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var history = scope.ServiceProvider.GetRequiredService<AdminCliHistoryService>();
                var entryId = await history.RecordStartAsync(UserId, CommandLine, Definition.Risk.ToString(), cancellationToken).ConfigureAwait(false);
                _historyEntryId = entryId;
                await AuditAsync(scope, $"Admin CLI command started: {CommandLine}").ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to record Admin CLI session start.");
            }
        }

        public void StartProcess(System.Diagnostics.ProcessStartInfo startInfo)
        {
            _ = Task.Run(async () =>
            {
                int exitCode;
                try
                {
                    exitCode = await _runner.RunAsync(startInfo).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Admin CLI process failed.");
                    await CompleteAsync(exitCode: null, status: _cancelRequested ? "Cancelled" : "Failed").ConfigureAwait(false);
                    return;
                }

                var status = ExitStatus(exitCode);
                await CompleteAsync(exitCode, status).ConfigureAwait(false);
            });
        }

        public async Task FailToStartAsync(string message, CancellationToken cancellationToken)
        {
            _logger.LogWarning("Admin CLI process failed to start: {Reason}", message);
            await CompleteAsync(exitCode: null, status: "Failed").ConfigureAwait(false);
        }

        public IReadOnlyList<AdminCliStreamEvent> GetEventsAfter(long afterSeq)
        {
            lock (_stateGate)
            {
                var result = new List<AdminCliStreamEvent>();

                // Events were evicted by the ring buffer since the client's last sequence: report the
                // gap so a reconnecting client does not silently miss output.
                if (_events.Count > 0 && afterSeq + 1 < _events[0].Seq)
                {
                    var gapSeq = _events[0].Seq - 1;
                    var gapJson = JsonSerializer.Serialize(new Dictionary<string, object?>
                    {
                        ["type"] = "output",
                        ["seq"] = gapSeq,
                        ["stream"] = "stdout",
                        ["segments"] = new[]
                        {
                            new Dictionary<string, object?>
                            {
                                ["text"] = "[earlier output trimmed]\n",
                                ["css"] = "cli-system"
                            }
                        }
                    }, EventJsonOptions);
                    result.Add(new AdminCliStreamEvent(gapSeq, gapJson));
                }

                result.AddRange(_events
                    .Where(e => e.Seq > afterSeq)
                    .Select(e => new AdminCliStreamEvent(e.Seq, e.Json)));
                return result;
            }
        }

        public async Task<bool> WaitForChangeAsync(TimeSpan timeout, CancellationToken cancellationToken)
        {
            try
            {
                var signaled = await _changed.WaitAsync(timeout, cancellationToken).ConfigureAwait(false);
                return signaled;
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            catch (ObjectDisposedException)
            {
                return false;
            }
        }

        public void SwapReader(CancellationTokenSource readerCts)
        {
            CancellationTokenSource? previous;
            lock (_stateGate)
            {
                previous = _activeReader;
                _activeReader = readerCts;
            }

            try
            {
                previous?.Cancel();
            }
            catch
            {
                // Ignore.
            }
        }

        public void ReleaseReader(CancellationTokenSource readerCts)
        {
            lock (_stateGate)
            {
                if (ReferenceEquals(_activeReader, readerCts))
                {
                    _activeReader = null;
                }
            }
        }

        public async Task<bool> WriteInputAsync(string text, CancellationToken cancellationToken)
        {
            LastActivityUtc = DateTime.UtcNow;
            lock (_stateGate)
            {
                CancelPromptTimer();
                _hasPartialLine = false;
                if (!IsFinished && State == "waiting")
                {
                    // Will emit a status event below via SetStateCore outside lock.
                }
            }

            SetState("running");
            return await _runner.WriteInputAsync(text, cancellationToken).ConfigureAwait(false);
        }

        public async Task CancelAsync()
        {
            lock (_stateGate)
            {
                _cancelRequested = true;
            }

            await _runner.CancelAsync().ConfigureAwait(false);
        }

        public async Task TimeoutAsync(string reason)
        {
            lock (_stateGate)
            {
                if (IsFinished)
                {
                    return;
                }

                _timedOut = true;
                _cancelRequested = true;
                _interruptStatus = reason is "Shutdown" or "UserDeleted" ? "Interrupted" : "TimedOut";
            }

            await _runner.CancelAsync().ConfigureAwait(false);
        }

        private string ExitStatus(int exitCode)
        {
            if (_timedOut)
            {
                return _interruptStatus;
            }

            if (_cancelRequested)
            {
                return "Cancelled";
            }

            return exitCode == 0 ? "Completed" : "Failed";
        }

        private async Task CompleteAsync(int? exitCode, string status)
        {
            lock (_stateGate)
            {
                if (IsFinished || _completing)
                {
                    return;
                }

                _completing = true;
            }

            var durationMs = _stopwatch.ElapsedMilliseconds;

            // Persist history + audit before publishing the exited state so callers that observe
            // "exited" can immediately read the finalized history row.
            try
            {
                using var scope = _scopeFactory.CreateScope();
                if (_historyEntryId is { } entryId)
                {
                    var history = scope.ServiceProvider.GetRequiredService<AdminCliHistoryService>();
                    await history.RecordFinishAsync(entryId, status, exitCode, durationMs).ConfigureAwait(false);
                    await history.PruneAsync(UserId, _options.HistoryMaxEntries).ConfigureAwait(false);
                }

                var description = exitCode is { } code
                    ? $"Admin CLI command {status} (exit {code}): {CommandLine}"
                    : $"Admin CLI command {status}: {CommandLine}";
                await AuditAsync(scope, description).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to finalize Admin CLI session records.");
            }

            lock (_stateGate)
            {
                IsFinished = true;
                ExitCode = exitCode;
                DurationMs = durationMs;
                FinishedAtUtc = DateTime.UtcNow;
                Status = status;
                State = "exited";
            }

            CancelPromptTimer();
            AppendEvent("exited", ("exitCode", exitCode), ("durationMs", durationMs), ("status", status));
            SignalChange();
        }

        private void OnOutput(string stream, string chunk)
        {
            LastActivityUtc = DateTime.UtcNow;
            var tokenizer = stream == "stderr" ? _stderrTokenizer : _stdoutTokenizer;
            var segments = tokenizer.Feed(chunk);

            UpdatePartialLine(chunk);

            if (segments.Count > 0)
            {
                var cleaned = string.Concat(segments.Select(s => s.Text));
                _outputLog.Append(Id, cleaned);

                var payload = segments.Select(s => new { text = s.Text, css = s.CssClass }).ToArray();
                AppendEvent("output", ("stream", stream), ("segments", payload));
                SignalChange();
            }

            SchedulePromptCheck();
        }

        private void UpdatePartialLine(string chunk)
        {
            lock (_stateGate)
            {
                foreach (var c in chunk)
                {
                    if (c == '\n' || c == '\r')
                    {
                        _pendingLine.Clear();
                        _hasPartialLine = false;
                    }
                    else if (!char.IsControl(c))
                    {
                        if (_pendingLine.Length < 2048)
                        {
                            _pendingLine.Append(c);
                        }

                        _hasPartialLine = true;
                    }
                }
            }
        }

        private void SchedulePromptCheck()
        {
            lock (_stateGate)
            {
                if (IsFinished)
                {
                    return;
                }

                CancelPromptTimer();

                if (!_hasPartialLine)
                {
                    if (State == "waiting")
                    {
                        State = "running";
                        var seq = AppendEventLocked("status", ("state", "running"));
                        SignalChange();
                        _ = seq;
                    }

                    return;
                }

                _pendingPromptTimer = new CancellationTokenSource();
                var token = _pendingPromptTimer.Token;
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await Task.Delay(300, token).ConfigureAwait(false);
                        lock (_stateGate)
                        {
                            if (IsFinished || !_hasPartialLine)
                            {
                                return;
                            }
                        }

                        SetState("waiting");
                    }
                    catch (OperationCanceledException)
                    {
                        // Superseded by new output or input.
                    }
                });
            }
        }

        private void CancelPromptTimer()
        {
            try
            {
                _pendingPromptTimer?.Cancel();
                _pendingPromptTimer?.Dispose();
            }
            catch
            {
                // Ignore.
            }

            _pendingPromptTimer = null;
        }

        private void SetState(string state)
        {
            bool changed;
            lock (_stateGate)
            {
                if (IsFinished || State == state)
                {
                    return;
                }

                State = state;
                changed = true;
            }

            if (changed)
            {
                AppendEvent("status", ("state", state));
                SignalChange();
            }
        }

        private void AppendEvent(string type, params (string Name, object? Value)[] fields)
        {
            lock (_stateGate)
            {
                AppendEventLocked(type, fields);
            }
        }

        private long AppendEventLocked(string type, params (string Name, object? Value)[] fields)
        {
            var seq = ++LastSeq;
            var payload = new Dictionary<string, object?>
            {
                ["type"] = type,
                ["seq"] = seq
            };
            foreach (var (name, value) in fields)
            {
                payload[name] = value;
            }

            var json = JsonSerializer.Serialize(payload, EventJsonOptions);
            var bytes = Encoding.UTF8.GetByteCount(json);
            _events.Add(new BufferedEvent(seq, json, bytes));
            _ringBytes += bytes;

            var cap = Math.Max(4096, _options.OutputRingBufferBytes);
            while (_events.Count > 1 && _ringBytes > cap)
            {
                _ringBytes -= _events[0].Bytes;
                _events.RemoveAt(0);
            }

            return seq;
        }

        private void SignalChange()
        {
            try
            {
                if (_changed.CurrentCount == 0)
                {
                    _changed.Release();
                }
            }
            catch (SemaphoreFullException)
            {
                // Already signaled.
            }
            catch (ObjectDisposedException)
            {
                // Session disposed.
            }
        }

        private async Task AuditAsync(IServiceScope scope, string description)
        {
            try
            {
                var audit = scope.ServiceProvider.GetRequiredService<IAuditLogger>();
                await audit.LogAsync(new AuditEntry
                {
                    Caller = new CallerContext(UserId, Roles, CallerType.User),
                    ModuleId = "dotnetcloud.core",
                    Action = AuditAction.AdminCliCommand,
                    EntityType = "AdminCliSession",
                    EntityId = Id,
                    Description = description
                }).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to write Admin CLI audit entry.");
            }
        }

        public void Dispose()
        {
            lock (_stateGate)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                IsFinished = true;
                CancelPromptTimer();
            }

            _runner.OutputReceived -= OnOutput;
            _runner.DisposeProcess();
            _changed.Dispose();
        }

        private sealed record BufferedEvent(long Seq, string Json, int Bytes);
    }
}
