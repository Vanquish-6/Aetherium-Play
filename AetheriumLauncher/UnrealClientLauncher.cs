using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace AcLegacyLauncher;

/** Unreal is a separate client: no native image patches, DirectDraw or DLL injection. */
public static class UnrealClientLauncher
{
    private static readonly string[] ExecutableNames = ["ACDM-Win64-Shipping.exe", "ACDM.exe"];

    public static string? FindInstalledDirectory(string? preferred) => FindInstalledDirectories(preferred).FirstOrDefault();

    internal static IEnumerable<string> FindInstalledDirectories(string? preferred)
    {
        var candidates = new List<string?> { preferred };
        var marker = Path.Combine(AppContext.BaseDirectory, "unreal.install.path");
        try { if (File.Exists(marker)) candidates.Add(File.ReadAllText(marker).Trim()); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        var managed = UnrealClientInstaller.GetManagedInstallDirectories(UnrealClientInstaller.DefaultInstallDirectory);
        // A saved path can still point at the managed folder an update recovered from.
        candidates.RemoveAll(candidate => IsManagedDirectory(candidate, managed));
        candidates.AddRange(managed);
        candidates.Add(@"C:\ACDM-Unreal\Windows");
        candidates.Add(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","Windows")));
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var candidate in candidates)
        {
            if (string.IsNullOrWhiteSpace(candidate)) continue;
            string directory;
            try
            {
                directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate));
                if (!seen.Add(directory)) continue;
                _ = ResolveExecutable(directory);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
            {
                continue;
            }
            yield return directory;
        }
    }

    private static bool IsManagedDirectory(string? candidate, string[] managed)
    {
        if (string.IsNullOrWhiteSpace(candidate)) return false;
        try
        {
            var directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate));
            return managed.Contains(directory, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception error) when (error is ArgumentException or IOException or NotSupportedException)
        {
            return false;
        }
    }

    public static string ResolveExecutable(string directory)
    {
        var root = Path.GetFullPath(directory);
        // Shipping builds name the game ACDM-Win64-Shipping.exe; Development builds use ACDM.exe.
        foreach (var folder in new[] { @"ACDM\Binaries\Win64", @"Windows\ACDM\Binaries\Win64", @"Binaries\Win64" })
        foreach (var name in ExecutableNames)
        {
            var candidate = Path.Combine(root, folder, name);
            if (File.Exists(candidate)) return candidate;
        }
        throw new FileNotFoundException("Choose the installed Unreal client folder (containing ACDM.exe).");
    }

    internal static void RequireClosedForInstall()
    {
        foreach (var executable in ExecutableNames)
        {
            var processes = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(executable));
            foreach (var process in processes) process.Dispose();
            if (processes.Length != 0)
                throw new InvalidOperationException("Close Unreal, then try the install again.");
        }
    }

    public static void Validate(LaunchConfig config)
    {
        config.SyncSelectedSlotToLaunchFields();
        _ = ResolveExecutable(config.UnrealInstallPath);
        if (string.IsNullOrWhiteSpace(config.TicketKey) || string.IsNullOrEmpty(config.VArg))
            throw new InvalidOperationException("Account name and password are required.");
        if (config.Port is not (AetheriumInstallationConfiguration.WhiteServerPort or AetheriumInstallationConfiguration.RedServerPort))
            throw new InvalidOperationException("Choose Aetherium White or Red.");
    }

    internal static ProcessStartInfo BuildStartInfo(LaunchConfig config, string address, string userDirectory)
    {
        Validate(config);
        if (!IPAddress.TryParse(address, out var parsed) || parsed.AddressFamily != AddressFamily.InterNetwork)
            throw new InvalidOperationException("The selected realm has no IPv4 address.");
        var executable = ResolveExecutable(config.UnrealInstallPath);
        var dataDirectory = UnrealGameData.GetDirectory(userDirectory, config.Port);
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = Path.GetDirectoryName(executable)!,
            UseShellExecute = false,
            // Unreal parses the raw command line and expects quotes after the equals sign.
            Arguments = $"-ACDMOnline -ACDMServer={parsed} -ACDMPort={config.Port} -UserDir=\"{userDirectory}\" " +
                $"-ACDMPortalDat=\"{Path.Combine(dataDirectory, "portal.dat")}\" " +
                $"-ACDMCellDat=\"{Path.Combine(dataDirectory, "cell.dat")}\" " +
                $"-ABSLOG=\"{UnrealDiagnostics.GetClientLogPath(userDirectory, config.Port)}\"",
        };
        // Set only the child's environment. Never place the password in argv,
        // launcher status strings, Unreal's command-line log, or a handoff file.
        start.Environment["ACDM_ACCOUNT"] = config.TicketKey;
        start.Environment["ACDM_PASSWORD"] = config.VArg;
        return start;
    }

    internal static string GetUserDirectory(string slotId) => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Aetherium", "Unreal", $"Slot{slotId}");

    private static string GetProjectDirectory(string executable) =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(executable)!, "..", ".."));

    internal static void PrepareGameData(LaunchConfig config, CancellationToken cancellationToken,
        Action<string>? report = null, bool refreshPatches = false)
    {
        config.SyncSelectedSlotToLaunchFields();
        var executable = ResolveExecutable(config.UnrealInstallPath);
        using var installLock = UnrealClientInstaller.LockManagedInstallForLaunch(executable);
        var projectDirectory = GetProjectDirectory(executable);
        var userDirectory = GetUserDirectory(config.SelectedSlotId);
        if (refreshPatches)
        {
            RequireClosedForInstall();
            using var verified = UnrealReleaseVerifier.OpenVerifiedExecutable(projectDirectory, executable);
        }
        PrepareGameData(config, projectDirectory, userDirectory, cancellationToken, report);
        if (refreshPatches)
            UnrealGameData.ArchivePatchCaches(UnrealGameData.GetDirectory(userDirectory, config.Port), cancellationToken, report);
    }

    private static void PrepareGameData(LaunchConfig config, string projectDirectory, string userDirectory,
        CancellationToken cancellationToken, Action<string>? report)
    {
        var dataDirectory = UnrealGameData.GetDirectory(userDirectory, config.Port);
        var classicDirectories = UnrealGameData.FindClassicDirectories(config.InstallPath);
        UnrealGameData.EnsureReady(dataDirectory, classicDirectories, Path.Combine(projectDirectory, "Data"), cancellationToken, report);
    }

    public static ClientLaunchResult Start(LaunchConfig config, CancellationToken cancellationToken)
    {
        config.SyncSelectedSlotToLaunchFields();
        var diagnostics = UnrealDiagnostics.Begin(GetUserDirectory(config.SelectedSlotId), config.Port, repair: false);
        try { return Start(config, cancellationToken, diagnostics); }
        catch (Exception error)
        {
            diagnostics.Failure(error);
            throw;
        }
    }

    internal static ClientLaunchResult Start(LaunchConfig config, CancellationToken cancellationToken, UnrealDiagnostics diagnostics)
    {
        Validate(config);
        cancellationToken.ThrowIfCancellationRequested();
        diagnostics.Write($"Resolving the selected world on port {config.Port}");
        var address = Dns.GetHostAddresses(config.Host).FirstOrDefault(ip => ip.AddressFamily == AddressFamily.InterNetwork)
            ?? throw new InvalidOperationException("Unable to resolve the selected realm.");
        var userDirectory = GetUserDirectory(config.SelectedSlotId);
        var start = BuildStartInfo(config, address.ToString(), userDirectory);
        using var installLock = UnrealClientInstaller.LockManagedInstallForLaunch(start.FileName);
        var projectDirectory = GetProjectDirectory(start.FileName);
        diagnostics.Write($"Checking the signed Unreal client in {projectDirectory}");
        Process process;
        using (UnrealReleaseVerifier.OpenVerifiedExecutable(projectDirectory, start.FileName, UnrealReleaseVerifier.PublicKeys, out var version))
        {
            diagnostics.Write($"Verified Unreal release {version}");
            PrepareGameData(config, projectDirectory, userDirectory, cancellationToken, diagnostics.Write);
            cancellationToken.ThrowIfCancellationRequested();
            diagnostics.Write("Starting Unreal with the selected game data");
            process = Process.Start(start) ?? throw new InvalidOperationException("Unable to start the Unreal client.");
        }
        diagnostics.Write($"Unreal started (process {process.Id})");
        diagnostics.TrackExit(process);
        // A direct launch can offer a route back to this exact launcher.
        try
        {
            File.WriteAllText(Path.Combine(projectDirectory, "LauncherPath.txt"), Environment.ProcessPath!);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return new ClientLaunchResult
        {
            InstallDirectory = config.UnrealInstallPath,
            WorkingDirectory = start.WorkingDirectory,
            Arguments = start.Arguments,
            Process = process,
            SlotId = config.SelectedSlotId,
            LaunchDetail = $"Unreal client: {(config.Port == AetheriumInstallationConfiguration.RedServerPort ? "Red" : "White")}",
        };
    }
}
