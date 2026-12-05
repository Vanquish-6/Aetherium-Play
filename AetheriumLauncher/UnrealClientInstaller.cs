using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AcLegacyLauncher;

/// <summary>
/// Installs signed Unreal releases into the launcher's managed folder. Downloads can
/// resume, and the installed client stays available until its replacement is verified.
/// </summary>
internal static class UnrealClientInstaller
{
    internal const string CatalogUrl = "https://aetherium.ac/downloads/unreal/unreal-download.json";
    internal const long MaximumPackageBytes = 8L * 1024 * 1024 * 1024;
    private const string Product = "acdm-unreal-download";
    private const string ActiveInstallFileName = "active-install.txt";
    private const int DownloadAttempts = 3;
    private static readonly TimeSpan DownloadReadTimeout = TimeSpan.FromSeconds(60);
    private static readonly HashSet<string> DownloadHosts =
        new(StringComparer.OrdinalIgnoreCase) { "aetherium.ac", "downloads.aetherium.ac" };

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNameCaseInsensitive = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    internal static string DefaultInstallDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AetheriumPlay", "Unreal", "Windows");

    internal static async Task<string?> EnsureReadyAsync(
        IWin32Window owner, string? preferred, CancellationToken cancellationToken, bool reinstall = false,
        Action<string>? report = null)
    {
        RestoreInterruptedInstall();
        UnrealDownloadCatalog catalog;
        try
        {
            catalog = await FetchCatalogAsync(cancellationToken);
        }
        catch (Exception error) when (!reinstall && error is (UnrealDownloadUnavailableException or
            IOException or InvalidDataException or CryptographicException or JsonException))
        {
            var offline = await Task.Run(() => FindVerifiedInstall(preferred, null, cancellationToken), cancellationToken);
            if (offline is not null) return offline;
            throw;
        }

        if (!reinstall)
        {
            var current = await Task.Run(() => FindVerifiedInstall(preferred, catalog.Version, cancellationToken), cancellationToken);
            if (current is not null) return current;
        }

        cancellationToken.ThrowIfCancellationRequested();
        var existing = UnrealClientLauncher.FindInstalledDirectory(preferred);
        var action = existing is null ? "Install" : reinstall ? "Reinstall" : "Update";
        var prompt = $"{action} the Unreal client to version {catalog.Version} ({FormatSize(catalog.PackageSize)} download)?\n\n" +
            "Aetherium Play keeps your account slots and Unreal settings. Close any open Unreal game windows before continuing.";
        var answer = MessageBox.Show(owner, prompt, "Aetherium Play", MessageBoxButtons.YesNo,
            MessageBoxIcon.Information, MessageBoxDefaultButton.Button2);
        if (answer != DialogResult.Yes) return null;

        string? installedDirectory = null;
        using var form = new DownloadProgressForm("Installing the Unreal client", async (progress, token) =>
        {
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token, cancellationToken);
            installedDirectory = await RunInstallAsync(catalog, progress, cancellation.Token, report: report);
        }, describeFailure: _ => null);
        form.ShowDialog(owner);
        cancellationToken.ThrowIfCancellationRequested();
        if (form.ExitCode == 2) return null;
        if (form.ExitCode != 0)
            throw form.Failure ?? new InvalidOperationException("The Unreal client install did not finish.");
        return installedDirectory;
    }

    internal static Task InstallFromSetupAsync(
        UnrealDownloadCatalog catalog, IProgress<double> progress, CancellationToken cancellationToken) =>
        RunInstallAsync(catalog, progress, cancellationToken, skipIfCurrent: true);

    private static Task<string> RunInstallAsync(
        UnrealDownloadCatalog catalog, IProgress<double> progress, CancellationToken cancellationToken,
        bool skipIfCurrent = false, Action<string>? report = null) => Task.Run(async () =>
    {
        if (skipIfCurrent)
        {
            RestoreInterruptedInstall();
            if (FindVerifiedInstall(null, catalog.Version, cancellationToken) is { } current)
            {
                progress.Report(100);
                return current;
            }
        }
        using var http = CreateHttp();
        var installed = await InstallAsync(catalog, DefaultInstallDirectory, http,
            UnrealReleaseVerifier.PublicKeys, progress, cancellationToken, report);
        try { File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "unreal.install.path"), installed); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return installed;
    }, cancellationToken);

    internal static async Task<UnrealDownloadCatalog> FetchCatalogAsync(CancellationToken cancellationToken)
    {
        using var http = CreateHttp();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(http.Timeout);
        try
        {
            using var response = await http.GetAsync(CatalogUrl, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                .ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden)
                throw new UnrealDownloadUnavailableException(response.StatusCode);
            if (!response.IsSuccessStatusCode)
                throw new InvalidDataException($"The Unreal download catalog returned HTTP {(int)response.StatusCode}. Try again later.");

            await using var input = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            var bytes = new byte[UnrealReleaseVerifier.MaximumManifestBytes + 1];
            var count = await input.ReadAtLeastAsync(bytes, bytes.Length, throwOnEndOfStream: false, timeout.Token)
                .ConfigureAwait(false);
            if (count == 0 || count == bytes.Length)
                throw new InvalidDataException("The Unreal download catalog is an invalid size.");
            return VerifyCatalog(bytes[..count]);
        }
        catch (OperationCanceledException error) when (!cancellationToken.IsCancellationRequested)
        {
            throw new IOException("The Unreal download server took too long to respond. Try again.", error);
        }
        catch (HttpRequestException error)
        {
            throw new IOException("Aetherium Play could not reach the Unreal download server. " + error.Message, error);
        }
    }

    private static string? FindVerifiedInstall(string? preferred, string? version, CancellationToken cancellationToken)
    {
        foreach (var directory in UnrealClientLauncher.FindInstalledDirectories(preferred))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var installedVersion = ReadVerifiedVersion(directory, UnrealReleaseVerifier.PublicKeys);
                if (version is null || installedVersion == version) return directory;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or
                InvalidDataException or CryptographicException or JsonException)
            {
                // An incomplete or unsigned folder must not hide a valid install.
            }
        }
        return null;
    }

    internal static async Task<string> InstallAsync(
        UnrealDownloadCatalog catalog, string destination, HttpClient http, IReadOnlyDictionary<string, string> publicKeys,
        IProgress<double> progress, CancellationToken cancellationToken, Action<string>? report = null)
    {
        destination = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
        if (Path.GetPathRoot(destination) == destination)
            throw new ArgumentException("The Unreal install must use a dedicated folder.", nameof(destination));

        using var installLock = OpenInstallLock(destination, forInstall: true);
        var recovery = destination + ".recovery";
        var staging = destination + ".incoming-" + Guid.NewGuid().ToString("N");
        RestoreBackup(destination, report);
        if (Directory.Exists(destination) || Directory.Exists(recovery)) UnrealClientLauncher.RequireClosedForInstall();
        TryDeleteDirectory(destination + ".incoming");

        var downloadDirectory = Path.Combine(Path.GetDirectoryName(destination)!, "Downloads");
        Directory.CreateDirectory(downloadDirectory);
        var packagePath = Path.Combine(downloadDirectory, catalog.PackageSha256.ToUpperInvariant() + ".zip.part");
        foreach (var obsolete in Directory.EnumerateFiles(downloadDirectory, "*.zip.part"))
        {
            if (!obsolete.Equals(packagePath, StringComparison.OrdinalIgnoreCase)) TryDeleteFile(obsolete);
        }
        if (GetDownloadLength(packagePath) > catalog.PackageSize) File.Delete(packagePath);
        CheckFreeSpace(destination, catalog.PackageSize - GetDownloadLength(packagePath));

        try
        {
            report?.Invoke($"Preparing Unreal release {catalog.Version}");
            await DownloadPackageAsync(http, catalog, packagePath, progress, cancellationToken);
            await VerifyAndExtractAsync(catalog, packagePath, staging, progress, cancellationToken);
            if (ReadVerifiedVersion(staging, publicKeys) != catalog.Version)
                throw new InvalidDataException("The downloaded Unreal client version does not match the signed catalog.");

            cancellationToken.ThrowIfCancellationRequested();
            if (Directory.Exists(destination) || Directory.Exists(recovery)) UnrealClientLauncher.RequireClosedForInstall();
            var installed = destination;
            try
            {
                PromoteVerifiedInstall(staging, destination, report);
            }
            catch (Exception error) when (IsInstallPathBlocked(error))
            {
                report?.Invoke($"Windows blocked activation at {destination} (0x{error.HResult:X8}). Trying the recovery folder.");
                installed = recovery;
                try { PromoteVerifiedInstall(staging, recovery, report); }
                catch (Exception recoveryError) when (IsInstallPathBlocked(recoveryError))
                {
                    throw new IOException(
                        "Windows blocked both Unreal install folders. Close Unreal and any File Explorer windows open to " +
                        "the install folders, then try again. Aetherium Play kept the verified download.",
                        recoveryError);
                }
            }
            SaveActiveInstall(destination, installed, report);
            report?.Invoke($"Activated verified Unreal release {catalog.Version} at {installed}");
            TryDeleteFile(packagePath);
            progress.Report(100);
            return installed;
        }
        finally
        {
            TryDeleteDirectory(staging);
        }
    }

    private static void PromoteVerifiedInstall(string staging, string destination, Action<string>? report)
    {
        var backup = destination + ".previous";
        if (Directory.Exists(destination))
        {
            if (Directory.Exists(backup)) Directory.Delete(backup, recursive: true);
            Directory.Move(destination, backup);
        }
        try { Directory.Move(staging, destination); }
        catch
        {
            RestoreBackup(destination, report);
            throw;
        }
        TryDeleteDirectory(backup);
    }

    private static bool IsInstallPathBlocked(Exception error) =>
        error is UnauthorizedAccessException || error is IOException
            && (error.HResult & 0xffff) is 5 or 32 or 33 or 80 or 183;

    private static async Task DownloadPackageAsync(
        HttpClient http, UnrealDownloadCatalog catalog, string packagePath, IProgress<double> progress,
        CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var offset = GetDownloadLength(packagePath);
            if (offset == catalog.PackageSize) return;
            try
            {
                await DownloadAttemptAsync(http, catalog, packagePath, offset, progress, cancellationToken);
                return;
            }
            catch (Exception error) when (!cancellationToken.IsCancellationRequested &&
                (IsRetryableDownloadError(error) || error is OperationCanceledException))
            {
                if (attempt == DownloadAttempts)
                    throw new IOException("The Unreal download was interrupted. Run Repair Unreal again to continue. " +
                        error.Message, error);
                await Task.Delay(TimeSpan.FromSeconds(attempt), cancellationToken);
            }
        }
    }

    private static bool IsRetryableDownloadError(Exception error) =>
        error is TimeoutException or EndOfStreamException or HttpIOException ||
        error is HttpRequestException request &&
        (request.StatusCode is null or HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests ||
         (int?)request.StatusCode >= 500);

    private static long GetDownloadLength(string path)
    {
        var info = new FileInfo(path);
        return info.Exists ? info.Length : 0;
    }

    private static async Task DownloadAttemptAsync(
        HttpClient http, UnrealDownloadCatalog catalog, string packagePath, long offset,
        IProgress<double> progress, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, catalog.PackageUrl);
        if (offset != 0) request.Headers.Range = new RangeHeaderValue(offset, null);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if ((int)response.StatusCode is >= 300 and < 400)
            throw new InvalidDataException("The Unreal client download must not redirect.");
        response.EnsureSuccessStatusCode();
        if (response.StatusCode == HttpStatusCode.OK)
        {
            // A server without range support returns the full package.
            offset = 0;
        }
        else
        {
            var range = response.Content.Headers.ContentRange;
            if (response.StatusCode != HttpStatusCode.PartialContent || range is null ||
                range.Unit != "bytes" || range.From != offset || range.To != catalog.PackageSize - 1 ||
                range.Length != catalog.PackageSize)
                throw new InvalidDataException("The server returned the wrong byte range for the Unreal download.");
        }
        var declared = response.Content.Headers.ContentLength;
        if (declared is not null && declared.Value != catalog.PackageSize - offset)
            throw new InvalidDataException("The Unreal client download size does not match the signed catalog.");

        await using var input = await response.Content.ReadAsStreamAsync(cancellationToken);
        await using var output = new FileStream(packagePath, offset == 0 ? FileMode.Create : FileMode.Append,
            FileAccess.Write, FileShare.None, bufferSize: 81920, useAsync: true);
        var buffer = new byte[1024 * 1024];
        var written = offset;
        progress.Report(written * 80d / catalog.PackageSize);
        using var readTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        while (true)
        {
            int read;
            try
            {
                readTimeout.CancelAfter(DownloadReadTimeout);
                read = await input.ReadAsync(buffer, readTimeout.Token);
                readTimeout.CancelAfter(Timeout.InfiniteTimeSpan);
            }
            catch (OperationCanceledException error) when (!cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException("The download stopped receiving data.", error);
            }
            catch (IOException error)
            {
                throw new HttpRequestException("The connection to the Unreal download server was interrupted.", error);
            }
            if (read == 0) break;
            written += read;
            if (written > catalog.PackageSize)
                throw new InvalidDataException("The Unreal client download is larger than the signed catalog.");
            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            progress.Report(written * 80d / catalog.PackageSize);
        }
        if (written != catalog.PackageSize)
            throw new EndOfStreamException("The server disconnected before the download was complete.");
    }

    private static async Task VerifyAndExtractAsync(
        UnrealDownloadCatalog catalog, string packagePath, string staging, IProgress<double> progress,
        CancellationToken cancellationToken)
    {
        progress.Report(80);
        await using var package = new FileStream(packagePath, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize: 81920, useAsync: true);
        var digest = Convert.ToHexString(await SHA256.HashDataAsync(package, cancellationToken));
        if (!digest.Equals(catalog.PackageSha256, StringComparison.OrdinalIgnoreCase))
        {
            await package.DisposeAsync();
            TryDeleteFile(packagePath);
            throw new InvalidDataException("The Unreal download failed its SHA-256 check. Run Repair Unreal again for a fresh download.");
        }

        package.Position = 0;
        using var archive = new ZipArchive(package, ZipArchiveMode.Read, leaveOpen: true);
        var totalBytes = archive.Entries.Sum(entry => entry.Length);
        CheckFreeSpace(staging, totalBytes);
        Directory.CreateDirectory(staging);
        long extracted = 0;
        progress.Report(84);
        foreach (var entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrEmpty(entry.Name))
                continue;
            var relative = entry.FullName.Replace('\\', '/');
            if (relative.Split('/').Any(part => part.Length == 0 || part.EndsWith('.') || part.EndsWith(' ') ||
                    part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
                throw new InvalidDataException("The Unreal client package contains an unsafe path.");
            var target = Path.GetFullPath(Path.Combine(staging, relative.Replace('/', Path.DirectorySeparatorChar)));
            if (!target.StartsWith(staging + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The Unreal client package escapes its install folder.");
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            await using var input = entry.Open();
            await using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                bufferSize: 81920, useAsync: true);
            await input.CopyToAsync(output, cancellationToken);
            if (output.Length != entry.Length)
                throw new InvalidDataException($"The Unreal package contains an incomplete file ({entry.Name}).");
            extracted += entry.Length;
            if (totalBytes > 0) progress.Report(84 + 14d * extracted / totalBytes);
        }
    }

    private static string ReadVerifiedVersion(string directory, IReadOnlyDictionary<string, string> publicKeys)
    {
        var executable = UnrealClientLauncher.ResolveExecutable(directory);
        var projectDirectory = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(executable)!, "..", ".."));
        using var verified = UnrealReleaseVerifier.OpenVerifiedExecutable(projectDirectory, executable, publicKeys, out var version);
        return version;
    }

    private static void CheckFreeSpace(string path, long requiredBytes)
    {
        var root = Path.GetPathRoot(path)!;
        long available;
        try { available = new DriveInfo(root).AvailableFreeSpace; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { return; }
        if (available < requiredBytes)
            throw new IOException($"The Unreal install needs {FormatSize(requiredBytes)} free on {root} " +
                $"({FormatSize(available)} available). Free up space and run Repair Unreal again.");
    }

    internal static FileStream? LockManagedInstallForLaunch(string executable)
    {
        var path = Path.GetFullPath(executable);
        return GetManagedInstallDirectories(DefaultInstallDirectory).Any(directory =>
            path.StartsWith(directory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            ? OpenInstallLock(DefaultInstallDirectory, forInstall: false) : null;
    }

    internal static string[] GetManagedInstallDirectories(string destination)
    {
        var recovery = destination + ".recovery";
        try
        {
            var marker = Path.Combine(Path.GetDirectoryName(destination)!, ActiveInstallFileName);
            if (File.ReadAllText(marker).Trim().Equals(Path.GetFileName(recovery), StringComparison.OrdinalIgnoreCase))
                return [recovery, destination, recovery + ".previous", destination + ".previous"];
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return [destination, recovery, destination + ".previous", recovery + ".previous"];
    }

    private static void SaveActiveInstall(string destination, string installed, Action<string>? report)
    {
        var marker = Path.Combine(Path.GetDirectoryName(destination)!, ActiveInstallFileName);
        var pending = marker + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(pending, Path.GetFileName(installed));
            File.Move(pending, marker, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            report?.Invoke($"Could not save the active Unreal install location (0x{error.HResult:X8}).");
        }
        finally { TryDeleteFile(pending); }
    }

    private static FileStream OpenInstallLock(string destination, bool forInstall)
    {
        var parent = Path.GetDirectoryName(destination)!;
        Directory.CreateDirectory(parent);
        try
        {
            return new FileStream(Path.Combine(parent, ".install.lock"), FileMode.OpenOrCreate,
                forInstall ? FileAccess.ReadWrite : FileAccess.Read, forInstall ? FileShare.None : FileShare.Read);
        }
        catch (IOException error) when ((error.HResult & 0xffff) is 32 or 33)
        {
            throw new IOException("Another Aetherium Play window is preparing Unreal. Wait for it to finish, then try again.", error);
        }
    }

    private static void RestoreInterruptedInstall()
    {
        var destination = DefaultInstallDirectory;
        var backup = destination + ".previous";
        if (Directory.Exists(destination) || !Directory.Exists(backup)) return;
        using var installLock = OpenInstallLock(destination, forInstall: true);
        RestoreBackup(destination);
    }

    private static void RestoreBackup(string destination, Action<string>? report = null)
    {
        var backup = destination + ".previous";
        if (Directory.Exists(destination) || !Directory.Exists(backup)) return;
        try { Directory.Move(backup, destination); }
        catch (Exception error) when (IsInstallPathBlocked(error))
        {
            report?.Invoke($"The previous Unreal installation is available at {backup}. Windows blocked restoring its folder.");
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private static void TryDeleteFile(string path)
    {
        try { File.Delete(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    internal static UnrealDownloadCatalog VerifyCatalog(byte[] envelopeBytes,
        IReadOnlyDictionary<string, string>? publicKeys = null)
    {
        publicKeys ??= UnrealReleaseVerifier.PublicKeys;
        var envelope = JsonSerializer.Deserialize<UnrealReleaseEnvelope>(envelopeBytes, Json)
            ?? throw new InvalidDataException("The Unreal download catalog is empty.");
        if (envelope.SchemaVersion != 1 || string.IsNullOrWhiteSpace(envelope.KeyId) ||
            string.IsNullOrWhiteSpace(envelope.PayloadBase64) || string.IsNullOrWhiteSpace(envelope.SignatureBase64) ||
            !publicKeys.TryGetValue(envelope.KeyId, out var publicKey))
            throw new InvalidDataException("The Unreal download catalog is not signed by a trusted key.");
        byte[] payloadBytes;
        byte[] signature;
        try
        {
            payloadBytes = Convert.FromBase64String(envelope.PayloadBase64);
            signature = Convert.FromBase64String(envelope.SignatureBase64);
        }
        catch (FormatException ex)
        {
            throw new InvalidDataException("The Unreal download catalog signature is malformed.", ex);
        }
        using var key = RSA.Create();
        key.FromXmlString(publicKey);
        if (key.KeySize < 2048 || payloadBytes.Length == 0 || !key.VerifyData(
                payloadBytes, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
            throw new InvalidDataException("The Unreal download catalog signature did not verify.");
        var payload = JsonSerializer.Deserialize<UnrealDownloadPayload>(payloadBytes, Json)
            ?? throw new InvalidDataException("The signed Unreal download catalog is empty.");
        if (payload.SchemaVersion != 1 || payload.Product != Product ||
            string.IsNullOrWhiteSpace(payload.Version) || payload.Version.Length > 64 ||
            payload.PackageSize is <= 0 or > MaximumPackageBytes ||
            payload.PackageSha256 is not { Length: 64 } || !payload.PackageSha256.All(Uri.IsHexDigit))
            throw new InvalidDataException("The signed Unreal download catalog is not valid.");
        ValidateHttpsHost(payload.PackageUrl);
        return new UnrealDownloadCatalog(payload.Version, payload.PackageUrl, payload.PackageSize, payload.PackageSha256);
    }

    private static void ValidateHttpsHost(string text)
    {
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(uri.UserInfo) ||
            !string.IsNullOrEmpty(uri.Fragment) || !uri.IsDefaultPort || uri.IsLoopback ||
            !DownloadHosts.Contains(uri.IdnHost) || IPAddress.TryParse(uri.IdnHost, out _))
            throw new InvalidDataException("The Unreal client download address is not an approved HTTPS endpoint.");
    }

    private static HttpClient CreateHttp()
    {
        var handler = new HttpClientHandler { AllowAutoRedirect = false };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("AetheriumPlay-UnrealDownload/1");
        return client;
    }

    private static string FormatSize(long bytes)
    {
        if (bytes >= 1024L * 1024 * 1024)
            return $"{bytes / (1024d * 1024 * 1024):0.0} GB";
        return $"{bytes / (1024d * 1024):0} MB";
    }
}

internal sealed record UnrealDownloadCatalog(string Version, string PackageUrl, long PackageSize, string PackageSha256);

internal sealed class UnrealDownloadUnavailableException : Exception
{
    internal UnrealDownloadUnavailableException(HttpStatusCode statusCode)
        : base($"The Unreal download catalog is unavailable (HTTP {(int)statusCode}). Try again later.") { }
}

internal sealed class UnrealDownloadPayload
{
    [JsonPropertyName("schemaVersion")]
    public int SchemaVersion { get; set; }
    [JsonPropertyName("product")]
    public string Product { get; set; } = "";
    [JsonPropertyName("version")]
    public string Version { get; set; } = "";
    [JsonPropertyName("publishedUtc")]
    public string PublishedUtc { get; set; } = "";
    [JsonPropertyName("packageUrl")]
    public string PackageUrl { get; set; } = "";
    [JsonPropertyName("packageSize")]
    public long PackageSize { get; set; }
    [JsonPropertyName("packageSha256")]
    public string PackageSha256 { get; set; } = "";
}
