namespace AcLegacyLauncher;

internal sealed class UnrealBaseDataMissingException()
    : IOException("Unreal needs a readable portal.dat and cell.dat pair.")
{
}

internal static class UnrealGameData
{
    private const string PortalFile = "portal.dat";
    private const string CellFile = "cell.dat";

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
        string packagedDirectory, CancellationToken cancellationToken, Action<string>? report = null,
        string? downloadedDirectory = null)
    {
        report?.Invoke($"Preparing slot data in {directory}");
        using var targetLease = SharedDatLaunchGate.AcquireWhenAvailable(directory, cancellationToken);
        var portalPath = Path.Combine(directory, PortalFile);
        var cellPath = Path.Combine(directory, CellFile);
        var portal = UnrealDatProbe.Inspect(portalPath, findIntroArt: true);
        var cell = UnrealDatProbe.Inspect(cellPath);
        var portalPatch = UnrealDatProbe.InspectPatch(portalPath, findIntroArt: portal.HasIntroArt == false);
        report?.Invoke($"Slot {PortalFile}  {portal.Describe()}");
        report?.Invoke($"Slot {CellFile}  {cell.Describe()}");
        report?.Invoke($"Slot portal patch  {portalPatch.Describe()}");
        report?.Invoke($"Slot cell patch  {UnrealDatProbe.InspectPatch(cellPath).Describe()}");

        var needed = new List<string>();
        if (!portal.IsReadable) needed.Add(PortalFile);
        if (!cell.IsReadable) needed.Add(CellFile);
        var introArtMissing = portal.HasIntroArt == false && portalPatch.HasIntroArt != true;
        if (needed.Count == 0 && !introArtMissing)
        {
            report?.Invoke("Using the existing slot data");
            return;
        }

        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)),
        };
        var candidates = classicDirectories.Select(path => new Seed(path, "Classic", IsClassic: true))
            .Append(new Seed(packagedDirectory, "Packaged Unreal"))
            .Append(new Seed(downloadedDirectory ?? UnrealBaseDataInstaller.DataDirectory, "Downloaded Unreal"));
        Seed? fallback = null;
        foreach (var candidate in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Directory.Exists(candidate.Directory))
            {
                report?.Invoke($"{candidate.Label} source missing  {candidate.Directory}");
                continue;
            }

            var seed = candidate with { Directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate.Directory)) };
            if (!visited.Add(seed.Directory)) continue;
            // Classic can promote a pair while Unreal starts. Read it under the same seed lease.
            using var sourceLease = seed.Acquire(cancellationToken);
            if (!TryInspectSeed(seed, report, out var seedHasIntroArt)) continue;
            if ((!portal.IsReadable || introArtMissing) && !seedHasIntroArt)
            {
                fallback ??= seed;
                report?.Invoke($"Checking other sources for IntroUI record 0x{UnrealDatProbe.IntroArtId:X8}");
                continue;
            }

            if (introArtMissing) needed.Insert(0, PortalFile);
            PublishFiles(seed, directory, needed, cancellationToken, report);
            return;
        }

        if (needed.Count == 0)
        {
            report?.Invoke($"IntroUI record 0x{UnrealDatProbe.IntroArtId:X8} was absent from the local sources. Keeping the slot data for the game update.");
            return;
        }
        if (fallback is { } usable)
        {
            using var sourceLease = usable.Acquire(cancellationToken);
            if (TryInspectSeed(usable, report, out _))
            {
                report?.Invoke($"Preparing base files for the game update. IntroUI record 0x{UnrealDatProbe.IntroArtId:X8} was absent from the local sources.");
                PublishFiles(usable, directory, needed, cancellationToken, report);
                return;
            }
        }

        throw new UnrealBaseDataMissingException();
    }

    private static bool TryInspectSeed(Seed seed, Action<string>? report, out bool hasIntroArt)
    {
        hasIntroArt = false;
        report?.Invoke($"Inspecting {seed.Label} source  {seed.Directory}");
        try
        {
            if (seed.IsClassic) ClientDatWorkspace.RecoverPendingSeedPromotion(seed.Directory);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            report?.Invoke($"Classic seed recovery failed ({error.GetType().Name}, 0x{error.HResult:X8})");
            return false;
        }

        var portal = UnrealDatProbe.Inspect(Path.Combine(seed.Directory, PortalFile), findIntroArt: true);
        var cell = UnrealDatProbe.Inspect(Path.Combine(seed.Directory, CellFile));
        report?.Invoke($"{seed.Label} {PortalFile}  {portal.Describe()}");
        report?.Invoke($"{seed.Label} {CellFile}  {cell.Describe()}");
        hasIntroArt = portal.HasIntroArt == true;
        return portal.IsReadable && cell.IsReadable;
    }

    private readonly record struct Seed(string Directory, string Label, bool IsClassic = false)
    {
        internal SharedDatLaunchLease Acquire(CancellationToken cancellationToken) =>
            SharedDatLaunchGate.AcquireWhenAvailable(Directory, cancellationToken);
    }

    internal static void ArchivePatchCaches(string directory, CancellationToken cancellationToken, Action<string>? report = null)
    {
        using var lease = SharedDatLaunchGate.AcquireWhenAvailable(directory, cancellationToken);
        foreach (var name in GameInstallLayout.RequiredDataFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ArchivePatch(Path.Combine(directory, name), report);
        }
    }

    private static void ArchivePatch(string datPath, Action<string>? report)
    {
        var sidecar = Path.ChangeExtension(datPath, ".clidat");
        if (!File.Exists(sidecar)) return;
        File.Move(sidecar, sidecar + ".backup-" + Guid.NewGuid().ToString("N"));
        report?.Invoke($"Archived the previous patch cache for {Path.GetFileName(datPath)}");
    }

    private static void PublishFiles(Seed seed, string directory, IEnumerable<string> needed,
        CancellationToken cancellationToken, Action<string>? report)
    {
        report?.Invoke($"Selected {seed.Label} source  {seed.Directory}");
        Directory.CreateDirectory(directory);
        foreach (var name in needed)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var sourcePath = Path.Combine(seed.Directory, name);
            var target = Path.Combine(directory, name);
            var pending = target + ".seed-" + Guid.NewGuid().ToString("N");
            try
            {
                using (var source = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var output = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    var header = UnrealDatProbe.ReadHeader(source);
                    report?.Invoke($"Copying {name}  {source.Length} bytes, revision {header.Iteration}");
                    source.Position = 0;
                    source.CopyToAsync(output, 1024 * 1024, cancellationToken).GetAwaiter().GetResult();
                    output.Flush(flushToDisk: true);
                }
                cancellationToken.ThrowIfCancellationRequested();

                // This patch cache belongs to the old base file. Archive it so Unreal can rebuild it.
                ArchivePatch(target, report);
                File.Move(pending, target, overwrite: true);
                report?.Invoke($"Prepared {name} from {seed.Label} data");
            }
            finally
            {
                if (File.Exists(pending)) File.Delete(pending);
            }
        }
    }
}
