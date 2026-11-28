using System.Security.Cryptography;
using System.Text;
using System.Buffers;
using DeskCue.Platform;

namespace DeskCue.Services;

public sealed partial class FileService
{
    internal static void PublishStorageCopy(string temporary, string destination)
    {
        RequireStorageDirectory(Path.GetDirectoryName(destination)!);
        if (!CanUseAtomicMove(temporary, destination))
            throw new IOException("The temporary copy and destination must be on the same volume.");
        StorageMigrationNativeMethods.PublishCopy(temporary, destination);
    }

    internal static void RequireStorageDestinationAncestry(string path)
    {
        for (string? current = Path.GetFullPath(path); !string.IsNullOrEmpty(current);
             current = Path.GetDirectoryName(current))
        {
            try
            {
                if ((File.GetAttributes(StorageMigrationNativeMethods.Extended(current)) & FileAttributes.ReparsePoint) != 0 &&
                    !StorageMigrationNativeMethods.IsHydratedCloudReparsePoint(current, out _))
                    throw new StorageMigrationException(
                        StorageMigrationProblem.Unsupported,
                        $"A linked destination cannot be used for migration: '{current}'.",
                        blockingPath: current);
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }

    internal static void RequireStorageDirectory(string path)
    {
        RequireStoragePath(path, directory: true);
        // Enumerating, rather than Exists(), preserves locked/offline/access errors.
        using var entries = Directory.EnumerateFileSystemEntries(StorageMigrationNativeMethods.Extended(path)).GetEnumerator();
        _ = entries.MoveNext();
    }

    internal static void RequireStoragePath(string path, bool directory)
    {
        FileAttributes attributes = File.GetAttributes(StorageMigrationNativeMethods.Extended(path));
        if ((attributes & FileAttributes.Encrypted) != 0 ||
            attributes.HasFlag(FileAttributes.Directory) != directory)
            throw new StorageMigrationException(StorageMigrationProblem.Unsupported,
                $"This migration cannot safely copy a link, EFS-encrypted item or changed item: '{path}'.",
                blockingPath: path);

        if ((attributes & FileAttributes.ReparsePoint) != 0 &&
            !StorageMigrationNativeMethods.IsHydratedCloudReparsePoint(path, out bool isUnhydratedCloud))
        {
            throw new StorageMigrationException(
                StorageMigrationProblem.Unsupported,
                isUnhydratedCloud
                    ? $"Cloud-only file must be downloaded locally before migration: '{path}'."
                    : $"This migration cannot safely copy a link, EFS-encrypted item or changed item: '{path}'.",
                blockingPath: path);
        }

        // A replaced ancestor must not redirect either a copy or its verification.
        for (string? parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)));
             !string.IsNullOrEmpty(parent); parent = Path.GetDirectoryName(parent))
        {
            if ((File.GetAttributes(StorageMigrationNativeMethods.Extended(parent)) & FileAttributes.ReparsePoint) != 0 &&
                !StorageMigrationNativeMethods.IsHydratedCloudReparsePoint(parent, out _))
                throw new StorageMigrationException(
                    StorageMigrationProblem.Unsupported,
                    $"A linked ancestor cannot be used for this migration: '{parent}'.",
                    blockingPath: parent);
        }
    }

    internal static string HashStorageFile(string path, CancellationToken token, Action<long>? progress = null)
        => HashStorageFile(path, token, progress, out _);

    internal static string HashStorageFile(
        string path, CancellationToken token, Action<long>? progress, out FileTransferSourceIdentity? identity)
    {
        using var handles = new StorageReadHandles();
        string hash = HashStorageFile(path, token, progress, FileShare.Read, handles);
        identity = IdentityFromHandle(handles.Primary.SafeFileHandle);
        return hash;
    }

    private static string HashStorageFile(
        string path, CancellationToken token, Action<long>? progress, FileShare sharing, StorageReadHandles handles)
    {
        RequireStoragePath(path, directory: false);
        string extendedPath = StorageMigrationNativeMethods.Extended(path);
        FileStream primary = handles.Open(extendedPath, sharing);
        using var aggregate = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(1024 * 1024);
        try
        {
            var streams = StorageMigrationNativeMethods.ReadOrderedStorageStreams(path);
            foreach (var stream in streams)
            {
                token.ThrowIfCancellationRequested();
                aggregate.AppendData(Encoding.UTF8.GetBytes(stream.Name + "\0" + stream.Length + "\0"));
                FileStream input = stream.Name == "::$DATA" ? primary : handles.Open(extendedPath + stream.Name, sharing);
                int read;
                while ((read = input.Read(buffer)) != 0)
                {
                    token.ThrowIfCancellationRequested();
                    aggregate.AppendData(buffer.AsSpan(0, read));
                    progress?.Invoke(read);
                }
            }
            // Existing streams are read-locked. A new named stream can still be
            // created while a different stream is being read.
            if (!streams.SequenceEqual(StorageMigrationNativeMethods.ReadOrderedStorageStreams(path)))
                throw new IOException($"File streams changed during storage verification: '{path}'.");
            handles.Inventory = streams;
            return Convert.ToHexString(aggregate.GetHashAndReset());
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    internal static bool TryDeleteVerifiedStorageSource(
        string source, FileTransferSourceIdentity sourceIdentity,
        string destination, FileTransferSourceIdentity destinationIdentity,
        string verifiedHash, CancellationToken token, bool allowTransactions)
    {
        using var handles = new StorageReadHandles();
        try
        {
            // Keep the verified destination data and its original pathname available until the source deletion commits.
            if (HashStorageFile(destination, token, null, FileShare.Read, handles) != verifiedHash ||
                IdentityFromHandle(handles.Primary.SafeFileHandle) is not { } current ||
                !SourceIdentityMatches(current, destinationIdentity))
                return false;

            return TryDeleteVerifiedStorageFile(source, sourceIdentity, verifiedHash, token, allowTransactions,
                () => handles.Inventory.SequenceEqual(StorageMigrationNativeMethods.ReadOrderedStorageStreams(destination)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            return false;
        }
    }

    internal static bool TryDeleteVerifiedStorageFile(string path, FileTransferSourceIdentity identity,
        string verifiedHash, CancellationToken token, bool allowTransactions, Func<bool>? verifyOtherCopy = null)
    {
        return StorageMigrationNativeMethods.TryDeleteStorageItem(path, directory: false, target =>
        {
            if (IdentityFromHandle(target) is not { } current || !SourceIdentityMatches(current, identity))
                return false;

            using var handles = new StorageReadHandles();
            return HashStorageFile(path, token, null, FileShare.ReadWrite | FileShare.Delete, handles) == verifiedHash &&
                IdentityFromHandle(handles.Primary.SafeFileHandle) is { } hashed && SourceIdentityMatches(hashed, identity) &&
                (verifyOtherCopy?.Invoke() ?? true) && !token.IsCancellationRequested;
        }, allowTransactions);
    }

    private sealed class StorageReadHandles : IDisposable
    {
        private readonly List<FileStream> _streams = [];
        public FileStream Primary => _streams[0];
        public IReadOnlyList<(string Name, long Length)> Inventory { get; set; } = [];

        public FileStream Open(string path, FileShare sharing)
        {
            var stream = new FileStream(path, FileMode.Open, FileAccess.Read, sharing,
                bufferSize: 1, FileOptions.SequentialScan);
            _streams.Add(stream);
            return stream;
        }

        public void Dispose()
        {
            foreach (FileStream stream in _streams)
                stream.Dispose();
        }
    }

    internal static string CopyStorageFileVerified(
        string source, string temporaryDestination, CancellationToken token, Action<long> copyProgress,
        Action<long>? verificationProgress = null, bool verifyDestinationImmediately = true)
    {
        RequireStoragePath(source, directory: false);
        RequireStorageDirectory(Path.GetDirectoryName(temporaryDestination)!);
        // The source cannot be modified, renamed or deleted while copying and hashing.
        using var lease = new FileStream(
            StorageMigrationNativeMethods.Extended(source),
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read);
        string sourceHash = StorageMigrationNativeMethods.CopyStreamsAndHash(
            source,
            temporaryDestination,
            copyProgress,
            token);
        if (verifyDestinationImmediately &&
            !string.Equals(sourceHash, HashStorageFile(temporaryDestination, token, verificationProgress), StringComparison.Ordinal))
        {
            throw new IOException($"Content verification failed for '{source}'. Both locations have been preserved.");
        }

        return sourceHash;
    }
}
