namespace DotNetCloud.Core.Server.Tests.Services;

/// <summary>
/// Deterministic <see cref="TimeProvider"/> for tests: time only moves when
/// <see cref="Advance"/> is called, and timers fire when their due time is reached.
/// </summary>
internal sealed class ManualTimeProvider : TimeProvider
{
    private readonly object _gate = new();
    private readonly List<ManualTimer> _timers = [];
    private DateTimeOffset _now;

    public ManualTimeProvider(DateTimeOffset start) => _now = start;

    public override DateTimeOffset GetUtcNow()
    {
        lock (_gate)
        {
            return _now;
        }
    }

    public void Advance(TimeSpan delta)
    {
        List<ManualTimer> due = [];
        lock (_gate)
        {
            _now += delta;
            foreach (var timer in _timers.ToList())
            {
                if (timer.IsDue(_now))
                {
                    due.Add(timer);
                }
            }

            foreach (var timer in due)
            {
                _timers.Remove(timer);
            }
        }

        foreach (var timer in due)
        {
            timer.Fire();
        }
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new ManualTimer(this, callback, state);
        lock (_gate)
        {
            timer.SetDue(dueTime, _now);
            if (!timer.IsDisabled)
            {
                _timers.Add(timer);
            }
        }

        return timer;
    }

    internal void Remove(ManualTimer timer)
    {
        lock (_gate)
        {
            _timers.Remove(timer);
        }
    }

    internal void ScheduleIfActive(ManualTimer timer)
    {
        lock (_gate)
        {
            if (!timer.IsDisabled && !_timers.Contains(timer))
            {
                _timers.Add(timer);
            }
        }
    }

    internal sealed class ManualTimer : ITimer
    {
        private readonly ManualTimeProvider _owner;
        private readonly TimerCallback _callback;
        private readonly object? _state;
        private bool _disposed;
        private DateTimeOffset _dueAt = DateTimeOffset.MaxValue;

        public ManualTimer(ManualTimeProvider owner, TimerCallback callback, object? state)
        {
            _owner = owner;
            _callback = callback;
            _state = state;
        }

        public bool IsDisabled => _dueAt == DateTimeOffset.MaxValue;

        public void SetDue(TimeSpan dueTime, DateTimeOffset now)
        {
            _dueAt = dueTime == Timeout.InfiniteTimeSpan
                ? DateTimeOffset.MaxValue
                : now + dueTime;
        }

        public bool IsDue(DateTimeOffset now) => !IsDisabled && _dueAt <= now;

        public void Fire()
        {
            if (_disposed)
            {
                return;
            }

            _dueAt = DateTimeOffset.MaxValue;
            _callback(_state);
        }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            if (_disposed)
            {
                return false;
            }

            lock (_owner._gate)
            {
                SetDue(dueTime, _owner._now);
            }

            _owner.ScheduleIfActive(this);
            return true;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _owner.Remove(this);
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
