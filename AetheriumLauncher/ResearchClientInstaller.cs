using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace AcLegacyLauncher;

/// <summary>
/// Builds the Aetherium Research game folder: the player's own client program
/// files plus a pinned download with the world's map, its portal data and the
/// spell research add-in. The folder is separate from the White/Red install
/// because the two use different map files.
/// </summary>
internal static class ResearchClientInstaller
{
    internal const string PackUrl = "https://aetherium.ac/downloads/research/research-pack-1.zip";
    internal const long PackSize = 170_403_281;
    internal const string PackSha256 = "c8e0f046aa21b06ee13efbab9b7d756042d28257bfa8a0efed78594f1001dc4b";

    private const string MarkerName = "research.pack";
    private const string OriginalHelpName = "ACmvhlp_orig.dll";
    private const string HelpName = "ACmvhlp.dll";
    private const int DownloadAttempts = 4;

    private static readonly string[] DataNames = ["cell.dat", "portal.dat"];

    /// <summary>Pack files which must stay byte-identical; the client rewrites the DATs.</summary>
    private static readonly (string Name, string Sha256)[] AddInFiles =
    [
        ("SpellResearch.dll", "85e918c1d1030757fc01b35d727ce281986e94ab4f272e33e985dd9c7cd71d18"),
        (HelpName, "24cdc7b65082cb93c0992af4e3bbf1faa55468b41fb044bdfa159b4e94bf3f93"),
    ];

    internal static string DefaultDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AetheriumPlay", "Research", "client");

    /// <summary>Returns the ready game folder, or null if the player declined.</summary>
    internal static string? EnsureReady(IWin32Window owner, string classicDirectory) =>
        EnsureReady(owner, classicDirectory, DefaultDirectory);

    private static string? EnsureReady(IWin32Window owner, string classicDirectory, string directory)
    {
        var source = Path.GetFullPath(classicDirectory);
        if (!File.Exists(Path.Combine(source, "client.exe")))
            throw new InvalidOperationException(
                "Aetherium Research is built from your Dark Majesty game folder. " +
                "Choose that folder under Install first.");

        if (!IsPackInstalled(directory))
        {
            var prompt =
                $"Set up Aetherium Research? This downloads {PackSize / (1024 * 1024)} MB once and " +
                "makes a separate copy of the game for it. Your White and Red install is not changed.";
            if (MessageBox.Show(owner, prompt, "Aetherium Play", MessageBoxButtons.YesNo,
                    MessageBoxIcon.Information) != DialogResult.Yes)
                return null;

            using var form = new DownloadProgressForm(
                "Setting up Aetherium Research",
                (progress, token) => InstallPackAsync(directory, progress, token),
                describeFailure: _ => null);
            form.ShowDialog(owner);
            if (form.ExitCode == 2) return null;
            if (form.ExitCode != 0)
                throw form.Failure ?? new InvalidOperationException("Aetherium Research setup did not finish.");
        }

        CopyClientProgram(source, directory);
        return directory;
    }

    internal static bool IsPackInstalled(string directory)
    {
        var marker = Path.Combine(directory, MarkerName);
        return File.Exists(marker) &&
               File.ReadAllText(marker).Trim().Equals(PackSha256, StringComparison.OrdinalIgnoreCase) &&
               DataNames.All(name => File.Exists(Path.Combine(directory, name))) &&
               AddInFiles.All(file => Matches(Path.Combine(directory, file.Name), file.Sha256));
    }

    /// <summary>
    /// Mirror the top-level program files of the player's install. The DATs and
    /// the add-in come from the pack and are never taken from that install.
    /// </summary>
    internal static void CopyClientProgram(string source, string directory)
    {
        Directory.CreateDirectory(directory);
        foreach (var path in Directory.EnumerateFiles(source))
        {
            var name = Path.GetFileName(path);
            var extension = Path.GetExtension(name);
            if (DataNames.Contains(name, StringComparer.OrdinalIgnoreCase) ||
                AddInFiles.Any(file => file.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) ||
                name.Equals(OriginalHelpName, StringComparison.OrdinalIgnoreCase) ||
                !(extension.Equals(".exe", StringComparison.OrdinalIgnoreCase) ||
                  extension.Equals(".dll", StringComparison.OrdinalIgnoreCase) ||
                  extension.Equals(".m20", StringComparison.OrdinalIgnoreCase) ||
                  extension.Equals(".ico", StringComparison.OrdinalIgnoreCase) ||
                  extension.Equals(".ini", StringComparison.OrdinalIgnoreCase) ||
                  extension.Equals(".map", StringComparison.OrdinalIgnoreCase)) ||
                name.StartsWith("Aetheri", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("AcLegacy", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("unins", StringComparison.OrdinalIgnoreCase))
                continue;
            CopyIfDifferent(path, Path.Combine(directory, name));
        }

        // The add-in loads in front of the client's help library, which stays
        // beside it under another name. An install which already carries the
        // add-in keeps that original as ACmvhlp_orig.dll.
        var original = Path.Combine(source, OriginalHelpName);
        if (!File.Exists(original)) original = Path.Combine(source, HelpName);
        if (!File.Exists(original) || Matches(original, AddInFiles[1].Sha256))
            throw new InvalidOperationException($"Your game folder is missing the original {HelpName}.");
        CopyIfDifferent(original, Path.Combine(directory, OriginalHelpName));
    }

    private static void CopyIfDifferent(string source, string destination)
    {
        var from = new FileInfo(source);
        var to = new FileInfo(destination);
        if (to.Exists && to.Length == from.Length && to.LastWriteTimeUtc == from.LastWriteTimeUtc)
            return;
        File.Copy(source, destination, overwrite: true);
        File.SetAttributes(destination, FileAttributes.Normal);
    }

    private static bool Matches(string path, string sha256)
    {
        if (!File.Exists(path)) return false;
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).Equals(sha256, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task InstallPackAsync(
        string directory, IProgress<double> progress, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(directory);
        var package = Path.Combine(directory, "research-pack.zip.partial");
        await DownloadAsync(package, progress, cancellationToken);

        await Task.Run(() =>
        {
            if (!Matches(package, PackSha256))
            {
                File.Delete(package);
                throw new InvalidDataException(
                    "The Aetherium Research download failed its check. Press Play to download it again.");
            }

            File.Delete(Path.Combine(directory, MarkerName));
            using (var archive = ZipFile.OpenRead(package))
            {
                foreach (var name in DataNames.Concat(AddInFiles.Select(file => file.Name)))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var entry = archive.GetEntry(name)
                        ?? throw new InvalidDataException($"The download is missing {name}.");
                    entry.ExtractToFile(Path.Combine(directory, name), overwrite: true);
                }
            }

            File.WriteAllText(Path.Combine(directory, MarkerName), PackSha256);
            File.Delete(package);
        }, cancellationToken);
        progress.Report(100);
    }

    private static async Task DownloadAsync(
        string package, IProgress<double> progress, CancellationToken cancellationToken)
    {
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var have = File.Exists(package) ? new FileInfo(package).Length : 0;
                if (have == PackSize) return;
                if (have > PackSize) { File.Delete(package); have = 0; }

                using var request = new HttpRequestMessage(HttpMethod.Get, PackUrl);
                if (have > 0) request.Headers.Range = new RangeHeaderValue(have, null);
                using var response = await http.SendAsync(
                    request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                response.EnsureSuccessStatusCode();
                var resumed = response.StatusCode == HttpStatusCode.PartialContent;
                if (!resumed) have = 0;

                await using var input = await response.Content.ReadAsStreamAsync(cancellationToken);
                await using var output = new FileStream(
                    package, resumed ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None);
                var buffer = new byte[1 << 20];
                while (true)
                {
                    using var idle = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    idle.CancelAfter(TimeSpan.FromSeconds(60));
                    var read = await input.ReadAsync(buffer, idle.Token);
                    if (read == 0) break;
                    have += read;
                    if (have > PackSize) throw new InvalidDataException("The download is larger than expected.");
                    await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                    progress.Report(Math.Min(95, have * 95.0 / PackSize));
                }
                if (have == PackSize) return;
                throw new IOException("The download stopped early.");
            }
            catch (Exception error) when (attempt < DownloadAttempts &&
                !cancellationToken.IsCancellationRequested &&
                error is IOException or HttpRequestException or OperationCanceledException)
            {
                await Task.Delay(TimeSpan.FromSeconds(2 * attempt), cancellationToken);
            }
        }
    }
}
