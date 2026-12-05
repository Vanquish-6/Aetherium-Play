namespace AcLegacyLauncher;

internal static class UnrealBaseDataInstaller
{
    internal static string DataDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AetheriumPlay", "Unreal", "BaseData");

    internal static bool HasData(string directory) => GameInstallLayout.RequiredDataFiles.All(name =>
        UnrealDatProbe.Inspect(Path.Combine(directory, name)).IsReadable);

    internal static async Task EnsureReadyAsync(IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var destination = DataDirectory;
        using var lease = SharedDatLaunchGate.AcquireWhenAvailable(destination, cancellationToken);
        if (HasData(destination))
        {
            progress?.Report(100);
            return;
        }

        var work = Path.Combine(Path.GetDirectoryName(destination)!, "BaseData-" + Guid.NewGuid().ToString("N"));
        try
        {
            var extracted = Path.Combine(work, "Data");
            await CommunityGameInstallerBootstrap.ExtractUnrealBaseDataAsync(work, extracted, progress, cancellationToken);
            if (!HasData(extracted))
                throw new InvalidDataException("The verified installer did not produce readable Unreal base DATs.");

            cancellationToken.ThrowIfCancellationRequested();
            Directory.CreateDirectory(destination);
            foreach (var name in GameInstallLayout.RequiredDataFiles)
                File.Move(Path.Combine(extracted, name), Path.Combine(destination, name), overwrite: true);
            progress?.Report(100);
        }
        finally
        {
            try { if (Directory.Exists(work)) Directory.Delete(work, recursive: true); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }
}
