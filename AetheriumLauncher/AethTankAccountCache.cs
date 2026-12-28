using System.Runtime.CompilerServices;
using System.Security.Cryptography;

namespace AcLegacyLauncher;

internal sealed record AethTankAccountSelection(string Version, string Sha256);

internal sealed partial class AethTankAddonManager
{
    // One replaceable cache, separate from the public version and rollback list.
    // Only the exact object issued for this Play attempt is accepted, once.
    // Cancelled launches can be collected without retaining account information.
    private readonly ConditionalWeakTable<AethTankAccountSelection, object> accountSelections = new();
    private string AccountDirectory => Path.Combine(options.RootDirectory, "account");

    private static bool IsRetired(string? version) => version is "0.1.74" or "0.1.75";

    private static string? PublicVersion(AethTankAddonState state) =>
        !IsRetired(state.CurrentVersion) ? state.CurrentVersion :
        IsRetired(state.PreviousVersion) ? null : state.PreviousVersion;

    private static void CheckReleaseScope(AethTankRelease release, bool account)
    {
        if (IsRetired(release.Version))
            throw new InvalidDataException("This Aeth-Tank release has been retired.");
        if ((release.Payload.PackageUrl == AethTankReleasePolicy.AccountUrl) != account)
            throw new InvalidDataException("The signed Aeth-Tank release is for a different update source.");
    }

    internal string CachedAccountPackageSha256()
    {
        try
        {
            EnsureSafeRoot(create: false);
            if (!Directory.Exists(AccountDirectory)) return "";
            using var lease = OpenLease(shared: true);
            if (!ReadState().Enabled) return "";
            return VerifyDirectory(AccountDirectory, version: null, account: true).Payload.PackageSha256;
        }
        catch (Exception ex) when (IsExpectedFailure(ex))
        {
            // A damaged cache must not prevent a full, authenticated download.
            return "";
        }
    }

    // The caller has just authenticated this launch. Reverify the signed envelope
    // here so a modified parsed payload cannot change the accepted version or digest.
    internal AethTankAccountSelection PrepareAccountRelease(
        AethTankRelease release, byte[] package, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(release);
        ArgumentNullException.ThrowIfNull(package);
        cancellationToken.ThrowIfCancellationRequested();
        release = AethTankManifest.Verify(release.Envelope, options);
        CheckReleaseScope(release, account: true);
        var selection = new AethTankAccountSelection(release.Version, release.Payload.PackageSha256);

        using var lease = package.Length == 0 ? OpenLease(shared: true) : AcquireMutation();
        using var stateLock = AcquireStateLock();
        if (!ReadState().Enabled)
            throw new InvalidOperationException("Enable Aeth-Tank before preparing an account release.");
        if (package.Length == 0)
            VerifyAccountCache(selection);
        else
            ReplaceAccountCache(release, package, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        accountSelections.Add(selection, new object());
        return selection;
    }

    private AethTankRelease VerifyAccountCache(AethTankAccountSelection selection)
    {
        var release = VerifyDirectory(AccountDirectory, selection.Version, account: true);
        if (!selection.Sha256.Equals(release.Payload.PackageSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The cached Aeth-Tank package does not match this launch.");
        return release;
    }

    private void ReplaceAccountCache(AethTankRelease release, byte[] package, CancellationToken cancellationToken)
    {
        if (package.LongLength != release.Payload.PackageSize ||
            !Convert.ToHexString(SHA256.HashData(package)).Equals(
                release.Payload.PackageSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The Aeth-Tank package does not match its signed release.");

        var staging = Path.Combine(options.RootDirectory, "staging", Guid.NewGuid().ToString("N"));
        var payload = Path.Combine(staging, "payload");
        var previous = Path.Combine(staging, "previous");
        CreateSafeDirectory(payload);
        try
        {
            using (var archive = new MemoryStream(package, writable: false))
                ExtractVerifiedPackage(archive, payload, release.Payload, cancellationToken);
            using (var output = new FileStream(Path.Combine(payload, EnvelopeFileName),
                       FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                output.Write(release.Envelope);
                output.Flush(flushToDisk: true);
            }
            VerifyDirectory(payload, release.Version, account: true);
            EnsureNoReparseComponents(AccountDirectory);
            var replace = Directory.Exists(AccountDirectory);
            if (replace) EnsureSafeTree(AccountDirectory);
            cancellationToken.ThrowIfCancellationRequested();
            if (gameRunning())
                throw new InvalidOperationException("Close all game clients before updating Aeth-Tank.");

            // Under the exclusive launch lease, publish a complete verified tree.
            // A failed move must not leave a half-installed DLL in the active path.
            if (replace) Directory.Move(AccountDirectory, previous);
            try { Directory.Move(payload, AccountDirectory); }
            catch
            {
                if (replace) Directory.Move(previous, AccountDirectory);
                throw;
            }
        }
        finally
        {
            TryDeleteSafeTree(staging);
        }
    }
}
