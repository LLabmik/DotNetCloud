// Licensed under the Apache License, Version 2.0.

using System.Runtime.InteropServices;
using DotNetCloud.Client.Core.Api;
using DotNetCloud.Client.Core.LocalState;
using DotNetCloud.Client.Core.Platform.Windows.CfApi;
using DotNetCloud.Client.Core.Transfer;
using DotNetCloud.Client.Core.VirtualFiles;
using Microsoft.Extensions.Logging;

namespace DotNetCloud.Client.Core.Platform.Windows;

/// <summary>
/// Manages Cloud Filter API callbacks for the <see cref="CloudFilterSyncProvider"/>.
/// Callbacks are invoked by Windows on arbitrary threads when the file system
/// needs data or wants to notify the sync provider of file system events.
/// </summary>
public sealed class CloudFilterCallbacks : IDisposable
{
    private readonly IChunkedTransferClient _chunkedTransfer;
    private readonly ILocalStateDb _localStateDb;
    private readonly VirtualFileSettings _settings;
    private readonly ILogger<CloudFilterCallbacks> _logger;

    /// <summary>Per-file hydration locks to prevent duplicate concurrent hydration.</summary>
    private readonly Dictionary<string, SemaphoreSlim> _hydrationLocks = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lockGate = new();

    /// <summary>
    /// GCHandle pinned to keep the native callback delegates alive.
    /// Must remain alive for the lifetime of the sync root connection.
    /// </summary>
    private GCHandle _callbacksHandle;

    /// <summary>Path to the SQLite local state database for hydration state tracking.</summary>
    private string? _dbPath;

    /// <summary>Sync root path for constructing full file paths in callbacks.</summary>
    private string? _syncRootPath;

    private bool _disposed;
    /// <summary>
    /// Initializes a new instance of <see cref="CloudFilterCallbacks"/>.
    /// </summary>
    public CloudFilterCallbacks(
        IChunkedTransferClient chunkedTransfer,
        ILocalStateDb localStateDb,
        VirtualFileSettings settings,
        ILogger<CloudFilterCallbacks> logger)
    {
        _chunkedTransfer = chunkedTransfer;
        _localStateDb = localStateDb;
        _settings = settings;
        _logger = logger;
    }

    /// <summary>
    /// Sets the database path and sync root path for callback hydration lookups.
    /// Called by <see cref="CloudFilterSyncProvider.InitializeAsync"/> after registration.
    /// </summary>
    public void SetContextPaths(string dbPath, string syncRootPath)
    {
        _dbPath = dbPath;
        _syncRootPath = syncRootPath;
    }

    /// <summary>
    /// Gets the callback registration table to pass to <see cref="CfApiNative.CfConnectSyncRoot"/>.
    /// Every callback goes through <see cref="Guard"/> so a managed exception can never escape into
    /// native code (which would fail-fast the process) or leave pending IO unanswered.
    /// </summary>
    public CF_CALLBACK_REGISTRATION[] GetCallbackRegistrationTable()
    {
        CF_CALLBACK fetchDataCallback = (ref CF_CALLBACK_INFO i, ref CF_CALLBACK_PARAMETERS p) =>
            Guard("FETCH_DATA", i, p, HandleFetchData);
        CF_CALLBACK validateDataCallback = (ref CF_CALLBACK_INFO i, ref CF_CALLBACK_PARAMETERS p) =>
            Guard("VALIDATE_DATA", i, p, HandleValidateData);
        CF_CALLBACK fetchPlaceholdersCallback = (ref CF_CALLBACK_INFO i, ref CF_CALLBACK_PARAMETERS p) =>
            Guard("FETCH_PLACEHOLDERS", i, p, HandleFetchPlaceholders);
        CF_CALLBACK cancelFetchCallback = (ref CF_CALLBACK_INFO i, ref CF_CALLBACK_PARAMETERS p) =>
            Guard("CANCEL_FETCH_DATA", i, p, HandleCancelFetchData);
        CF_CALLBACK notifyOpenCallback = (ref CF_CALLBACK_INFO i, ref CF_CALLBACK_PARAMETERS p) =>
            Guard("NOTIFY_FILE_OPEN_COMPLETION", i, p, HandleFileOpenCompleted);
        CF_CALLBACK notifyCloseCallback = (ref CF_CALLBACK_INFO i, ref CF_CALLBACK_PARAMETERS p) =>
            Guard("NOTIFY_FILE_CLOSE_COMPLETION", i, p, HandleFileCloseCompleted);
        CF_CALLBACK notifyDehydrateCallback = (ref CF_CALLBACK_INFO i, ref CF_CALLBACK_PARAMETERS p) =>
            Guard("NOTIFY_DEHYDRATE", i, p, HandleDehydrate);
        CF_CALLBACK notifyDehydrateCompletionCallback = (ref CF_CALLBACK_INFO i, ref CF_CALLBACK_PARAMETERS p) =>
            Guard("NOTIFY_DEHYDRATE_COMPLETION", i, p, HandleDehydrateCompleted);
        CF_CALLBACK notifyDeleteCallback = (ref CF_CALLBACK_INFO i, ref CF_CALLBACK_PARAMETERS p) =>
            Guard("NOTIFY_DELETE", i, p, HandleDelete);
        CF_CALLBACK notifyDeleteCompletionCallback = (ref CF_CALLBACK_INFO i, ref CF_CALLBACK_PARAMETERS p) =>
            Guard("NOTIFY_DELETE_COMPLETION", i, p, HandleDeleteCompleted);
        CF_CALLBACK notifyRenameCallback = (ref CF_CALLBACK_INFO i, ref CF_CALLBACK_PARAMETERS p) =>
            Guard("NOTIFY_RENAME", i, p, HandleRename);
        CF_CALLBACK notifyRenameCompletionCallback = (ref CF_CALLBACK_INFO i, ref CF_CALLBACK_PARAMETERS p) =>
            Guard("NOTIFY_RENAME_COMPLETION", i, p, HandleRenameCompleted);

        // Keep the delegates alive for the lifetime of the sync root connection — native code
        // holds the function pointers handed out below.
        _callbacksHandle = GCHandle.Alloc(
            new Delegate[]
            {
                fetchDataCallback, validateDataCallback, fetchPlaceholdersCallback, cancelFetchCallback,
                notifyOpenCallback, notifyCloseCallback, notifyDehydrateCallback, notifyDehydrateCompletionCallback,
                notifyDeleteCallback, notifyDeleteCompletionCallback, notifyRenameCallback, notifyRenameCompletionCallback,
            },
            GCHandleType.Normal);

        return
        [
            new CF_CALLBACK_REGISTRATION { Type = CF_CALLBACK_TYPE.FETCH_DATA, Callback = Marshal.GetFunctionPointerForDelegate(fetchDataCallback) },
            new CF_CALLBACK_REGISTRATION { Type = CF_CALLBACK_TYPE.VALIDATE_DATA, Callback = Marshal.GetFunctionPointerForDelegate(validateDataCallback) },
            new CF_CALLBACK_REGISTRATION { Type = CF_CALLBACK_TYPE.FETCH_PLACEHOLDERS, Callback = Marshal.GetFunctionPointerForDelegate(fetchPlaceholdersCallback) },
            new CF_CALLBACK_REGISTRATION { Type = CF_CALLBACK_TYPE.CANCEL_FETCH_DATA, Callback = Marshal.GetFunctionPointerForDelegate(cancelFetchCallback) },
            new CF_CALLBACK_REGISTRATION { Type = CF_CALLBACK_TYPE.NOTIFY_FILE_OPEN_COMPLETION, Callback = Marshal.GetFunctionPointerForDelegate(notifyOpenCallback) },
            new CF_CALLBACK_REGISTRATION { Type = CF_CALLBACK_TYPE.NOTIFY_FILE_CLOSE_COMPLETION, Callback = Marshal.GetFunctionPointerForDelegate(notifyCloseCallback) },
            new CF_CALLBACK_REGISTRATION { Type = CF_CALLBACK_TYPE.NOTIFY_DEHYDRATE, Callback = Marshal.GetFunctionPointerForDelegate(notifyDehydrateCallback) },
            new CF_CALLBACK_REGISTRATION { Type = CF_CALLBACK_TYPE.NOTIFY_DEHYDRATE_COMPLETION, Callback = Marshal.GetFunctionPointerForDelegate(notifyDehydrateCompletionCallback) },
            new CF_CALLBACK_REGISTRATION { Type = CF_CALLBACK_TYPE.NOTIFY_DELETE, Callback = Marshal.GetFunctionPointerForDelegate(notifyDeleteCallback) },
            new CF_CALLBACK_REGISTRATION { Type = CF_CALLBACK_TYPE.NOTIFY_DELETE_COMPLETION, Callback = Marshal.GetFunctionPointerForDelegate(notifyDeleteCompletionCallback) },
            new CF_CALLBACK_REGISTRATION { Type = CF_CALLBACK_TYPE.NOTIFY_RENAME, Callback = Marshal.GetFunctionPointerForDelegate(notifyRenameCallback) },
            new CF_CALLBACK_REGISTRATION { Type = CF_CALLBACK_TYPE.NOTIFY_RENAME_COMPLETION, Callback = Marshal.GetFunctionPointerForDelegate(notifyRenameCompletionCallback) },

            // Terminator (CF_CALLBACK_REGISTRATION_END)
            new CF_CALLBACK_REGISTRATION { Type = CF_CALLBACK_TYPE.NONE, Callback = IntPtr.Zero },
        ];
    }

    /// <summary>
    /// Runs a callback handler, turning any managed exception into a log entry plus — for the
    /// callbacks the platform blocks on — a failure acknowledgement. An exception escaping a
    /// native callback fails-fast the process, and an unanswered callback leaves pending IO hung.
    /// </summary>
    private void Guard(
        string callbackType,
        CF_CALLBACK_INFO callbackInfo,
        CF_CALLBACK_PARAMETERS callbackParameters,
        Action<CF_CALLBACK_INFO, CF_CALLBACK_PARAMETERS> handler)
    {
        try
        {
            handler(callbackInfo, callbackParameters);
        }
        catch (Exception ex)
        {
            try
            {
                _logger.LogError(
                    ex,
                    "Cloud Filter callback {CallbackType} failed for {Path}.",
                    callbackType,
                    Marshal.PtrToStringUni(callbackInfo.NormalizedPath));

                SendFailureAcknowledgement(callbackType, callbackInfo);
            }
            catch
            {
                // Nothing may escape a callback into native code.
            }
        }
    }

    /// <summary>
    /// Answers the platform with a failure status after a handler threw, so the caller is not left
    /// waiting for the callback timeout.
    /// </summary>
    private void SendFailureAcknowledgement(string callbackType, in CF_CALLBACK_INFO callbackInfo)
    {
        switch (callbackType)
        {
            case "FETCH_DATA":
                CompleteTransfer(
                    callbackInfo.ConnectionKey, callbackInfo.TransferKey, CfHResult.STATUS_UNSUCCESSFUL, IntPtr.Zero, 0, 0);
                break;

            case "VALIDATE_DATA":
                ExecuteAckData(callbackInfo, CfHResult.STATUS_UNSUCCESSFUL, 0, 0);
                break;

            case "FETCH_PLACEHOLDERS":
                ExecuteTransferPlaceholders(
                    callbackInfo, IntPtr.Zero, 0, CfHResult.STATUS_UNSUCCESSFUL, Marshal.PtrToStringUni(callbackInfo.NormalizedPath));
                break;

            case "NOTIFY_DEHYDRATE":
                ExecuteAckDehydrate(callbackInfo, CfHResult.STATUS_UNSUCCESSFUL);
                break;

            case "NOTIFY_DELETE":
                ExecuteAckSimple(callbackInfo, CF_OPERATION_TYPE.ACK_DELETE, CfHResult.STATUS_UNSUCCESSFUL);
                break;

            case "NOTIFY_RENAME":
                ExecuteAckSimple(callbackInfo, CF_OPERATION_TYPE.ACK_RENAME, CfHResult.STATUS_UNSUCCESSFUL);
                break;

            default:
                break;
        }
    }

    /// <summary>
    /// Handles FETCH_DATA callbacks — downloads content for a cloud-only file and transfers it
    /// via CfExecute TRANSFER_DATA.
    /// </summary>
    private void HandleFetchData(CF_CALLBACK_INFO callbackInfo, CF_CALLBACK_PARAMETERS callbackParameters)
    {
        // Snapshot everything needed after the callback returns — native pointers are only
        // valid for the duration of the callback.
        var connectionKey = callbackInfo.ConnectionKey;
        var transferKey = callbackInfo.TransferKey;
        var fullPath = Marshal.PtrToStringUni(callbackInfo.NormalizedPath);
        var nodeId = TryGetNodeIdFromIdentity(callbackInfo.FileIdentity, callbackInfo.FileIdentityLength);
        var fileSize = callbackInfo.FileSize;
        var fetchData = callbackParameters.Anonymous.FetchData;

        // The range a failure response must describe so pending IO is failed rather than left hanging.
        var failLength = fetchData.RequiredLength > 0
            ? fetchData.RequiredLength
            : Math.Max(0, fileSize - (fetchData.RequiredFileOffset > 0 ? fetchData.RequiredFileOffset : 0));

        if (string.IsNullOrEmpty(fullPath))
        {
            _logger.LogWarning("FETCH_DATA callback received with empty path.");
            CompleteTransfer(connectionKey, transferKey, CfHResult.STATUS_UNSUCCESSFUL, IntPtr.Zero, 0, failLength);
            return;
        }

        _logger.LogDebug(
            "FETCH_DATA callback for {Path} (offset={Offset}, length={Length})",
            fullPath, fetchData.RequiredFileOffset, fetchData.RequiredLength);

        var fileLock = GetFileLock(fullPath);
        _ = Task.Run(async () =>
        {
            var acquired = false;
            var answered = false;
            try
            {
                // Acquiring and releasing the per-file lock must stay inside the guarded region:
                // after Dispose the semaphore may be gone, and a throw here would leave the
                // platform waiting for a transfer that never completes.
                acquired = await TryAcquireFileLockAsync(fileLock).ConfigureAwait(false);
                if (!acquired)
                {
                    CompleteTransfer(connectionKey, transferKey, CfHResult.STATUS_UNSUCCESSFUL, IntPtr.Zero, 0, failLength);
                    return;
                }

                answered = await HydrateFileAsync(fullPath, connectionKey, transferKey, nodeId, fetchData, fileSize)
                    .ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to hydrate {Path}", fullPath);

                // Only answer the platform if the transfer was not completed already — a second
                // TRANSFER_DATA for the same transfer key is rejected and the first answer stands.
                if (!answered)
                    CompleteTransfer(connectionKey, transferKey, CfHResult.STATUS_UNSUCCESSFUL, IntPtr.Zero, 0, failLength);
            }
            finally
            {
                if (acquired)
                {
                    try
                    { fileLock.Release(); }
                    catch (ObjectDisposedException)
                    { /* shutting down */ }
                }
            }
        });
    }

    /// <summary>
    /// Waits for the per-file hydration lock. Returns <c>false</c> once the callbacks object is
    /// disposed, so a queued hydration answers the platform instead of blocking.
    /// </summary>
    private async Task<bool> TryAcquireFileLockAsync(SemaphoreSlim fileLock)
    {
        if (_disposed)
            return false;

        try
        {
            await fileLock.WaitAsync().ConfigureAwait(false);
            return true;
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
    }

    /// <summary>
    /// Handles VALIDATE_DATA callbacks — acknowledges validation to Windows via ACK_DATA.
    /// </summary>
    private void HandleValidateData(CF_CALLBACK_INFO callbackInfo, CF_CALLBACK_PARAMETERS callbackParameters)
    {
        var fullPath = Marshal.PtrToStringUni(callbackInfo.NormalizedPath);
        var validateData = callbackParameters.Anonymous.ValidateData;
        _logger.LogDebug("VALIDATE_DATA callback for {Path}", fullPath);

        ExecuteAckData(callbackInfo, CfHResult.S_OK, validateData.RequiredFileOffset, validateData.RequiredLength);
    }

    /// <summary>
    /// Acknowledges a data range via CfExecute ACK_DATA (validation, or a failure answer).
    /// </summary>
    private void ExecuteAckData(in CF_CALLBACK_INFO callbackInfo, int completionStatus, long offset, long length)
    {
        var opInfo = CreateOperationInfo(callbackInfo, CF_OPERATION_TYPE.ACK_DATA);
        var opParams = new CF_OPERATION_PARAMETERS
        {
            ParamSize = ParamSizeFor<CF_OPERATION_PARAM_ACK_DATA>(),
            Anonymous = new CF_OPERATION_PARAM_UNION
            {
                AckData = new CF_OPERATION_PARAM_ACK_DATA
                {
                    Flags = 0,
                    CompletionStatus = completionStatus,
                    Offset = offset,
                    Length = length,
                },
            },
        };

        LogAckResult("ACK_DATA", CfApiNative.CfExecute(in opInfo, ref opParams), null);
    }

    /// <summary>
    /// Handles FETCH_PLACEHOLDERS callbacks. The platform asks for the contents of a placeholder
    /// directory when it enumerates the directory or resolves a name underneath it (for example
    /// when an application creates a file directly in the sync root). Answering with an empty
    /// batch told the platform the directory had no children, and creating a file at the
    /// sync-root top level then failed with ERROR_CANT_RESOLVE_FILENAME (0x80070781). Respond
    /// with the directory's actual entries so the answer matches what is on disk.
    /// </summary>
    private void HandleFetchPlaceholders(CF_CALLBACK_INFO callbackInfo, CF_CALLBACK_PARAMETERS callbackParameters)
    {
        // The callback must return promptly — CfExecute TRANSFER_PLACEHOLDERS is issued from a
        // worker task, and the per-entry node-id lookups await the state DB instead of blocking a
        // Cloud Filter thread with .GetResult().
        var connectionKey = callbackInfo.ConnectionKey;
        var transferKey = callbackInfo.TransferKey;
        var fullPath = Marshal.PtrToStringUni(callbackInfo.NormalizedPath);
        _logger.LogDebug("FETCH_PLACEHOLDERS callback for {Path}", fullPath);

        _ = Task.Run(async () =>
        {
            var allocatedPointers = new List<IntPtr>();
            try
            {
                var entries = await BuildPlaceholderTransferEntriesAsync(fullPath, allocatedPointers).ConfigureAwait(false);

                var structSize = Marshal.SizeOf<CF_PLACEHOLDER_CREATE_INFO>();
                var arrayPtr = IntPtr.Zero;
                if (entries.Count > 0)
                {
                    arrayPtr = Marshal.AllocHGlobal(structSize * entries.Count);
                    allocatedPointers.Add(arrayPtr);
                    for (var i = 0; i < entries.Count; i++)
                        Marshal.StructureToPtr(entries[i], arrayPtr + (i * structSize), false);
                }

                ExecuteTransferPlaceholders(connectionKey, transferKey, arrayPtr, entries.Count, CfHResult.S_OK, fullPath);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "FETCH_PLACEHOLDERS failed for {Path}.", fullPath);

                // Never leave the platform waiting on a callback answer.
                ExecuteTransferPlaceholders(connectionKey, transferKey, IntPtr.Zero, 0, CfHResult.STATUS_UNSUCCESSFUL, fullPath);
            }
            finally
            {
                foreach (var pointer in allocatedPointers)
                    Marshal.FreeHGlobal(pointer);
            }
        });
    }

    /// <summary>
    /// Answers a FETCH_PLACEHOLDERS request via CfExecute TRANSFER_PLACEHOLDERS.
    /// </summary>
    private void ExecuteTransferPlaceholders(
        in CF_CALLBACK_INFO callbackInfo, IntPtr placeholderArray, int placeholderCount, int completionStatus, string? fullPath)
        => ExecuteTransferPlaceholders(
            callbackInfo.ConnectionKey, callbackInfo.TransferKey, placeholderArray, placeholderCount, completionStatus, fullPath);

    /// <summary>
    /// Answers a FETCH_PLACEHOLDERS request via CfExecute TRANSFER_PLACEHOLDERS.
    /// </summary>
    private void ExecuteTransferPlaceholders(
        long connectionKey, long transferKey, IntPtr placeholderArray, int placeholderCount, int completionStatus, string? fullPath)
    {
        var opInfo = new CF_OPERATION_INFO
        {
            StructSize = (uint)Marshal.SizeOf<CF_OPERATION_INFO>(),
            Type = CF_OPERATION_TYPE.TRANSFER_PLACEHOLDERS,
            ConnectionKey = connectionKey,
            TransferKey = transferKey,
            CorrelationVector = IntPtr.Zero,
        };

        var opParams = new CF_OPERATION_PARAMETERS
        {
            ParamSize = ParamSizeFor<CF_OPERATION_PARAM_TRANSFER_PLACEHOLDERS>(),
            Anonymous = new CF_OPERATION_PARAM_UNION
            {
                TransferPlaceholders = new CF_OPERATION_PARAM_TRANSFER_PLACEHOLDERS
                {
                    Flags = 0,
                    CompletionStatus = completionStatus,
                    PlaceholderTotalCount = placeholderCount,
                    PlaceholderArray = placeholderArray,
                    PlaceholderCount = (uint)placeholderCount,
                    EntriesProcessed = 0,
                },
            },
        };

        var hResult = CfApiNative.CfExecute(in opInfo, ref opParams);
        if (hResult < 0)
        {
            _logger.LogWarning(
                "CfExecute TRANSFER_PLACEHOLDERS returned HRESULT=0x{HResult:X8} for {Path}", hResult, fullPath);
        }
    }

    /// <summary>
    /// Builds placeholder transfer entries from the entries currently on disk in
    /// <paramref name="directoryPath"/>. The node identity stored in the state DB becomes the
    /// placeholder's file identity — the same identity <see cref="CloudFilterSyncProvider"/>
    /// writes when it creates placeholders from the server tree.
    /// </summary>
    private async Task<List<CF_PLACEHOLDER_CREATE_INFO>> BuildPlaceholderTransferEntriesAsync(
        string? directoryPath, List<IntPtr> allocatedPointers)
    {
        var entries = new List<CF_PLACEHOLDER_CREATE_INFO>();
        if (string.IsNullOrEmpty(directoryPath) || !Directory.Exists(directoryPath))
            return entries;

        foreach (var entryPath in Directory.EnumerateFileSystemEntries(directoryPath))
        {
            try
            {
                var attributes = File.GetAttributes(entryPath);
                var isDirectory = (attributes & FileAttributes.Directory) != 0;
                var name = Path.GetFileName(entryPath);
                if (string.IsNullOrEmpty(name))
                    continue;

                var namePtr = Marshal.StringToHGlobalUni(name);
                allocatedPointers.Add(namePtr);

                var nodeId = Guid.Empty;
                if (_dbPath is not null)
                {
                    try
                    {
                        var record = await _localStateDb
                            .GetFileRecordAsync(_dbPath, entryPath, CancellationToken.None)
                            .ConfigureAwait(false);
                        nodeId = record?.NodeId ?? Guid.Empty;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogDebug(ex, "Could not look up node id for {Path}.", entryPath);
                    }
                }

                var identityPtr = IntPtr.Zero;
                uint identityLength = 0;
                if (nodeId != Guid.Empty)
                {
                    var identityBytes = nodeId.ToByteArray();
                    identityPtr = Marshal.AllocHGlobal(identityBytes.Length);
                    Marshal.Copy(identityBytes, 0, identityPtr, identityBytes.Length);
                    allocatedPointers.Add(identityPtr);
                    identityLength = (uint)identityBytes.Length;
                }

                var lastWrite = File.GetLastWriteTimeUtc(entryPath);
                var creation = File.GetCreationTimeUtc(entryPath);

                var flags = CF_PLACEHOLDER_CREATE_FLAGS.MARK_IN_SYNC;
                if (isDirectory)
                    flags |= CF_PLACEHOLDER_CREATE_FLAGS.DISABLE_ON_DEMAND_POPULATION;

                entries.Add(new CF_PLACEHOLDER_CREATE_INFO
                {
                    RelativeFileName = namePtr,
                    FsMetadata = new CF_FS_METADATA
                    {
                        CreationTime = creation.ToFileTime(),
                        LastAccessTime = lastWrite.ToFileTime(),
                        LastWriteTime = lastWrite.ToFileTime(),
                        ChangeTime = lastWrite.ToFileTime(),
                        FileAttributes = isDirectory ? (uint)FileAttributes.Directory : (uint)FileAttributes.Normal,
                        FileSize = isDirectory ? 0 : new FileInfo(entryPath).Length,
                    },
                    FileIdentity = identityPtr,
                    FileIdentityLength = identityLength,
                    Flags = flags,
                    Result = 0,
                    CreateUsn = 0,
                });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogDebug(ex, "Skipping entry {Path} in FETCH_PLACEHOLDERS.", entryPath);
            }
        }

        return entries;
    }

    /// <summary>
    /// Handles CANCEL_FETCH_DATA callbacks.
    /// </summary>
    private void HandleCancelFetchData(CF_CALLBACK_INFO callbackInfo, CF_CALLBACK_PARAMETERS callbackParameters)
    {
        var fullPath = Marshal.PtrToStringUni(callbackInfo.NormalizedPath);
        _logger.LogDebug("CANCEL_FETCH_DATA callback for {Path}", fullPath);
    }

    /// <summary>Handles NOTIFY_FILE_OPEN_COMPLETION.</summary>
    private void HandleFileOpenCompleted(CF_CALLBACK_INFO callbackInfo, CF_CALLBACK_PARAMETERS callbackParameters)
        => LogNotification("NOTIFY_FILE_OPEN_COMPLETION", ref callbackInfo);

    /// <summary>Handles NOTIFY_FILE_CLOSE_COMPLETION.</summary>
    private void HandleFileCloseCompleted(CF_CALLBACK_INFO callbackInfo, CF_CALLBACK_PARAMETERS callbackParameters)
        => LogNotification("NOTIFY_FILE_CLOSE_COMPLETION", ref callbackInfo);

    /// <summary>
    /// Handles NOTIFY_DEHYDRATE. The user operation is blocked until the provider acknowledges,
    /// so the platform is answered via CfExecute ACK_DEHYDRATE.
    /// </summary>
    private void HandleDehydrate(CF_CALLBACK_INFO callbackInfo, CF_CALLBACK_PARAMETERS callbackParameters)
    {
        var fullPath = Marshal.PtrToStringUni(callbackInfo.NormalizedPath);
        _logger.LogDebug("Notification callback NOTIFY_DEHYDRATE for {Path}", fullPath);

        ExecuteAckDehydrate(callbackInfo, CfHResult.S_OK);
    }

    /// <summary>
    /// Acknowledges a dehydration via CfExecute ACK_DEHYDRATE (success, or a failure answer).
    /// </summary>
    private void ExecuteAckDehydrate(in CF_CALLBACK_INFO callbackInfo, int completionStatus)
    {
        var opInfo = CreateOperationInfo(callbackInfo, CF_OPERATION_TYPE.ACK_DEHYDRATE);
        var opParams = new CF_OPERATION_PARAMETERS
        {
            ParamSize = ParamSizeFor<CF_OPERATION_PARAM_ACK_DEHYDRATE>(),
            Anonymous = new CF_OPERATION_PARAM_UNION
            {
                AckDehydrate = new CF_OPERATION_PARAM_ACK_DEHYDRATE
                {
                    Flags = 0,
                    CompletionStatus = completionStatus,
                    FileIdentity = callbackInfo.FileIdentity,
                    FileIdentityLength = callbackInfo.FileIdentityLength,
                },
            },
        };

        LogAckResult("ACK_DEHYDRATE", CfApiNative.CfExecute(in opInfo, ref opParams), null);
    }

    /// <summary>Handles NOTIFY_DEHYDRATE_COMPLETION.</summary>
    private void HandleDehydrateCompleted(CF_CALLBACK_INFO callbackInfo, CF_CALLBACK_PARAMETERS callbackParameters)
        => LogNotification("NOTIFY_DEHYDRATE_COMPLETION", ref callbackInfo);

    /// <summary>
    /// Handles NOTIFY_DELETE. The deletion is blocked until the provider acknowledges via
    /// CfExecute ACK_DELETE — without the acknowledgement a local delete hangs. This callback is
    /// also the only place files-on-demand mode sees a local deletion (local change scanning is
    /// skipped there), so the server deletion is queued from here.
    /// </summary>
    private void HandleDelete(CF_CALLBACK_INFO callbackInfo, CF_CALLBACK_PARAMETERS callbackParameters)
    {
        var fullPath = Marshal.PtrToStringUni(callbackInfo.NormalizedPath);
        _logger.LogDebug("Notification callback NOTIFY_DELETE for {Path}", fullPath);

        ExecuteAckSimple(callbackInfo, CF_OPERATION_TYPE.ACK_DELETE, CfHResult.S_OK);

        var nodeId = TryGetNodeIdFromIdentity(callbackInfo.FileIdentity, callbackInfo.FileIdentityLength);
        if (nodeId == Guid.Empty || _dbPath is null || string.IsNullOrEmpty(fullPath))
            return;

        var dbPath = _dbPath;
        _ = Task.Run(async () =>
        {
            try
            {
                await _localStateDb.QueueOperationAsync(
                    dbPath, new PendingDelete { LocalPath = fullPath, NodeId = nodeId }, CancellationToken.None);
                _logger.LogDebug("Queued server deletion for {Path} (NodeId={NodeId}).", fullPath, nodeId);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not queue server deletion for {Path}.", fullPath);
            }
        });
    }

    /// <summary>Handles NOTIFY_DELETE_COMPLETION.</summary>
    private void HandleDeleteCompleted(CF_CALLBACK_INFO callbackInfo, CF_CALLBACK_PARAMETERS callbackParameters)
        => LogNotification("NOTIFY_DELETE_COMPLETION", ref callbackInfo);

    /// <summary>
    /// Handles NOTIFY_RENAME. The rename is blocked until the provider acknowledges via
    /// CfExecute ACK_RENAME.
    /// </summary>
    private void HandleRename(CF_CALLBACK_INFO callbackInfo, CF_CALLBACK_PARAMETERS callbackParameters)
    {
        var fullPath = Marshal.PtrToStringUni(callbackInfo.NormalizedPath);
        _logger.LogDebug("Notification callback NOTIFY_RENAME for {Path}", fullPath);

        ExecuteAckSimple(callbackInfo, CF_OPERATION_TYPE.ACK_RENAME, CfHResult.S_OK);
    }

    /// <summary>Handles NOTIFY_RENAME_COMPLETION.</summary>
    private void HandleRenameCompleted(CF_CALLBACK_INFO callbackInfo, CF_CALLBACK_PARAMETERS callbackParameters)
        => LogNotification("NOTIFY_RENAME_COMPLETION", ref callbackInfo);

    /// <summary>
    /// Acknowledges a delete or rename (both take only a completion status) via CfExecute.
    /// </summary>
    private void ExecuteAckSimple(in CF_CALLBACK_INFO callbackInfo, CF_OPERATION_TYPE operationType, int completionStatus)
    {
        var isDelete = operationType == CF_OPERATION_TYPE.ACK_DELETE;
        var opInfo = CreateOperationInfo(callbackInfo, operationType);
        var opParams = new CF_OPERATION_PARAMETERS
        {
            ParamSize = isDelete ? ParamSizeFor<CF_OPERATION_PARAM_ACK_DELETE>() : ParamSizeFor<CF_OPERATION_PARAM_ACK_RENAME>(),
            Anonymous = isDelete
                ? new CF_OPERATION_PARAM_UNION
                {
                    AckDelete = new CF_OPERATION_PARAM_ACK_DELETE
                    {
                        Flags = 0,
                        CompletionStatus = completionStatus,
                    },
                }
                : new CF_OPERATION_PARAM_UNION
                {
                    AckRename = new CF_OPERATION_PARAM_ACK_RENAME
                    {
                        Flags = 0,
                        CompletionStatus = completionStatus,
                    },
                },
        };

        LogAckResult(isDelete ? "ACK_DELETE" : "ACK_RENAME", CfApiNative.CfExecute(in opInfo, ref opParams), null);
    }

    private static CF_OPERATION_INFO CreateOperationInfo(
        in CF_CALLBACK_INFO callbackInfo, CF_OPERATION_TYPE type) => new()
    {
        StructSize = (uint)Marshal.SizeOf<CF_OPERATION_INFO>(),
        Type = type,
        ConnectionKey = callbackInfo.ConnectionKey,
        TransferKey = callbackInfo.TransferKey,
        CorrelationVector = IntPtr.Zero,
    };

    private void LogAckResult(string operation, int hResult, string? fullPath)
    {
        if (hResult < 0)
        {
            _logger.LogWarning(
                "CfExecute {Operation} returned HRESULT=0x{HResult:X8} for {Path}", operation, hResult, fullPath);
        }
    }

    private void LogNotification(string callbackType, ref CF_CALLBACK_INFO callbackInfo)
    {
        var fullPath = Marshal.PtrToStringUni(callbackInfo.NormalizedPath);
        _logger.LogDebug("Notification callback {CallbackType} for {Path}", callbackType, fullPath);
    }

    /// <summary>
    /// Extracts the node id that was stored in the placeholder's file identity bytes.
    /// </summary>
    private static Guid TryGetNodeIdFromIdentity(IntPtr fileIdentity, uint fileIdentityLength)
    {
        if (fileIdentity == IntPtr.Zero || fileIdentityLength < 16)
            return Guid.Empty;

        var bytes = new byte[16];
        Marshal.Copy(fileIdentity, bytes, 0, 16);
        return new Guid(bytes);
    }

    /// <summary>
    /// Downloads the requested range of file content and transfers it to the placeholder via
    /// CfExecute TRANSFER_DATA. Returns <c>true</c> when the transfer was answered (success or a
    /// platform-visible failure); <c>false</c> means nothing was sent and the caller must answer.
    /// </summary>
    private async Task<bool> HydrateFileAsync(
        string fullPath,
        long connectionKey,
        long transferKey,
        Guid nodeId,
        CF_CALLBACK_PARAM_FETCH_DATA fetchData,
        long fileSize)
    {
        // The range Windows asked for. A negative offset/length means "from the start" / "to EOF".
        var offset = Math.Max(0, fetchData.RequiredFileOffset);
        var requestedLength = fetchData.RequiredLength < 0
            ? Math.Max(0, fileSize - offset)
            : fetchData.RequiredLength;

        LocalFileRecord? record = null;

        if (nodeId == Guid.Empty && _dbPath != null)
        {
            record = await _localStateDb.GetFileRecordAsync(_dbPath, fullPath).ConfigureAwait(false);
            nodeId = record?.NodeId ?? Guid.Empty;
        }

        if (nodeId == Guid.Empty)
        {
            _logger.LogWarning("FETCH_DATA: no tracked node for {Path}", fullPath);
            CompleteTransfer(connectionKey, transferKey, CfHResult.STATUS_UNSUCCESSFUL, IntPtr.Zero, 0, requestedLength);
            return true;
        }

        using var contentStream = await _chunkedTransfer.DownloadAsync(
            nodeId,
            cancellationToken: CancellationToken.None).ConfigureAwait(false);

        if (contentStream == null)
        {
            _logger.LogWarning("FETCH_DATA: download returned null for {Path}", fullPath);
            CompleteTransfer(connectionKey, transferKey, CfHResult.STATUS_UNSUCCESSFUL, IntPtr.Zero, 0, requestedLength);
            return true;
        }

        // Only the requested range is buffered: with progressive hydration the platform asks for a
        // window at a time, and buffering the whole file per window made peak memory (and the
        // amount of re-read work) proportional to the file size instead of to the request.
        var data = await ReadRangeAsync(contentStream, offset, requestedLength).ConfigureAwait(false);

        if (data.Length == 0)
        {
            // Nothing could be read at that offset — fail the range explicitly rather than
            // acknowledging fewer bytes than the platform asked for.
            _logger.LogWarning(
                "FETCH_DATA: could not read {Offset}+{Length} for {Path} (read {Read} bytes).",
                offset, requestedLength, fullPath, data.Length);
            CompleteTransfer(connectionKey, transferKey, CfHResult.STATUS_UNSUCCESSFUL, IntPtr.Zero, offset, requestedLength);
            return true;
        }

        var dataHandle = GCHandle.Alloc(data, GCHandleType.Pinned);
        try
        {
            var hResult = CompleteTransfer(
                connectionKey, transferKey, CfHResult.S_OK, dataHandle.AddrOfPinnedObject(), offset, data.Length);
            if (hResult < 0)
            {
                _logger.LogError("CfExecute TRANSFER_DATA failed with HRESULT=0x{HResult:X8} for {Path}", hResult, fullPath);
                return true;
            }

            _logger.LogInformation("Hydrated {Path} (offset={Offset}, length={Length})", fullPath, offset, data.Length);
        }
        finally
        {
            dataHandle.Free();
        }

        // Bookkeeping runs after the transfer is complete: a failure here must not re-answer the
        // already acknowledged transfer.
        if (_dbPath != null)
        {
            try
            {
                record ??= await _localStateDb.GetFileRecordAsync(_dbPath, fullPath).ConfigureAwait(false);
                if (record != null)
                {
                    record.HydrationState = HydrationState.Hydrated;
                    await _localStateDb.UpsertFileRecordAsync(_dbPath, record).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Could not record hydration state for {Path}.", fullPath);
            }
        }

        return true;
    }

    /// <summary>
    /// Reads <paramref name="length"/> bytes starting at <paramref name="offset"/> from
    /// <paramref name="stream"/>. Uses seeking when the stream allows it, otherwise reads and
    /// discards the leading bytes. Memory use is bounded by the requested length, never the file
    /// size. Returns fewer bytes only when the stream ends early.
    /// </summary>
    private static async Task<byte[]> ReadRangeAsync(Stream stream, long offset, long length)
    {
        if (length <= 0)
            return [];

        if (stream.CanSeek)
        {
            if (stream.Length - offset <= 0)
                return [];

            stream.Seek(offset, SeekOrigin.Begin);
        }
        else
        {
            var skipBuffer = new byte[81920];
            var remaining = offset;
            while (remaining > 0)
            {
                var toRead = (int)Math.Min(skipBuffer.Length, remaining);
                var read = await stream.ReadAsync(skipBuffer.AsMemory(0, toRead)).ConfigureAwait(false);
                if (read == 0)
                    return [];

                remaining -= read;
            }
        }

        var buffer = new byte[length];
        var total = 0;
        while (total < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total)).ConfigureAwait(false);
            if (read == 0)
                break;

            total += read;
        }

        return total == buffer.Length ? buffer : buffer[..total];
    }

    /// <summary>
    /// Completes a FETCH_DATA request via CfExecute TRANSFER_DATA.
    /// </summary>
    private int CompleteTransfer(
        long connectionKey, long transferKey, int completionStatus, IntPtr buffer, long offset, long length)
    {
        var opInfo = new CF_OPERATION_INFO
        {
            StructSize = (uint)Marshal.SizeOf<CF_OPERATION_INFO>(),
            Type = CF_OPERATION_TYPE.TRANSFER_DATA,
            ConnectionKey = connectionKey,
            TransferKey = transferKey,
            CorrelationVector = IntPtr.Zero,
        };

        var opParams = new CF_OPERATION_PARAMETERS
        {
            ParamSize = ParamSizeFor<CF_OPERATION_PARAM_TRANSFER_DATA>(),
            Anonymous = new CF_OPERATION_PARAM_UNION
            {
                TransferData = new CF_OPERATION_PARAM_TRANSFER_DATA
                {
                    Flags = 0,
                    CompletionStatus = completionStatus,
                    Buffer = buffer,
                    Offset = offset,
                    Length = length,
                },
            },
        };

        return CfApiNative.CfExecute(in opInfo, ref opParams);
    }

    /// <summary>
    /// Computes the exact ParamSize for a CF_OPERATION_PARAMETERS union member:
    /// offset of the union + size of the member struct (required by CfExecute).
    /// </summary>
    private static uint ParamSizeFor<T>()
        => (uint)(Marshal.OffsetOf<CF_OPERATION_PARAMETERS>(nameof(CF_OPERATION_PARAMETERS.Anonymous)).ToInt32()
                  + Marshal.SizeOf<T>());

    private SemaphoreSlim GetFileLock(string relativePath)
    {
        lock (_lockGate)
        {
            if (!_hydrationLocks.TryGetValue(relativePath, out var semaphore))
            {
                semaphore = new SemaphoreSlim(1, 1);
                _hydrationLocks[relativePath] = semaphore;
            }

            return semaphore;
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        if (_callbacksHandle.IsAllocated)
            _callbacksHandle.Free();

        // The per-file semaphores are deliberately NOT disposed: a queued hydration task may still
        // be waiting on one and would otherwise fault with ObjectDisposedException and never answer
        // the platform. Clearing the map lets them be collected together with the tasks.
        lock (_lockGate)
        {
            _hydrationLocks.Clear();
        }
    }
}
