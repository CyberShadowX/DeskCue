using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DeskCue.Platform;

internal static partial class StorageMigrationNativeMethods
{
    private const uint FileNamedStreams = 0x00040000;
    private const uint CleanupAccess = 0x80000000 | 0x00010000 | 0x00000100; // GENERIC_READ | DELETE | FILE_WRITE_ATTRIBUTES
    private const uint ShareRead = 1;

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetVolumeInformationByHandleW(SafeFileHandle file, IntPtr volumeName,
        uint volumeNameSize, out uint serial, out uint maxComponentLength, out uint flags,
        IntPtr fileSystemName, uint fileSystemNameSize);

    [LibraryImport("KtmW32.dll", SetLastError = true)]
    private static partial SafeFileHandle CreateTransaction(IntPtr attributes, IntPtr unitOfWork,
        uint options, uint isolationLevel, uint isolationFlags, uint timeout, IntPtr description);

    [LibraryImport("KtmW32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CommitTransaction(SafeFileHandle transaction);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial SafeFileHandle CreateFileTransactedW(string path, uint access, uint share,
        IntPtr attributes, uint creation, uint flags, IntPtr template, SafeFileHandle transaction,
        IntPtr miniVersion, IntPtr extendedParameter);

    internal static bool? SupportsNamedStreams(string path)
    {
        using var file = FileTransferNativeMethods.CreateFileW(Extended(path), FileReadAttributes, FileShareAll,
            IntPtr.Zero, OpenExisting, FileFlagOpenReparsePoint | FileFlagBackupSemantics, IntPtr.Zero);
        return file.IsInvalid ? null : SupportsNamedStreams(file);
    }

    private static bool? SupportsNamedStreams(SafeFileHandle file) =>
        GetVolumeInformationByHandleW(file, IntPtr.Zero, 0, out _, out _, out uint flags, IntPtr.Zero, 0)
            ? (flags & FileNamedStreams) != 0 : null;

    /// <summary>
    /// On a volume with named streams a normal share lock protects only one stream. A writable
    /// local NTFS transaction excludes other writers across the entire file, including new streams.
    /// If the volume cannot supply this guarantee the item remains in place for a later retry.
    /// </summary>
    internal static bool TryDeleteStorageItem(string path, bool directory, Func<SafeFileHandle, bool> verify,
        bool allowTransactions = true)
    {
        try
        {
            if (SupportsNamedStreams(path) is not bool namedStreams || (namedStreams && !allowTransactions))
                return false;

            // Closing an uncommitted transaction rolls back its disposition and attribute change.
            using SafeFileHandle? transaction = namedStreams
                ? CreateTransaction(IntPtr.Zero, IntPtr.Zero, 0, 0, 0, 0, IntPtr.Zero) : null;
            if (transaction?.IsInvalid == true)
                return false;

            uint flags = FileFlagOpenReparsePoint | (directory ? FileFlagBackupSemantics : 0);
            SafeFileHandle OpenTarget() => transaction is null
                ? FileTransferNativeMethods.CreateFileW(Extended(path), CleanupAccess, ShareRead,
                    IntPtr.Zero, OpenExisting, flags, IntPtr.Zero)
                : CreateFileTransactedW(Extended(path), CleanupAccess, ShareRead, IntPtr.Zero,
                    OpenExisting, flags, IntPtr.Zero, transaction, IntPtr.Zero, IntPtr.Zero);
            bool CheckTarget(SafeFileHandle target, out FileAttributes attributes)
            {
                attributes = default;
                if (target.IsInvalid || SupportsNamedStreams(target) != namedStreams ||
                    !FileTransferNativeMethods.GetFileInformationByHandle(target, out var info))
                    return false;
                attributes = (FileAttributes)info.FileAttributes;
                return !attributes.HasFlag(FileAttributes.ReparsePoint) &&
                    attributes.HasFlag(FileAttributes.Directory) == directory && (directory || info.NumberOfLinks == 1);
            }

            SafeFileHandle target = OpenTarget();
            try
            {
                if (!CheckTarget(target, out var attributes))
                    return false;
                if (attributes.HasFlag(FileAttributes.ReadOnly))
                {
                    // Ordinary attribute changes escape on failure. Only clear read-only inside the transaction.
                    if (transaction is null)
                        return false;
                    var writable = attributes & ~FileAttributes.ReadOnly;
                    var basic = new FileTransferNativeMethods.FileBasicInfo
                        { FileAttributes = (uint)(writable == 0 ? FileAttributes.Normal : writable) };
                    if (!FileTransferNativeMethods.SetFileBasicInfoByHandle(target, 0, ref basic,
                            Marshal.SizeOf<FileTransferNativeMethods.FileBasicInfo>()))
                        return false;
                    // NTFS snapshots the read-only bit on open. Reopen inside the same transaction.
                    target.Dispose();
                    target = OpenTarget();
                    if (!CheckTarget(target, out attributes) || attributes.HasFlag(FileAttributes.ReadOnly))
                        return false;
                }

                if (!verify(target))
                    return false;
                var disposition = new FileTransferNativeMethods.FileDispositionInfo { Delete = true };
                if (!FileTransferNativeMethods.SetFileInformationByHandle(target, 4, ref disposition,
                        Marshal.SizeOf<FileTransferNativeMethods.FileDispositionInfo>()))
                    return false;
            }
            finally { target.Dispose(); }

            // All transacted file handles must be closed before committing. No other volume is enlisted.
            return transaction is null || CommitTransaction(transaction);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException
            or DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }
}
