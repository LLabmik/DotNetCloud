// Licensed under the Apache License, Version 2.0.

using System.Runtime.InteropServices;

namespace DotNetCloud.Client.Core.Platform.Windows.CfApi;

#pragma warning disable SA1310 // Field names may contain underscores (Win32 API conventions)

/// <summary>Sync root registration flags (CF_REGISTER_FLAGS).</summary>
[Flags]
public enum CF_REGISTER_FLAGS : uint
{
    /// <summary>No flags.</summary>
    NONE = 0x00000000,

    /// <summary>Update an existing registration.</summary>
    UPDATE = 0x00000001,

    /// <summary>Disable on-demand population on the root.</summary>
    DISABLE_ON_DEMAND_POPULATION_ON_ROOT = 0x00000002,

    /// <summary>Mark the root in sync.</summary>
    MARK_IN_SYNC_ON_ROOT = 0x00000004,
}

/// <summary>Flags for CfConnectSyncRoot (CF_CONNECT_FLAGS).</summary>
[Flags]
public enum CF_CONNECT_FLAGS : uint
{
    /// <summary>No flags.</summary>
    NONE = 0x00000000,

    /// <summary>The caller provides process information for hydration requests.</summary>
    REQUIRE_PROCESS_INFO = 0x00000002,

    /// <summary>The caller provides the full file path for hydration requests.</summary>
    REQUIRE_FULL_FILE_PATH = 0x00000004,
}

/// <summary>Flags for CfCreatePlaceholders (CF_CREATE_FLAGS).</summary>
[Flags]
public enum CF_CREATE_FLAGS : uint
{
    /// <summary>No flags.</summary>
    NONE = 0x00000000,

    /// <summary>Stop on the first placeholder creation error.</summary>
    STOP_ON_ERROR = 0x00000001,
}

/// <summary>Per-placeholder creation flags (CF_PLACEHOLDER_CREATE_FLAGS).</summary>
[Flags]
public enum CF_PLACEHOLDER_CREATE_FLAGS : uint
{
    /// <summary>No flags.</summary>
    NONE = 0x00000000,

    /// <summary>Disable on-demand population of the sync root.</summary>
    DISABLE_ON_DEMAND_POPULATION = 0x00000001,

    /// <summary>Mark the placeholder as in-sync with the cloud.</summary>
    MARK_IN_SYNC = 0x00000002,

    /// <summary>Overwrite an existing file at the target path.</summary>
    SUPERSEDE = 0x00000004,
}

/// <summary>Primary hydration policy (CF_HYDRATION_POLICY_PRIMARY).</summary>
public enum CF_HYDRATION_POLICY_PRIMARY : int
{
    /// <summary>Partial hydration allowed.</summary>
    PARTIAL = 0,

    /// <summary>Progressive hydration allowed.</summary>
    PROGRESSIVE = 1,

    /// <summary>Full hydration on access.</summary>
    FULL = 2,

    /// <summary>Full hydration always.</summary>
    ALWAYS_FULL = 3,
}

/// <summary>Hydration policy modifier (CF_HYDRATION_POLICY_MODIFIER).</summary>
[Flags]
public enum CF_HYDRATION_POLICY_MODIFIER : int
{
    /// <summary>No modifier.</summary>
    NONE = 0x0000,

    /// <summary>Data validation is required.</summary>
    VALIDATION_REQUIRED = 0x0001,

    /// <summary>Streaming is allowed.</summary>
    STREAMING_ALLOWED = 0x0002,
}

/// <summary>Primary population policy (CF_POPULATION_POLICY_PRIMARY).</summary>
public enum CF_POPULATION_POLICY_PRIMARY : int
{
    /// <summary>Populate partial.</summary>
    PARTIAL = 0,

    /// <summary>Populate full.</summary>
    FULL = 2,

    /// <summary>Populate always full.</summary>
    ALWAYS_FULL = 3,
}

/// <summary>Population policy modifier (CF_POPULATION_POLICY_MODIFIER).</summary>
[Flags]
public enum CF_POPULATION_POLICY_MODIFIER : int
{
    /// <summary>No modifier.</summary>
    NONE = 0x0000,
}

/// <summary>In-sync policy flags (CF_INSYNC_POLICY).</summary>
[Flags]
public enum CF_INSYNC_POLICY : uint
{
    /// <summary>No tracking.</summary>
    NONE = 0x00000000,

    /// <summary>Track file creation time.</summary>
    TRACK_FILE_CREATION_TIME = 0x00000001,

    /// <summary>Track file readonly attribute.</summary>
    TRACK_FILE_READONLY_ATTRIBUTE = 0x00000002,

    /// <summary>Track file hidden attribute.</summary>
    TRACK_FILE_HIDDEN_ATTRIBUTE = 0x00000004,

    /// <summary>Track file system attribute.</summary>
    TRACK_FILE_SYSTEM_ATTRIBUTE = 0x00000008,

    /// <summary>Track directory creation time.</summary>
    TRACK_DIRECTORY_CREATION_TIME = 0x00000010,

    /// <summary>Track directory readonly attribute.</summary>
    TRACK_DIRECTORY_READONLY_ATTRIBUTE = 0x00000020,

    /// <summary>Track directory hidden attribute.</summary>
    TRACK_DIRECTORY_HIDDEN_ATTRIBUTE = 0x00000040,

    /// <summary>Track directory system attribute.</summary>
    TRACK_DIRECTORY_SYSTEM_ATTRIBUTE = 0x00000080,

    /// <summary>Track file last write time.</summary>
    TRACK_FILE_LAST_WRITE_TIME = 0x00000100,

    /// <summary>Track directory last write time.</summary>
    TRACK_DIRECTORY_LAST_WRITE_TIME = 0x00000200,

    /// <summary>Track all file attributes.</summary>
    TRACK_FILE_ALL = 0x0055550F,

    /// <summary>Track all directory attributes.</summary>
    TRACK_DIRECTORY_ALL = 0x00AAAAF0,

    /// <summary>Track everything.</summary>
    TRACK_ALL = 0x00FFFFFF,

    /// <summary>Preserve in-sync for the sync engine.</summary>
    PRESERVE_INSYNC_FOR_SYNC_ENGINE = 0x80000000,
}

/// <summary>Hard link policy (CF_HARDLINK_POLICY).</summary>
[Flags]
public enum CF_HARDLINK_POLICY : uint
{
    /// <summary>Hard links not allowed.</summary>
    NONE = 0x00000000,

    /// <summary>Hard links allowed.</summary>
    ALLOWED = 0x00000001,
}

/// <summary>Pin state for a placeholder file (CF_PIN_STATE).</summary>
public enum CF_PIN_STATE : uint
{
    /// <summary>Pin state is not specified.</summary>
    UNSPECIFIED = 0,

    /// <summary>File is pinned — always keep local content.</summary>
    PINNED = 1,

    /// <summary>File is unpinned — may be dehydrated.</summary>
    UNPINNED = 2,

    /// <summary>File is excluded from the sync root.</summary>
    EXCLUDED = 3,

    /// <summary>Inherit pin state from parent.</summary>
    INHERIT = 4,
}

/// <summary>Flags for CfSetPinState (CF_SET_PIN_FLAGS).</summary>
[Flags]
public enum CF_SET_PIN_FLAGS : uint
{
    /// <summary>No flags.</summary>
    NONE = 0x00000000,

    /// <summary>Recurse into children.</summary>
    RECURSE = 0x00000001,

    /// <summary>Recurse only.</summary>
    RECURSE_ONLY = 0x00000002,

    /// <summary>Stop on error while recursing.</summary>
    RECURSE_STOP_ON_ERROR = 0x00000004,
}

/// <summary>Flags for CfOpenFileWithOplock (CF_OPEN_FILE_FLAGS).</summary>
[Flags]
public enum CF_OPEN_FILE_FLAGS : uint
{
    /// <summary>No flags.</summary>
    NONE = 0x00000000,

    /// <summary>Exclusive access.</summary>
    EXCLUSIVE = 0x00000001,

    /// <summary>Write access.</summary>
    WRITE_ACCESS = 0x00000002,

    /// <summary>Delete access.</summary>
    DELETE_ACCESS = 0x00000004,

    /// <summary>Foreground access.</summary>
    FOREGROUND = 0x00000008,
}

/// <summary>Placeholder state flags (CF_PLACEHOLDER_STATE).</summary>
[Flags]
public enum CF_PLACEHOLDER_STATE : uint
{
    /// <summary>Not a placeholder.</summary>
    NO_STATES = 0x00000000,

    /// <summary>The file or directory is a placeholder.</summary>
    PLACEHOLDER = 0x00000001,

    /// <summary>The directory is a placeholder and the sync root.</summary>
    SYNC_ROOT = 0x00000002,

    /// <summary>An essential property is present in the property store.</summary>
    ESSENTIAL_PROP_PRESENT = 0x00000004,

    /// <summary>The placeholder content is in sync with the cloud.</summary>
    IN_SYNC = 0x00000008,

    /// <summary>The placeholder content is not ready to be consumed by an application.</summary>
    PARTIAL = 0x00000010,

    /// <summary>The placeholder content is not fully present locally.</summary>
    PARTIALLY_ON_DISK = 0x00000020,

    /// <summary>The placeholder information could not be parsed.</summary>
    INVALID = 0xFFFFFFFF,
}

/// <summary>In-sync state of a placeholder (CF_IN_SYNC_STATE).</summary>
public enum CF_IN_SYNC_STATE
{
    /// <summary>Not in sync.</summary>
    NOT_IN_SYNC = 0,

    /// <summary>In sync.</summary>
    IN_SYNC = 1,
}

/// <summary>Info class for CfGetPlaceholderInfo (CF_PLACEHOLDER_INFO_CLASS).</summary>
public enum CF_PLACEHOLDER_INFO_CLASS : uint
{
    /// <summary>Basic placeholder info.</summary>
    BASIC = 0,

    /// <summary>Standard placeholder info.</summary>
    STANDARD = 1,
}

/// <summary>Flags for CfHydratePlaceholder (CF_HYDRATE_FLAGS).</summary>
[Flags]
public enum CF_HYDRATE_FLAGS : uint
{
    /// <summary>No flags.</summary>
    NONE = 0x00000000,
}

/// <summary>Flags for CfDehydratePlaceholder (CF_DEHYDRATE_FLAGS).</summary>
[Flags]
public enum CF_DEHYDRATE_FLAGS : uint
{
    /// <summary>No flags.</summary>
    NONE = 0x00000000,

    /// <summary>Background dehydration.</summary>
    BACKGROUND = 0x00000001,
}

/// <summary>Callback types for Cloud Filter API (CF_CALLBACK_TYPE).</summary>
public enum CF_CALLBACK_TYPE : uint
{
    /// <summary>Fetch data for a placeholder (download content).</summary>
    FETCH_DATA = 0,

    /// <summary>Validate placeholder data integrity.</summary>
    VALIDATE_DATA = 1,

    /// <summary>Cancel an in-progress data fetch.</summary>
    CANCEL_FETCH_DATA = 2,

    /// <summary>Fetch directory placeholder enumeration.</summary>
    FETCH_PLACEHOLDERS = 3,

    /// <summary>Cancel an in-progress placeholder fetch.</summary>
    CANCEL_FETCH_PLACEHOLDERS = 4,

    /// <summary>Notification: file open completed.</summary>
    NOTIFY_FILE_OPEN_COMPLETION = 5,

    /// <summary>Notification: file close completed.</summary>
    NOTIFY_FILE_CLOSE_COMPLETION = 6,

    /// <summary>Notification: file is about to be dehydrated.</summary>
    NOTIFY_DEHYDRATE = 7,

    /// <summary>Notification: file dehydration completed.</summary>
    NOTIFY_DEHYDRATE_COMPLETION = 8,

    /// <summary>Notification: file is about to be deleted.</summary>
    NOTIFY_DELETE = 9,

    /// <summary>Notification: file deletion completed.</summary>
    NOTIFY_DELETE_COMPLETION = 10,

    /// <summary>Notification: file is about to be renamed.</summary>
    NOTIFY_RENAME = 11,

    /// <summary>Notification: file rename completed.</summary>
    NOTIFY_RENAME_COMPLETION = 12,

    /// <summary>Terminator entry for the callback registration table (CF_CALLBACK_REGISTRATION_END).</summary>
    NONE = 0xFFFFFFFF,
}

/// <summary>Operation types for CfExecute (CF_OPERATION_TYPE).</summary>
public enum CF_OPERATION_TYPE : uint
{
    /// <summary>Transfer data to a placeholder (hydration).</summary>
    TRANSFER_DATA = 0,

    /// <summary>Retrieve data from a placeholder (read-back).</summary>
    RETRIEVE_DATA = 1,

    /// <summary>Acknowledge that data was received.</summary>
    ACK_DATA = 2,

    /// <summary>Restart a failed hydration operation.</summary>
    RESTART_HYDRATION = 3,

    /// <summary>Transfer placeholders.</summary>
    TRANSFER_PLACEHOLDERS = 4,

    /// <summary>Acknowledge dehydration.</summary>
    ACK_DEHYDRATE = 5,

    /// <summary>Acknowledge deletion.</summary>
    ACK_DELETE = 6,

    /// <summary>Acknowledge rename.</summary>
    ACK_RENAME = 7,
}

/// <summary>HRESULT values used by Cloud Filter API (HRESULT_FROM_WIN32(ERROR_CLOUD_FILE_*)).</summary>
public static class CfHResult
{
    /// <summary>Success.</summary>
    public const int S_OK = 0;

    /// <summary>Generic failure.</summary>
    public const int E_FAIL = unchecked((int)0x80004005);

    /// <summary>
    /// NTSTATUS failure for the <c>CompletionStatus</c> field of a CfExecute operation. That field
    /// is an NTSTATUS, not an HRESULT — passing <see cref="E_FAIL"/> there is not a valid status.
    /// </summary>
    public const int STATUS_UNSUCCESSFUL = unchecked((int)0xC0000001);

    /// <summary>Win32 error 362: The cloud file provider is not running.</summary>
    public const int HR_CLOUD_FILE_PROVIDER_NOT_RUNNING = unchecked((int)0x8007016A);

    /// <summary>Win32 error 377: The file is not in sync with the cloud.</summary>
    public const int HR_CLOUD_FILE_NOT_IN_SYNC = unchecked((int)0x80070179);

    /// <summary>Win32 error 378: The cloud sync root is already connected with another cloud sync provider.</summary>
    public const int HR_CLOUD_FILE_ALREADY_CONNECTED = unchecked((int)0x8007017A);

    /// <summary>Win32 error 379: The operation is not supported by the cloud sync provider.</summary>
    public const int HR_CLOUD_FILE_NOT_SUPPORTED = unchecked((int)0x8007017B);

    /// <summary>Win32 error 380: The cloud operation is invalid.</summary>
    public const int HR_CLOUD_FILE_INVALID_REQUEST = unchecked((int)0x8007017C);

    /// <summary>Win32 error 390: The operation is only supported on files under a cloud sync root.</summary>
    public const int HR_CLOUD_FILE_NOT_UNDER_SYNC_ROOT = unchecked((int)0x80070186);

    /// <summary>Win32 error 391: The operation cannot be performed on cloud files in use.</summary>
    public const int HR_CLOUD_FILE_IN_USE = unchecked((int)0x80070187);

    /// <summary>Win32 error 392: The operation cannot be performed on pinned cloud files.</summary>
    public const int HR_CLOUD_FILE_PINNED = unchecked((int)0x80070188);

    /// <summary>Win32 error 395: Access to the cloud file is denied.</summary>
    public const int HR_CLOUD_FILE_ACCESS_DENIED = unchecked((int)0x8007018B);

    /// <summary>Win32 error 426: The cloud operation was not completed before the time-out period expired.</summary>
    public const int HR_CLOUD_FILE_REQUEST_TIMEOUT = unchecked((int)0x800701AA);

    /// <summary>Win32 error 434: Dehydration of the cloud file is disallowed by the cloud sync provider.</summary>
    public const int HR_CLOUD_FILE_DEHYDRATION_DISALLOWED = unchecked((int)0x800701B2);
}

/// <summary>Represents information about a sync root being registered.</summary>
[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
public struct CF_SYNC_ROOT_BASIC_INFO
{
    /// <summary>Size of this structure.</summary>
    public uint StructSize;

    /// <summary>The sync root ID (a GUID string).</summary>
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 39)]
    public string SyncRootId;

    /// <summary>The sync root path.</summary>
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
    public string SyncRootPath;
}

/// <summary>Registration information for a sync root (CF_SYNC_REGISTRATION).</summary>
[StructLayout(LayoutKind.Sequential)]
public struct CF_SYNC_REGISTRATION
{
    /// <summary>Structure size.</summary>
    public uint StructSize;

    /// <summary>Provider name.</summary>
    public IntPtr ProviderName;

    /// <summary>Provider version.</summary>
    public IntPtr ProviderVersion;

    /// <summary>Sync root identity bytes.</summary>
    public IntPtr SyncRootIdentity;

    /// <summary>Sync root identity length.</summary>
    public uint SyncRootIdentityLength;

    /// <summary>File identity bytes.</summary>
    public IntPtr FileIdentity;

    /// <summary>File identity length.</summary>
    public uint FileIdentityLength;

    /// <summary>Stable identifier of the sync provider (telemetry only; optional).</summary>
    public Guid ProviderId;
}

/// <summary>Policy for a sync root (CF_SYNC_POLICIES).</summary>
[StructLayout(LayoutKind.Sequential)]
public struct CF_SYNC_POLICIES
{
    /// <summary>Structure size.</summary>
    public uint StructSize;

    /// <summary>Primary hydration policy.</summary>
    public CF_HYDRATION_POLICY_PRIMARY HydrationPolicyPrimary;

    /// <summary>Hydration policy modifiers.</summary>
    public CF_HYDRATION_POLICY_MODIFIER HydrationPolicyModifier;

    /// <summary>Primary population policy.</summary>
    public CF_POPULATION_POLICY_PRIMARY PopulationPolicyPrimary;

    /// <summary>Population policy modifiers.</summary>
    public CF_POPULATION_POLICY_MODIFIER PopulationPolicyModifier;

    /// <summary>In-sync policy.</summary>
    public CF_INSYNC_POLICY InSyncPolicy;

    /// <summary>Hard link policy.</summary>
    public CF_HARDLINK_POLICY HardLinkPolicy;

    /// <summary>Placeholder management policy (CF_PLACEHOLDER_MANAGEMENT_POLICY, 0 = default).</summary>
    public uint PlaceholderManagement;
}

/// <summary>Callback registration table entry.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct CF_CALLBACK_REGISTRATION
{
    /// <summary>Callback type.</summary>
    public CF_CALLBACK_TYPE Type;

    /// <summary>Callback function pointer.</summary>
    public IntPtr Callback;
}

/// <summary>Sync root connection info.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct CF_SYNC_ROOT_PROVIDER_INFO
{
    /// <summary>Size of the structure.</summary>
    public uint StructSize;

    /// <summary>Provider status.</summary>
    public uint ProviderStatus;

    /// <summary>Provider name.</summary>
    public IntPtr ProviderName;

    /// <summary>Provider version.</summary>
    public IntPtr ProviderVersion;

    /// <summary>Sync root identity.</summary>
    public IntPtr SyncRootIdentity;

    /// <summary>Sync root identity size.</summary>
    public uint SyncRootIdentitySize;
}

/// <summary>Information needed to create a placeholder file or directory (CF_PLACEHOLDER_CREATE_INFO).</summary>
[StructLayout(LayoutKind.Sequential)]
public struct CF_PLACEHOLDER_CREATE_INFO
{
    /// <summary>Relative path of the placeholder (pointer to null-terminated UTF-16 string).</summary>
    public IntPtr RelativeFileName;

    /// <summary>File system metadata.</summary>
    public CF_FS_METADATA FsMetadata;

    /// <summary>Provider-defined file identity bytes.</summary>
    public IntPtr FileIdentity;

    /// <summary>File identity size in bytes.</summary>
    public uint FileIdentityLength;

    /// <summary>Creation flags.</summary>
    public CF_PLACEHOLDER_CREATE_FLAGS Flags;

    /// <summary>Result of the create operation (HRESULT).</summary>
    public int Result;

    /// <summary>USN of the created placeholder.</summary>
    public long CreateUsn;
}

/// <summary>File system metadata for a placeholder (CF_FS_METADATA = FILE_BASIC_INFO + FileSize).</summary>
[StructLayout(LayoutKind.Sequential)]
public struct CF_FS_METADATA
{
    /// <summary>Creation time (FILETIME).</summary>
    public long CreationTime;

    /// <summary>Last access time (FILETIME).</summary>
    public long LastAccessTime;

    /// <summary>Last write time (FILETIME).</summary>
    public long LastWriteTime;

    /// <summary>Change time (FILETIME).</summary>
    public long ChangeTime;

    /// <summary>File attributes.</summary>
    public uint FileAttributes;

    /// <summary>File size in bytes. 0 for directories.</summary>
    public long FileSize;
}

/// <summary>Operation info for CfExecute (CF_OPERATION_INFO).</summary>
[StructLayout(LayoutKind.Sequential)]
public struct CF_OPERATION_INFO
{
    /// <summary>Structure size.</summary>
    public uint StructSize;

    /// <summary>Operation type.</summary>
    public CF_OPERATION_TYPE Type;

    /// <summary>Sync root connection key.</summary>
    public long ConnectionKey;

    /// <summary>Transfer key from the callback (0 when not callback-initiated).</summary>
    public long TransferKey;

    /// <summary>Optional correlation vector.</summary>
    public IntPtr CorrelationVector;
}

/// <summary>Operation parameters for CfExecute (CF_OPERATION_PARAMETERS).</summary>
[StructLayout(LayoutKind.Sequential)]
public struct CF_OPERATION_PARAMETERS
{
    /// <summary>Structure size.</summary>
    public uint ParamSize;

    /// <summary>Union of operation-specific parameters.</summary>
    public CF_OPERATION_PARAM_UNION Anonymous;
}

/// <summary>Union of operation-specific parameters for CfExecute.</summary>
[StructLayout(LayoutKind.Explicit)]
public struct CF_OPERATION_PARAM_UNION
{
    /// <summary>Transfer data parameters.</summary>
    [FieldOffset(0)]
    public CF_OPERATION_PARAM_TRANSFER_DATA TransferData;

    /// <summary>Retrieve data parameters.</summary>
    [FieldOffset(0)]
    public CF_OPERATION_PARAM_RETRIEVE_DATA RetrieveData;

    /// <summary>Acknowledge data parameters.</summary>
    [FieldOffset(0)]
    public CF_OPERATION_PARAM_ACK_DATA AckData;

    /// <summary>Restart hydration parameters.</summary>
    [FieldOffset(0)]
    public CF_OPERATION_PARAM_RESTART_HYDRATION RestartHydration;

    /// <summary>Transfer placeholders parameters.</summary>
    [FieldOffset(0)]
    public CF_OPERATION_PARAM_TRANSFER_PLACEHOLDERS TransferPlaceholders;

    /// <summary>Acknowledge dehydrate parameters.</summary>
    [FieldOffset(0)]
    public CF_OPERATION_PARAM_ACK_DEHYDRATE AckDehydrate;

    /// <summary>Acknowledge rename parameters.</summary>
    [FieldOffset(0)]
    public CF_OPERATION_PARAM_ACK_RENAME AckRename;

    /// <summary>Acknowledge delete parameters.</summary>
    [FieldOffset(0)]
    public CF_OPERATION_PARAM_ACK_DELETE AckDelete;
}

/// <summary>Transfer data operation parameters.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct CF_OPERATION_PARAM_TRANSFER_DATA
{
    /// <summary>Flags.</summary>
    public uint Flags;

    /// <summary>Completion status (NTSTATUS).</summary>
    public int CompletionStatus;

    /// <summary>Pointer to the data buffer.</summary>
    public IntPtr Buffer;

    /// <summary>Offset in the file.</summary>
    public long Offset;

    /// <summary>Length of data.</summary>
    public long Length;
}

/// <summary>Retrieve data operation parameters.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct CF_OPERATION_PARAM_RETRIEVE_DATA
{
    /// <summary>Flags.</summary>
    public uint Flags;

    /// <summary>Pointer to the output buffer.</summary>
    public IntPtr Buffer;

    /// <summary>Offset in the file.</summary>
    public long Offset;

    /// <summary>Length of data to retrieve.</summary>
    public long Length;

    /// <summary>Number of bytes returned.</summary>
    public long ReturnedLength;
}

/// <summary>Acknowledge data operation parameters.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct CF_OPERATION_PARAM_ACK_DATA
{
    /// <summary>Flags.</summary>
    public uint Flags;

    /// <summary>Completion status (NTSTATUS).</summary>
    public int CompletionStatus;

    /// <summary>Offset in the file.</summary>
    public long Offset;

    /// <summary>Length of data.</summary>
    public long Length;
}

/// <summary>Restart hydration operation parameters.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct CF_OPERATION_PARAM_RESTART_HYDRATION
{
    /// <summary>Flags.</summary>
    public uint Flags;

    /// <summary>Pointer to CF_FS_METADATA.</summary>
    public IntPtr FsMetadata;

    /// <summary>File identity.</summary>
    public IntPtr FileIdentity;

    /// <summary>File identity length.</summary>
    public uint FileIdentityLength;
}

/// <summary>Transfer placeholders operation parameters.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct CF_OPERATION_PARAM_TRANSFER_PLACEHOLDERS
{
    /// <summary>Flags.</summary>
    public uint Flags;

    /// <summary>Completion status (NTSTATUS).</summary>
    public int CompletionStatus;

    /// <summary>Total placeholder count.</summary>
    public long PlaceholderTotalCount;

    /// <summary>Pointer to CF_PLACEHOLDER_CREATE_INFO array.</summary>
    public IntPtr PlaceholderArray;

    /// <summary>Placeholder count.</summary>
    public uint PlaceholderCount;

    /// <summary>Entries processed.</summary>
    public uint EntriesProcessed;
}

/// <summary>Acknowledge dehydrate operation parameters.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct CF_OPERATION_PARAM_ACK_DEHYDRATE
{
    /// <summary>Flags.</summary>
    public uint Flags;

    /// <summary>Completion status (NTSTATUS).</summary>
    public int CompletionStatus;

    /// <summary>File identity.</summary>
    public IntPtr FileIdentity;

    /// <summary>File identity length.</summary>
    public uint FileIdentityLength;
}

/// <summary>Acknowledge rename operation parameters.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct CF_OPERATION_PARAM_ACK_RENAME
{
    /// <summary>Flags.</summary>
    public uint Flags;

    /// <summary>Completion status (NTSTATUS).</summary>
    public int CompletionStatus;
}

/// <summary>Acknowledge delete operation parameters.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct CF_OPERATION_PARAM_ACK_DELETE
{
    /// <summary>Flags.</summary>
    public uint Flags;

    /// <summary>Completion status (NTSTATUS).</summary>
    public int CompletionStatus;
}

/// <summary>Information about a callback request (CF_CALLBACK_INFO).</summary>
[StructLayout(LayoutKind.Sequential)]
public struct CF_CALLBACK_INFO
{
    /// <summary>Structure size.</summary>
    public uint StructSize;

    /// <summary>Sync root connection key.</summary>
    public long ConnectionKey;

    /// <summary>Provider-defined callback context.</summary>
    public IntPtr CallbackContext;

    /// <summary>Volume GUID name.</summary>
    public IntPtr VolumeGuidName;

    /// <summary>Volume DOS name.</summary>
    public IntPtr VolumeDosName;

    /// <summary>Volume serial number.</summary>
    public uint VolumeSerialNumber;

    /// <summary>Sync root file id.</summary>
    public long SyncRootFileId;

    /// <summary>Sync root identity bytes.</summary>
    public IntPtr SyncRootIdentity;

    /// <summary>Sync root identity length.</summary>
    public uint SyncRootIdentityLength;

    /// <summary>File id on the volume.</summary>
    public long FileId;

    /// <summary>Logical file size.</summary>
    public long FileSize;

    /// <summary>Provider-defined file identity bytes.</summary>
    public IntPtr FileIdentity;

    /// <summary>File identity length.</summary>
    public uint FileIdentityLength;

    /// <summary>Full normalized path of the file (pointer to null-terminated UTF-16 string).</summary>
    public IntPtr NormalizedPath;

    /// <summary>Transfer key to use with CfExecute for this callback.</summary>
    public long TransferKey;

    /// <summary>Priority hint.</summary>
    public byte PriorityHint;

    /// <summary>Optional correlation vector.</summary>
    public IntPtr CorrelationVector;

    /// <summary>Optional CF_PROCESS_INFO.</summary>
    public IntPtr ProcessInfo;
}

/// <summary>Standard info about a placeholder (CF_PLACEHOLDER_STANDARD_INFO).</summary>
[StructLayout(LayoutKind.Sequential)]
public struct CF_PLACEHOLDER_STANDARD_INFO
{
    /// <summary>Size of the data on disk.</summary>
    public long OnDiskDataSize;

    /// <summary>Size of validated data.</summary>
    public long ValidatedDataSize;

    /// <summary>Size of modified data.</summary>
    public long ModifiedDataSize;

    /// <summary>Size of the property store.</summary>
    public long PropertiesSize;

    /// <summary>Pin state.</summary>
    public CF_PIN_STATE PinState;

    /// <summary>In-sync state.</summary>
    public CF_IN_SYNC_STATE InSyncState;

    /// <summary>File id.</summary>
    public long FileId;

    /// <summary>Sync root file id.</summary>
    public long SyncRootFileId;

    /// <summary>File identity length (identity bytes follow the struct).</summary>
    public uint FileIdentityLength;
}

/// <summary>Cloud Filter API callback delegate (CF_CALLBACK).</summary>
/// <param name="callbackInfo">Callback request info.</param>
/// <param name="callbackParameters">Callback parameters.</param>
[UnmanagedFunctionPointer(CallingConvention.Winapi)]
public delegate void CF_CALLBACK(
    ref CF_CALLBACK_INFO callbackInfo,
    ref CF_CALLBACK_PARAMETERS callbackParameters);

/// <summary>Callback parameters structure (CF_CALLBACK_PARAMETERS).</summary>
[StructLayout(LayoutKind.Sequential)]
public struct CF_CALLBACK_PARAMETERS
{
    /// <summary>Structure size.</summary>
    public uint ParamSize;

    /// <summary>Union of callback-specific parameters.</summary>
    public CF_CALLBACK_PARAM_UNION Anonymous;
}

/// <summary>Union of callback-specific parameters.</summary>
[StructLayout(LayoutKind.Explicit)]
public struct CF_CALLBACK_PARAM_UNION
{
    /// <summary>CANCEL_FETCH_DATA parameters.</summary>
    [FieldOffset(0)]
    public CF_CALLBACK_PARAM_CANCEL Cancel;

    /// <summary>FETCH_DATA parameters.</summary>
    [FieldOffset(0)]
    public CF_CALLBACK_PARAM_FETCH_DATA FetchData;

    /// <summary>VALIDATE_DATA parameters.</summary>
    [FieldOffset(0)]
    public CF_CALLBACK_PARAM_VALIDATE_DATA ValidateData;

    /// <summary>FETCH_PLACEHOLDERS parameters.</summary>
    [FieldOffset(0)]
    public CF_CALLBACK_PARAM_FETCH_PLACEHOLDERS FetchPlaceholders;

    /// <summary>Notification parameters that carry only flags.</summary>
    [FieldOffset(0)]
    public CF_CALLBACK_PARAM_FLAGS Flags;

    /// <summary>NOTIFY_RENAME parameters.</summary>
    [FieldOffset(0)]
    public CF_CALLBACK_PARAM_RENAME Rename;

    /// <summary>NOTIFY_RENAME_COMPLETION parameters.</summary>
    [FieldOffset(0)]
    public CF_CALLBACK_PARAM_RENAME_COMPLETION RenameCompletion;
}

/// <summary>CANCEL_FETCH_DATA callback parameters.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct CF_CALLBACK_PARAM_CANCEL
{
    /// <summary>Flags.</summary>
    public uint Flags;

    /// <summary>Requested file offset.</summary>
    public long FileOffset;

    /// <summary>Requested length.</summary>
    public long Length;
}

/// <summary>FETCH_DATA callback parameters.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct CF_CALLBACK_PARAM_FETCH_DATA
{
    /// <summary>Flags.</summary>
    public uint Flags;

    /// <summary>Required file offset.</summary>
    public long RequiredFileOffset;

    /// <summary>Required length.</summary>
    public long RequiredLength;

    /// <summary>Optional file offset.</summary>
    public long OptionalFileOffset;

    /// <summary>Optional length.</summary>
    public long OptionalLength;
}

/// <summary>VALIDATE_DATA callback parameters.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct CF_CALLBACK_PARAM_VALIDATE_DATA
{
    /// <summary>Flags.</summary>
    public uint Flags;

    /// <summary>Required file offset.</summary>
    public long RequiredFileOffset;

    /// <summary>Required length.</summary>
    public long RequiredLength;
}

/// <summary>FETCH_PLACEHOLDERS callback parameters.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct CF_CALLBACK_PARAM_FETCH_PLACEHOLDERS
{
    /// <summary>Flags.</summary>
    public uint Flags;

    /// <summary>Search pattern (PCWSTR).</summary>
    public IntPtr Pattern;
}

/// <summary>Notification callback parameters that carry only flags.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct CF_CALLBACK_PARAM_FLAGS
{
    /// <summary>Flags.</summary>
    public uint Flags;
}

/// <summary>NOTIFY_RENAME callback parameters.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct CF_CALLBACK_PARAM_RENAME
{
    /// <summary>Flags.</summary>
    public uint Flags;

    /// <summary>Target path (PCWSTR).</summary>
    public IntPtr TargetPath;
}

/// <summary>NOTIFY_RENAME_COMPLETION callback parameters.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct CF_CALLBACK_PARAM_RENAME_COMPLETION
{
    /// <summary>Flags.</summary>
    public uint Flags;

    /// <summary>Source path (PCWSTR).</summary>
    public IntPtr SourcePath;
}
