using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace AcLegacyLauncher;

internal sealed class UnrealDiagnostics
{
    private const int MaxLogReadBytes = 128 * 1024;
    private static readonly Regex WindowsUserPath = new(@"\b[A-Z]:[\\/]Users[\\/][^\\/\r\n]+(?=[\\/])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly string[] RuntimeEvents =
    [
        "IntroUI/CharGen graphics load failed",
        "Loaded retained OpeningUI/IntroUI/CharGen graphics",
        "CLIDAT Update_Control start",
        "CLIDAT download complete",
        "CLIDAT committed",
        "CLIDAT blob opcode=",
        "Loaded CLIDAT sidecar",
        "Rejected CLIDAT sidecar",
        "Rejected legacy CLIDAT sidecar",
        "Ignored malformed CLIDAT sidecar",
        "Truncated CLIDAT sidecar",
        "Cannot commit CLIDAT",
    ];

    private readonly string path;

    private UnrealDiagnostics(string path) => this.path = path;

    internal static UnrealDiagnostics Begin(string userDirectory, int port, bool repair)
    {
        var path = GetLauncherLogPath(userDirectory, port, repair);
        var operation = repair ? "Repair" : "Play";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, FormatLine($"{operation} started with Aetherium Play {UpdateChecker.CurrentVersion}"));
            if (!repair) File.Delete(GetWorldEntryLogPath(userDirectory, port));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return new UnrealDiagnostics(path);
    }

    internal void Write(string message)
    {
        try { File.AppendAllText(path, FormatLine(message)); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    internal void Failure(Exception error) =>
        Write($"Stopped ({error.GetType().Name}, 0x{error.HResult:X8})");

    internal void TrackExit(Process process)
    {
        try
        {
            process.Exited += (_, _) =>
            {
                try { Write($"Unreal exited with code 0x{process.ExitCode:X8}"); }
                catch (InvalidOperationException) { }
            };
            process.EnableRaisingEvents = true;
        }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }

    internal static string GetClientLogPath(string userDirectory, int port) =>
        Path.Combine(GetLogDirectory(userDirectory, port), "unreal-client.log");

    internal static string GetWorldEntryLogPath(string userDirectory, int port) =>
        Path.Combine(GetLogDirectory(userDirectory, port), "unreal-world-entry.log");

    private static string GetLauncherLogPath(string userDirectory, int port, bool repair) =>
        Path.Combine(GetLogDirectory(userDirectory, port), repair ? "launcher-repair.log" : "launcher-play.log");

    private static string GetLogDirectory(string userDirectory, int port) =>
        Path.Combine(Path.GetDirectoryName(UnrealGameData.GetDirectory(userDirectory, port))!, "Diagnostics");

    internal static string BuildReport(string userDirectory, int port)
    {
        var data = UnrealGameData.GetDirectory(userDirectory, port);
        var portalPath = Path.Combine(data, "portal.dat");
        var cellPath = Path.Combine(data, "cell.dat");
        var portal = UnrealDatProbe.Inspect(portalPath, findIntroArt: true);
        var report = new StringBuilder();
        report.AppendLine($"Aetherium Play {UpdateChecker.CurrentVersion} | Unreal diagnostics");
        report.AppendLine($"{Path.GetFileName(userDirectory)} | {(port == AetheriumInstallationConfiguration.RedServerPort ? "Red" : "White")}");
        report.AppendLine($"Captured at {DateTimeOffset.UtcNow:O}");
        report.AppendLine();
        report.AppendLine($"Game data folder  {data}");
        report.AppendLine($"portal.dat  {portal.Describe()}");
        report.AppendLine($"cell.dat  {UnrealDatProbe.Inspect(cellPath).Describe()}");
        report.AppendLine($"portal patch  {UnrealDatProbe.InspectPatch(portalPath, findIntroArt: portal.HasIntroArt == false, verifyBaseline: true).Describe()}");
        report.AppendLine($"cell patch  {UnrealDatProbe.InspectPatch(cellPath, verifyBaseline: true).Describe()}");

        var playLog = ReadTail(GetLauncherLogPath(userDirectory, port, repair: false));
        AppendSection(report, "Last Play attempt", playLog);
        var repairLog = ReadTail(GetLauncherLogPath(userDirectory, port, repair: true));
        if (repairLog.Length != 0) AppendSection(report, "Last Repair Unreal attempt", repairLog);

        var clientLog = ReadTail(GetClientLogPath(userDirectory, port));
        var relevant = clientLog.Split('\n').Where(IsRuntimeEvent).TakeLast(20);
        AppendSection(report, "Recent Unreal update and startup events", string.Join('\n', relevant).Trim(),
            "Client runtime trace unavailable. The data and patch revisions above are read from the player's files.");
        var worldEntryLog = ReadTail(GetWorldEntryLogPath(userDirectory, port));
        AppendSection(report, "Unreal world entry", worldEntryLog,
            "No spawn position or terrain trace was recorded for this Play attempt.");
        return RedactPaths(report.ToString());
    }

    private static void AppendSection(StringBuilder report, string title, string contents, string empty = "No attempt recorded yet.")
    {
        report.AppendLine().AppendLine(title);
        report.AppendLine(contents.Length == 0 ? empty : contents);
    }

    private static bool IsRuntimeEvent(string line) => line.Contains("LogACDMRuntime:", StringComparison.Ordinal) &&
        RuntimeEvents.Any(message => line.Contains(message, StringComparison.Ordinal));

    private static string ReadTail(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var length = stream.Length;
            var bytes = new byte[(int)Math.Min(MaxLogReadBytes, length)];
            stream.Position = length - bytes.Length;
            var count = stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
            var text = Encoding.UTF8.GetString(bytes, 0, count);
            return length > bytes.Length ? text[(text.IndexOf('\n') + 1)..].Trim() : text.Trim();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return string.Empty; }
    }

    private static string FormatLine(string message) => $"[{DateTimeOffset.UtcNow:O}] {RedactPaths(message)}{Environment.NewLine}";

    private static string RedactPaths(string value)
    {
        foreach (var (folder, label) in new[]
        {
            (Environment.SpecialFolder.LocalApplicationData, "%LOCALAPPDATA%"),
            (Environment.SpecialFolder.UserProfile, "%USERPROFILE%"),
        })
        {
            var path = Environment.GetFolderPath(folder);
            if (string.IsNullOrEmpty(path)) continue;
            value = value.Replace(path, label, StringComparison.OrdinalIgnoreCase)
                         .Replace(path.Replace('\\', '/'), label, StringComparison.OrdinalIgnoreCase);
        }
        return WindowsUserPath.Replace(value, "<Windows profile>");
    }
}
