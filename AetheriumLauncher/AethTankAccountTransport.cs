using System.Buffers.Binary;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace AcLegacyLauncher;

internal sealed partial class AethTankAddonManager
{
    internal static bool CanCheckAccount(LaunchConfig config) =>
        !config.UseUnrealClient &&
        string.Equals(config.Host, AetheriumInstallationConfiguration.DefaultHost,
            StringComparison.OrdinalIgnoreCase) &&
        config.SelectedSlot.Port is AetheriumInstallationConfiguration.WhiteServerPort
            or AetheriumInstallationConfiguration.RedServerPort &&
        !string.IsNullOrWhiteSpace(config.SelectedSlot.Account) &&
        !string.IsNullOrEmpty(config.SelectedSlot.Password);

    // An explicit decision for this account is required before any request.
    // The game host, feed, and downloaded metadata never control the destination.
    internal async Task<AethTankAccountSelection?> CheckAccountAsync(
        LaunchConfig config, Func<string, bool> confirmInstall, CancellationToken cancellationToken)
    {
        if (!CanCheckAccount(config) || config.SelectedSlot.AccountUpdates != true ||
            !GetStatus().Enabled || !ReleaseConfigured) return null;
        config.SyncSelectedSlotToLaunchFields();
        var name = config.TicketKey;
        var password = config.VArg;
        var slotId = config.SelectedSlotId;
        bool StillSelected() =>
            config.SelectedSlotId == slotId && config.SelectedSlot.AccountUpdates == true &&
            config.SelectedSlot.Account.Trim() == name && config.SelectedSlot.Password == password &&
            CanCheckAccount(config);

        var cached = await Task.Run(CachedAccountPackageSha256, cancellationToken);
        if (!StillSelected()) return null;
        var body = JsonSerializer.SerializeToUtf8Bytes(new
        {
            accountName = name, password, packageSha256 = cached,
        });
        byte[] responseBytes;
        try
        {
            if (body.Length > 4096) return null;
            using var request = new HttpRequestMessage(HttpMethod.Post, AethTankReleasePolicy.AccountUrl);
            request.Content = new ByteArrayContent(body);
            request.Content.Headers.ContentType = new("application/json");
            request.Headers.CacheControl = new() { NoStore = true };
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(12));
            using var response = await http.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (response.StatusCode == HttpStatusCode.NoContent) return null;
            if (response.StatusCode != HttpStatusCode.OK ||
                response.RequestMessage?.RequestUri?.AbsoluteUri != AethTankReleasePolicy.AccountUrl ||
                response.Content.Headers.ContentType?.MediaType != "application/octet-stream")
                throw new InvalidDataException("Unexpected account update response.");
            timeout.CancelAfter(TimeSpan.FromSeconds(45));
            responseBytes = await ReadBoundedAsync(response,
                checked(4 + AethTankManifest.MaximumEnvelopeBytes + (int)AethTankManifest.MaximumPackageBytes),
                timeout.Token);
        }
        finally { CryptographicOperations.ZeroMemory(body); }

        if (responseBytes.Length < 4) throw new InvalidDataException("Missing release envelope.");
        var size = BinaryPrimitives.ReadInt32LittleEndian(responseBytes);
        if (size <= 0 || size > AethTankManifest.MaximumEnvelopeBytes || size > responseBytes.Length - 4)
            throw new InvalidDataException("Invalid release envelope length.");
        var release = AethTankManifest.Verify(responseBytes[4..(4 + size)], options);
        CheckReleaseScope(release, account: true);
        var payloadLength = responseBytes.Length - 4 - size;
        var cacheHit = cached.Equals(release.Payload.PackageSha256, StringComparison.OrdinalIgnoreCase);
        if (cacheHit ? payloadLength != 0 : payloadLength != release.PackageSize)
            throw new InvalidDataException("Account package length does not match the signed release.");

        cancellationToken.ThrowIfCancellationRequested();
        if (!StillSelected() || !GetStatus().Enabled) return null;
        if (!cacheHit && !confirmInstall(release.Version)) return null;
        if (!StillSelected()) return null;
        return await Task.Run(() => PrepareAccountRelease(release, responseBytes[(4 + size)..],
            cancellationToken), cancellationToken);
    }
}
