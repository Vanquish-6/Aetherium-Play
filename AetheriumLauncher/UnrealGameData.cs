using System.Buffers.Binary;

namespace AcLegacyLauncher;

internal static class UnrealGameData
{
    private const int HeaderOffset = 0x12c;
    private const int HeaderSize = 32;
    private const uint HeaderMagic = 0x5442;
    private const uint InvalidRoot = 0xcdcdcdcdu;
    private const uint MaxBlockSize = 1024 * 1024;

    internal static string GetDirectory(string userDirectory, int port) => Path.Combine(userDirectory,
        port == AetheriumInstallationConfiguration.RedServerPort ? "Red" : "White", "Data");

    internal static IEnumerable<string> FindClassicDirectories(string? configured)
    {
        if (!string.IsNullOrWhiteSpace(configured))
        {
            var selected = ClientLauncher.ResolveInstallDirectory(configured) ?? configured.Trim();
            yield return selected;
            if (Directory.Exists(selected) && !File.Exists(Path.Combine(selected, GameInstallLayout.ClientFileName)) &&
                GameInstallLayout.FindCompleteInstallUnder(selected) is { } nested)
                yield return nested;
        }

        foreach (var directory in GameInstallLayout.EnumerateCandidates())
            yield return directory;
    }

    internal static void EnsureReady(string directory, IEnumerable<string> classicDirectories,
        string packagedDirectory, CancellationToken cancellationToken)
    {
        using var targetLease = SharedDatLaunchGate.AcquireWhenAvailable(directory, cancellationToken);
        var needed = GameInstallLayout.RequiredDataFiles
            .Where(name => !HasUsableHeader(Path.Combine(directory, name))).ToArray();
        if (needed.Length == 0) return;

        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)),
        };
        foreach (var candidate in classicDirectories)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Directory.Exists(candidate)) continue;
            var classic = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate));
            if (!visited.Add(classic)) continue;

            // Classic can promote a pair while Unreal starts. Read it under the same seed lease.
            using var sourceLease = SharedDatLaunchGate.AcquireWhenAvailable(classic, cancellationToken);
            try
            {
                ClientDatWorkspace.RecoverPendingSeedPromotion(classic);
                if (!HasUsablePair(classic)) continue;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                continue;
            }

            CopyNeededFiles(classic, directory, needed, cancellationToken);
            return;
        }

        if (HasUsablePair(packagedDirectory))
        {
            CopyNeededFiles(packagedDirectory, directory, needed, cancellationToken);
            return;
        }

        throw new FileNotFoundException("Unreal needs readable portal.dat and cell.dat. " +
            "Select Classic in Aetherium Play, then use Room > Browse Install Folder to choose your Dark Majesty folder. " +
            "Aetherium Play Setup can install the Classic files if they are missing.");
    }

    private static bool HasUsablePair(string directory) =>
        GameInstallLayout.RequiredDataFiles.All(name => HasUsableHeader(Path.Combine(directory, name)));

    private static bool HasUsableHeader(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return HasUsableHeader(stream);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException or EndOfStreamException)
        {
            return false;
        }
    }

    private static bool HasUsableHeader(FileStream stream)
    {
        if (stream.Length < HeaderOffset + HeaderSize) return false;
        Span<byte> header = stackalloc byte[HeaderSize];
        stream.Position = HeaderOffset;
        stream.ReadExactly(header);
        var magic = BinaryPrimitives.ReadUInt32LittleEndian(header);
        var blockSize = BinaryPrimitives.ReadUInt32LittleEndian(header[4..]);
        var logicalSize = BinaryPrimitives.ReadUInt32LittleEndian(header[8..]);
        var root = BinaryPrimitives.ReadUInt32LittleEndian(header[28..]);
        return magic == HeaderMagic && blockSize is > sizeof(uint) and <= MaxBlockSize &&
               (blockSize & (blockSize - 1)) == 0 && logicalSize >= HeaderOffset + HeaderSize &&
               logicalSize <= stream.Length && root is not (0 or InvalidRoot) && root <= logicalSize - sizeof(uint);
    }

    private static void CopyNeededFiles(string sourceDirectory, string directory, IEnumerable<string> needed,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(directory);
        foreach (var name in needed)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var sourcePath = Path.Combine(sourceDirectory, name);
            var target = Path.Combine(directory, name);
            var pending = target + ".seed-" + Guid.NewGuid().ToString("N");
            try
            {
                using (var source = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var output = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    if (!HasUsableHeader(source))
                        throw new InvalidDataException($"The game data source changed while preparing {name}.");
                    source.Position = 0;
                    source.CopyToAsync(output, 1024 * 1024, cancellationToken).GetAwaiter().GetResult();
                    output.Flush(flushToDisk: true);
                }
                cancellationToken.ThrowIfCancellationRequested();

                // This patch cache belongs to the old base file. Archive it so Unreal can rebuild it.
                var sidecar = Path.ChangeExtension(target, ".clidat");
                if (File.Exists(sidecar)) File.Move(sidecar, sidecar + ".backup-" + Guid.NewGuid().ToString("N"));
                File.Move(pending, target, overwrite: true);
            }
            finally
            {
                if (File.Exists(pending)) File.Delete(pending);
            }
        }
    }
}
