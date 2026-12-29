// Licensed under the Apache License, Version 2.0.

using System.Runtime.InteropServices;

namespace DotNetCloud.Client.Core.Platform.Windows.CfApi;

/// <summary>
/// P/Invoke declarations for the Windows Cloud Filter API (cldapi.dll).
/// These are the same APIs used by OneDrive and other Windows cloud sync providers.
/// </summary>
internal static partial class CfApiNative
{
    private const string CfApiDll = "cldapi.dll";

    /// <summary>
    /// Registers a sync root with the Windows Cloud Filter platform.
    /// This enables shell integration (icon overlays, context menus, status column).
    /// </summary>
    /// <param name="syncRootPath">Absolute path of the sync root directory.</param>
    /// <param name="registration">Sync root registration info.</param>
    /// <param name="policies">Sync root policies (hydration, population, etc.).</param>
    /// <param name="registerFlags">Registration flags.</param>
    /// <returns>HRESULT indicating success or failure.</returns>
    [LibraryImport(CfApiDll, SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial int CfRegisterSyncRoot(
        string syncRootPath,
        in CF_SYNC_REGISTRATION registration,
        in CF_SYNC_POLICIES policies,
        CF_REGISTER_FLAGS registerFlags);

    /// <summary>
    /// Unregisters a previously registered sync root.
    /// </summary>
    /// <param name="syncRootPath">Absolute path of the sync root directory.</param>
    /// <returns>HRESULT indicating success or failure.</returns>
    [LibraryImport(CfApiDll, SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial int CfUnregisterSyncRoot(string syncRootPath);

    /// <summary>
    /// Creates one or more placeholder files or directories in a sync root.
    /// </summary>
    /// <param name="syncRootPath">Absolute path of the sync root.</param>
    /// <param name="placeholderArray">Array of placeholder creation infos.</param>
    /// <param name="placeholderCount">Number of placeholders to create.</param>
    /// <param name="flags">Creation flags.</param>
    /// <param name="entriesProcessed">[out] Number of entries actually processed.</param>
    /// <returns>HRESULT indicating success or failure.</returns>
    [LibraryImport(CfApiDll, SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial int CfCreatePlaceholders(
        string syncRootPath,
        [In, Out] CF_PLACEHOLDER_CREATE_INFO[] placeholderArray,
        uint placeholderCount,
        CF_CREATE_FLAGS flags,
        out uint entriesProcessed);

    /// <summary>
    /// Performs an operation on a placeholder file (transfer data, dehydrate, ack, etc.).
    /// </summary>
    /// <param name="opInfo">Operation info.</param>
    /// <param name="opParams">Operation parameters.</param>
    /// <returns>HRESULT indicating success or failure.</returns>
    [LibraryImport(CfApiDll, SetLastError = true)]
    public static partial int CfExecute(
        in CF_OPERATION_INFO opInfo,
        ref CF_OPERATION_PARAMETERS opParams);

    /// <summary>
    /// Opens a file under a sync root with an oplock; returns a protected handle.
    /// </summary>
    /// <param name="filePath">Absolute path to the file.</param>
    /// <param name="flags">Open flags.</param>
    /// <param name="protectedHandle">[out] Protected handle.</param>
    /// <returns>HRESULT indicating success or failure.</returns>
    [LibraryImport(CfApiDll, SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial int CfOpenFileWithOplock(
        string filePath,
        CF_OPEN_FILE_FLAGS flags,
        out IntPtr protectedHandle);

    /// <summary>
    /// Closes a handle returned by CfOpenFileWithOplock or a protected handle.
    /// </summary>
    /// <param name="fileHandle">Handle to close.</param>
    [LibraryImport(CfApiDll, SetLastError = true)]
    public static partial void CfCloseHandle(IntPtr fileHandle);

    /// <summary>
    /// Sets the pin state of a placeholder file.
    /// </summary>
    /// <param name="fileHandle">Handle returned by CfOpenFileWithOplock.</param>
    /// <param name="pinState">Desired pin state.</param>
    /// <param name="pinFlags">Set pin flags.</param>
    /// <param name="overlapped">Optional overlapped structure.</param>
    /// <returns>HRESULT indicating success or failure.</returns>
    [LibraryImport(CfApiDll, SetLastError = true)]
    public static partial int CfSetPinState(
        IntPtr fileHandle,
        CF_PIN_STATE pinState,
        CF_SET_PIN_FLAGS pinFlags,
        IntPtr overlapped);

    /// <summary>
    /// Retrieves placeholder information for a file handle.
    /// </summary>
    /// <param name="fileHandle">Handle returned by CfOpenFileWithOplock.</param>
    /// <param name="infoClass">Type of info to retrieve.</param>
    /// <param name="infoBuffer">Buffer to receive the info.</param>
    /// <param name="infoBufferSize">Size of the buffer.</param>
    /// <param name="returnedInfoSize">[out] Size of info actually returned.</param>
    /// <returns>HRESULT indicating success or failure.</returns>
    [LibraryImport(CfApiDll, SetLastError = true)]
    public static partial int CfGetPlaceholderInfo(
        IntPtr fileHandle,
        CF_PLACEHOLDER_INFO_CLASS infoClass,
        IntPtr infoBuffer,
        uint infoBufferSize,
        out uint returnedInfoSize);

    /// <summary>
    /// Hydrates a placeholder range by requesting data through the provider's FETCH_DATA callback.
    /// </summary>
    /// <param name="fileHandle">Handle returned by CfOpenFileWithOplock.</param>
    /// <param name="startingOffset">Starting offset.</param>
    /// <param name="length">Length to hydrate (-1 = to end of file).</param>
    /// <param name="hydrateFlags">Hydrate flags.</param>
    /// <param name="overlapped">Optional overlapped structure.</param>
    /// <returns>HRESULT indicating success or failure.</returns>
    [LibraryImport(CfApiDll, SetLastError = true)]
    public static partial int CfHydratePlaceholder(
        IntPtr fileHandle,
        long startingOffset,
        long length,
        CF_HYDRATE_FLAGS hydrateFlags,
        IntPtr overlapped);

    /// <summary>
    /// Dehydrates a placeholder range (removes local content).
    /// </summary>
    /// <param name="fileHandle">Handle returned by CfOpenFileWithOplock.</param>
    /// <param name="startingOffset">Starting offset.</param>
    /// <param name="length">Length to dehydrate (-1 = to end of file).</param>
    /// <param name="dehydrateFlags">Dehydrate flags.</param>
    /// <param name="overlapped">Optional overlapped structure.</param>
    /// <returns>HRESULT indicating success or failure.</returns>
    [LibraryImport(CfApiDll, SetLastError = true)]
    public static partial int CfDehydratePlaceholder(
        IntPtr fileHandle,
        long startingOffset,
        long length,
        CF_DEHYDRATE_FLAGS dehydrateFlags,
        IntPtr overlapped);

    /// <summary>
    /// Connects a sync provider to a sync root for receiving callbacks.
    /// </summary>
    /// <param name="syncRootPath">Absolute path of the sync root.</param>
    /// <param name="callbackRegistration">Callback table, terminated by CF_CALLBACK_TYPE.NONE.</param>
    /// <param name="callbackTable">Provider-defined callback context (may be null).</param>
    /// <param name="connectFlags">Connection flags.</param>
    /// <param name="connectionKey">[out] Connection key for future operations.</param>
    /// <returns>HRESULT indicating success or failure.</returns>
    [LibraryImport(CfApiDll, SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial int CfConnectSyncRoot(
        string syncRootPath,
        [In] CF_CALLBACK_REGISTRATION[] callbackRegistration,
        IntPtr callbackTable,
        CF_CONNECT_FLAGS connectFlags,
        out long connectionKey);

    /// <summary>
    /// Returns the placeholder state of a file from its attributes and reparse tag. Does not
    /// open the file, so it never triggers a hydration of a cloud-only placeholder.
    /// </summary>
    /// <param name="fileAttributes">FILE_ATTRIBUTE_* flags of the file.</param>
    /// <param name="reparseTag">Reparse tag of the file (0 when it is not a reparse point).</param>
    /// <returns>A combination of <see cref="CF_PLACEHOLDER_STATE"/> flags.</returns>
    [LibraryImport(CfApiDll)]
    public static partial uint CfGetPlaceholderStateFromAttributeTag(uint fileAttributes, uint reparseTag);

    /// <summary>
    /// Opens a file-system search handle for <paramref name="fileName"/>. Used to read the
    /// attributes and reparse tag of a file without opening it (and thus without hydrating it).
    /// </summary>
    /// <param name="fileName">Path of the file to query.</param>
    /// <param name="findFileData">[out] Attributes, reparse tag and name of the file.</param>
    /// <returns>A search handle, or <c>-1</c> (INVALID_HANDLE_VALUE) when the file does not exist.</returns>
    [LibraryImport("kernel32.dll", EntryPoint = "FindFirstFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial IntPtr FindFirstFile(string fileName, out WIN32_FIND_DATAW findFileData);

    /// <summary>
    /// Closes a search handle returned by <see cref="FindFirstFile"/>.
    /// </summary>
    /// <param name="findFile">Search handle.</param>
    /// <returns><c>true</c> when the handle was closed.</returns>
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool FindClose(IntPtr findFile);

    /// <summary>
    /// Disconnects a sync provider from a sync root.
    /// </summary>
    /// <param name="connectionKey">Connection key from CfConnectSyncRoot.</param>
    /// <returns>HRESULT indicating success or failure.</returns>
    [LibraryImport(CfApiDll, SetLastError = true)]
    public static partial int CfDisconnectSyncRoot(long connectionKey);
}

/// <summary>
/// WIN32_FIND_DATAW — the subset of the find-data record needed to compute placeholder state
/// (attributes and reparse tag). The fixed buffers keep the struct the same size Windows writes.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public unsafe struct WIN32_FIND_DATAW
{
    /// <summary>FILE_ATTRIBUTE_* flags.</summary>
    public uint FileAttributes;

    /// <summary>Creation time (low half of the FILETIME).</summary>
    public uint CreationTimeLow;

    /// <summary>Creation time (high half of the FILETIME).</summary>
    public uint CreationTimeHigh;

    /// <summary>Last access time (low half of the FILETIME).</summary>
    public uint LastAccessTimeLow;

    /// <summary>Last access time (high half of the FILETIME).</summary>
    public uint LastAccessTimeHigh;

    /// <summary>Last write time (low half of the FILETIME).</summary>
    public uint LastWriteTimeLow;

    /// <summary>Last write time (high half of the FILETIME).</summary>
    public uint LastWriteTimeHigh;

    /// <summary>File size high 32 bits.</summary>
    public uint FileSizeHigh;

    /// <summary>File size low 32 bits.</summary>
    public uint FileSizeLow;

    /// <summary>Reparse tag (dwReserved0 in WIN32_FIND_DATAW).</summary>
    public uint ReparseTag;

    /// <summary>Reserved (dwReserved1).</summary>
    public uint Reserved1;

    /// <summary>Long file name.</summary>
    public fixed char FileName[260];

    /// <summary>Short (8.3) file name.</summary>
    public fixed char AlternateFileName[14];
}
