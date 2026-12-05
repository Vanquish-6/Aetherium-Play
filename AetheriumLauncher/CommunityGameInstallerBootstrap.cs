using System.Security.Cryptography;
using System.Diagnostics;
using CG.Web.MegaApiClient;
using SharpCompress.Archives;
using SharpCompress.Archives.SevenZip;
using SharpCompress.Common;

namespace AcLegacyLauncher;

internal static class CommunityGameInstallerBootstrap
{
    public const string SourceUrl =
        "https://mega.nz/folder/L1MniCKJ#1dQCCFPc2ddcFILa_JGeZw/folder/mlk0DQqR";

    private const string ApiRootUrl =
        "https://mega.nz/folder/L1MniCKJ#1dQCCFPc2ddcFILa_JGeZw";

    private const string SelectedFolderId = "mlk0DQqR";

    public const string ArchiveFileName = "2004-09-01 (278717kb).7z";
    private const string InstallerFileName = "ac1install.exe";
    public const long ExpectedArchiveSize = 242_270_845;
    public const string ExpectedArchiveSha256 =
        "50A6B74A706989B1E8B06936419BB87D05A1E4D9D1D6417C10CA1FA0F60E89EF";

    public const long ExpectedInstallerSize = 285_405_384;
    public const string ExpectedInstallerSha256 =
        "046EA8FFFA7CFD5828355F72FEBADDB52B536510202DD73D79A19BFA340B92BC";

    public static async Task<string> ProbeSourceAsync(
        CancellationToken cancellationToken = default)
    {
        var mega = new MegaApiClient();
        try
        {
            await mega.LoginAnonymousAsync();
            var node = await FindSourceNodeAsync(mega, allowInstaller: true, cancellationToken);
            return $"{node.Name} ({node.Size:N0} bytes, node {node.Id})";
        }
        finally
        {
            await TryLogoutAsync(mega);
        }
    }

    public static async Task DownloadArchiveAsync(
        string destinationPath,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        await DownloadSourceAsync(destinationPath, null, progress, cancellationToken);
    }

    private static async Task<bool> DownloadSourceAsync(string archivePath, string? installerPath,
        IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var fullArchivePath = Path.GetFullPath(archivePath);
        if (installerPath is not null && File.Exists(installerPath))
        {
            try
            {
                await VerifyInstallerAsync(installerPath, cancellationToken);
                progress?.Report(100);
                return false;
            }
            catch (Exception error) when (error is IOException or InvalidDataException) { }
        }
        if (File.Exists(fullArchivePath))
        {
            try
            {
                await VerifyArchiveAsync(fullArchivePath, cancellationToken);
                progress?.Report(100);
                return true;
            }
            catch (Exception error) when (error is IOException or InvalidDataException) { }
        }

        var mega = new MegaApiClient();
        try
        {
            await mega.LoginAnonymousAsync();
            var node = await FindSourceNodeAsync(mega, installerPath is not null, cancellationToken);
            var isArchive = node.Size == ExpectedArchiveSize;
            var destination = isArchive ? fullArchivePath : installerPath!;
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            var pending = destination + $".{Guid.NewGuid():N}.download";
            try
            {
                await mega.DownloadFileAsync(node, pending, progress!, cancellationToken);
                if (isArchive) await VerifyArchiveAsync(pending, cancellationToken);
                else await VerifyInstallerAsync(pending, cancellationToken);
                File.Move(pending, destination, overwrite: true);
                progress?.Report(100);
                return isArchive;
            }
            finally { TryDelete(pending); }
        }
        finally
        {
            await TryLogoutAsync(mega);
        }
    }

    public static async Task PrepareInstallerAsync(
        string workDirectory,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(workDirectory))
        {
            throw new ArgumentException("A bootstrap work directory is required.");
        }

        var root = Path.GetFullPath(workDirectory);
        var archivePath = Path.Combine(root, "dm-source.7z");
        var sourceDirectory = Path.Combine(root, "source");
        var installerPath = Path.Combine(sourceDirectory, InstallerFileName);
        var legacyDirectory = Path.Combine(root, "legacy");

        Directory.CreateDirectory(root);
        if (await DownloadSourceAsync(archivePath, installerPath, progress, cancellationToken))
            await ExtractAndVerifyArchiveAsync(archivePath, sourceDirectory, cancellationToken);
        await ExtractAndVerifyLegacyPayloadAsync(
            installerPath,
            legacyDirectory,
            cancellationToken);
        progress?.Report(100);
    }

    public static Task VerifyArchiveAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        return VerifyFileAsync(
            path,
            "Dark Majesty community archive",
            ExpectedArchiveSize,
            ExpectedArchiveSha256,
            cancellationToken);
    }

    internal static async Task ExtractUnrealBaseDataAsync(string workDirectory, string destination,
        IProgress<double>? progress, CancellationToken cancellationToken)
    {
        await PrepareInstallerAsync(workDirectory, progress, cancellationToken);
        var disk = Path.Combine(workDirectory, "legacy", "Disk1");
        var extractor = Path.Combine(AppContext.BaseDirectory, "Unshield", "unshield.exe");
        if (!File.Exists(extractor))
            throw new FileNotFoundException("Aetherium Play is missing its Unreal data extractor.", extractor);
        var list = new ProcessStartInfo(extractor) { WorkingDirectory = disk };
        list.ArgumentList.Add("l");
        list.ArgumentList.Add("data1.cab");
        var listed = await RunProcessAsync(list, cancellationToken);
        if (listed.ExitCode != 0)
            throw new InvalidDataException($"Unreal game-data listing failed (code {listed.ExitCode}). {listed.Error}");

        // Unshield matches archive filenames case-sensitively and keeps file groups.
        var filenames = listed.Output.Split('\n')
            .Select(line => Path.GetFileName(line.Trim()))
            .Where(name => GameInstallLayout.RequiredDataFiles.Contains(name, StringComparer.OrdinalIgnoreCase))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (!GameInstallLayout.RequiredDataFiles.All(name => filenames.Contains(name, StringComparer.OrdinalIgnoreCase)))
            throw new InvalidDataException("The verified installer cabinet is missing the Unreal base DAT filenames.");

        var cabinetData = Path.Combine(workDirectory, "CabinetData");
        Directory.CreateDirectory(cabinetData);
        var extract = new ProcessStartInfo(extractor) { WorkingDirectory = disk };
        string[] arguments = ["-j", "-L", "-d", cabinetData, "x", "data1.cab", .. filenames];
        foreach (var argument in arguments) extract.ArgumentList.Add(argument);
        var result = await RunProcessAsync(extract, cancellationToken);
        if (result.ExitCode != 0)
            throw new InvalidDataException($"Unreal game-data extraction failed (code {result.ExitCode}). {result.Error}");

        Directory.CreateDirectory(destination);
        foreach (var name in GameInstallLayout.RequiredDataFiles)
        {
            var files = Directory.GetFiles(cabinetData, name, SearchOption.AllDirectories);
            if (files.Length != 1)
                throw new InvalidDataException($"The verified installer extracted {files.Length} copies of {name}.");
            var data = UnrealDatProbe.Inspect(files[0]);
            if (!data.IsReadable)
                throw new InvalidDataException($"The verified installer did not yield readable {name}. {data.Describe()}");
            File.Move(files[0], Path.Combine(destination, name), overwrite: true);
        }
    }

    public static Task VerifyInstallerAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        return VerifyFileAsync(
            path,
            "ac1install.exe",
            ExpectedInstallerSize,
            ExpectedInstallerSha256,
            cancellationToken);
    }

    private static async Task<INode> FindSourceNodeAsync(
        MegaApiClient mega,
        bool allowInstaller,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var nodes = (await mega.GetNodesFromLinkAsync(new Uri(ApiRootUrl))).ToArray();
        var scopeIds = GetSelectedScopeIds(nodes);
        var allFiles = nodes.Where(node => node.Type == NodeType.File).ToArray();
        var selectedFiles = allFiles
            .Where(node => node.ParentId is not null && scopeIds.Contains(node.ParentId))
            .ToArray();
        var files = selectedFiles.Length == 0 ? allFiles : selectedFiles;

        var candidate = files
            .Where(node => node.Size == ExpectedArchiveSize || (allowInstaller && node.Size == ExpectedInstallerSize))
            .OrderByDescending(node => node.Size == ExpectedArchiveSize)
            .ThenByDescending(node => string.Equals(node.Name,
                node.Size == ExpectedArchiveSize ? ArchiveFileName : InstallerFileName, StringComparison.OrdinalIgnoreCase))
            .ThenBy(node => node.Name, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
        if (candidate is not null)
        {
            return candidate;
        }

        var exposed = files.Length == 0
            ? "(no files returned)"
            : string.Join(
                "; ",
                files.Take(50).Select(node => $"\"{Sanitize(node.Name)}\" ({node.Size:N0} bytes)"));
        var expected = allowInstaller ? "the verified archive or original installer" : "the verified archive";
        throw new InvalidDataException(
            $"The selected community folder did not expose {expected}. " +
            $"Folder ID: {SelectedFolderId}. Files exposed: {exposed}");
    }

    private static HashSet<string> GetSelectedScopeIds(IEnumerable<INode> nodes)
    {
        var scopeIds = new HashSet<string>(StringComparer.Ordinal)
        {
            SelectedFolderId,
        };
        var directories = nodes.Where(node => node.Type == NodeType.Directory).ToArray();

        bool added;
        do
        {
            added = false;
            foreach (var directory in directories)
            {
                if (directory.ParentId is not null &&
                    scopeIds.Contains(directory.ParentId) &&
                    scopeIds.Add(directory.Id))
                {
                    added = true;
                }
            }
        }
        while (added);

        return scopeIds;
    }

    private static async Task VerifyFileAsync(
        string path,
        string description,
        long expectedSize,
        string expectedSha256,
        CancellationToken cancellationToken)
    {
        var fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException($"Missing {description}.", fullPath);
        }

        var actualSize = new FileInfo(fullPath).Length;
        if (actualSize != expectedSize)
        {
            throw new InvalidDataException(
                $"{description} is {actualSize:N0} bytes; expected {expectedSize:N0} bytes.");
        }

        await using var stream = new FileStream(
            fullPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 1024 * 128,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        var actualHash = Convert.ToHexString(
            await SHA256.HashDataAsync(stream, cancellationToken));
        if (!string.Equals(actualHash, expectedSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                $"{description} SHA-256 is {actualHash}; expected {expectedSha256}.");
        }
    }

    private static async Task ExtractAndVerifyArchiveAsync(
        string archivePath,
        string sourceDirectory,
        CancellationToken cancellationToken)
    {
        Exception? lastFailure = null;
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ResetDirectory(sourceDirectory);

            try
            {
                // Windows tar.exe cannot decode LZMA inside this ACCPP .7z
                // ("LZMA codec is unsupported"). SharpCompress handles it.
                await Task.Run(
                    () => ExtractSevenZipArchive(archivePath, sourceDirectory),
                    cancellationToken);

                await VerifyInstallerAsync(
                    Path.Combine(sourceDirectory, "ac1install.exe"),
                    cancellationToken);
                return;
            }
            catch (Exception ex) when (
                ex is IOException or InvalidDataException or InvalidOperationException)
            {
                lastFailure = ex;
            }
        }

        throw new InvalidDataException(
            "The verified ACCPP archive could not be extracted intact after two attempts.",
            lastFailure);
    }

    private static void ExtractSevenZipArchive(string archivePath, string sourceDirectory)
    {
        var destinationRoot = Path.GetFullPath(sourceDirectory);
        Directory.CreateDirectory(destinationRoot);

        // WriteToDirectory extracts sequentially — required for solid LZMA .7z archives.
        using var archive = SevenZipArchive.OpenArchive(archivePath);
        archive.WriteToDirectory(
            destinationRoot,
            new ExtractionOptions
            {
                ExtractFullPath = true,
                Overwrite = true,
            });
    }

    private static async Task ExtractAndVerifyLegacyPayloadAsync(
        string installerPath,
        string legacyDirectory,
        CancellationToken cancellationToken)
    {
        await VerifyInstallerAsync(installerPath, cancellationToken);

        Exception? lastFailure = null;
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ResetDirectory(legacyDirectory);

            try
            {
                // InstallShield parses this switch from the raw command line.
                // It expects the destination quoted after the colon.
                var extract = new ProcessStartInfo(installerPath, $"/extract_all:\"{legacyDirectory}\"")
                {
                    WorkingDirectory = Path.GetDirectoryName(installerPath)!,
                };
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromMinutes(2));
                ProcessResult result;
                try { result = await RunProcessAsync(extract, timeout.Token); }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    throw new IOException("The original installer did not finish extracting within two minutes.");
                }
                if (result.ExitCode != 0)
                {
                    throw new InvalidDataException(
                        $"The original installer extractor returned exit code " +
                        $"{result.ExitCode}: {result.Error}");
                }

                ValidateLegacyPayload(legacyDirectory);
                return;
            }
            catch (Exception ex) when (
                ex is IOException or InvalidDataException or System.ComponentModel.Win32Exception)
            {
                lastFailure = ex;
            }
        }

        throw new InvalidDataException(
            "The original installer could not produce an intact Disk1 payload after two attempts.",
            lastFailure);
    }

    private static void ValidateLegacyPayload(string legacyDirectory)
    {
        var disk1 = Path.Combine(legacyDirectory, "Disk1");
        var requiredFiles = new[]
        {
            "setup.exe",
            "setup.ini",
            "setup.inx",
            "data1.cab",
            "data1.hdr",
            "data2.cab",
        };
        var missing = requiredFiles
            .Where(name => !File.Exists(Path.Combine(disk1, name)))
            .ToArray();
        if (missing.Length > 0)
        {
            throw new InvalidDataException(
                $"The original installer Disk1 payload is incomplete. Missing: " +
                string.Join(", ", missing));
        }
    }

    private static async Task<ProcessResult> RunProcessAsync(
        ProcessStartInfo startInfo,
        CancellationToken cancellationToken)
    {
        startInfo.UseShellExecute = false;
        startInfo.CreateNoWindow = true;
        startInfo.RedirectStandardOutput = true;
        startInfo.RedirectStandardError = true;

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException($"Could not start {startInfo.FileName}.");
        var outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
        try { await process.WaitForExitAsync(cancellationToken); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            await process.WaitForExitAsync();
            throw;
        }
        return new ProcessResult(
            process.ExitCode,
            await outputTask,
            await errorTask);
    }

    private static void ResetDirectory(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }

        Directory.CreateDirectory(path);
    }

    private static async Task TryLogoutAsync(MegaApiClient mega)
    {
        if (!mega.IsLoggedIn)
        {
            return;
        }

        try
        {
            await mega.LogoutAsync();
        }
        catch
        {
            // Download and hash results remain authoritative if logout fails.
        }
    }

    private static string Sanitize(string? value)
    {
        return (value ?? "(unnamed)").Replace('\r', ' ').Replace('\n', ' ');
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Best-effort cleanup must not hide the real download error.
        }
    }

    private sealed record ProcessResult(int ExitCode, string Output, string Error);
}
