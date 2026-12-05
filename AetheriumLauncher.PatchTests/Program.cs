using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Win32;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using AcLegacyLauncher;

if (args.Length == 2 && args[0] == "--verify-addon-ui")
    return AddonUiChecks.Run(args[1]);

if (args is ["--prove-unreal-source-download"])
{
    var work = Path.Combine(Path.GetTempPath(), "aetherium-unreal-source-" + Guid.NewGuid().ToString("N"));
    var extracted = Path.Combine(work, "Data");
    try
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(6));
        CommunityGameInstallerBootstrap.ExtractUnrealBaseDataAsync(work, extracted, null, timeout.Token)
            .GetAwaiter().GetResult();
        True(UnrealBaseDataInstaller.HasData(extracted), "the verified community archive yields both Unreal base DATs");
        Console.WriteLine("Unreal-only source download: PASS (verified archive and DAT extraction)");
        return 0;
    }
    finally
    {
        if (Directory.Exists(work)) Directory.Delete(work, recursive: true);
    }
}

if (args.Length == 2 && args[0] == "--render-launcher-layout")
{
    Directory.CreateDirectory(args[1]);
    foreach (var unreal in new[] { false,true })
    {
        var config=new LaunchConfig { UseUnrealClient=unreal,Host="play.aetherium.ac" };
        config.EnsureSlots(); config.Slots[0].Account="Preview";
        using var form=new Form1(null,config);
        form.RenderLayoutPreview(Path.Combine(args[1],unreal?"Launcher-Unreal.png":"Launcher-Classic.png"));
    }
    Console.WriteLine("Launcher layout: PASS (Classic and Unreal, no clipped tool buttons; synthetic preview only)");
    return 0;
}

var proveUnrealLaunch = args is ["--prove-unreal-launch"];
if (args.Length == 0 || proveUnrealLaunch)
{
    var proofRoot = Path.Combine(Path.GetTempPath(), "aetherium-unreal-proof-" + Guid.NewGuid().ToString("N"));
    var binaryRoot = Path.Combine(proofRoot, "ACDM", "Binaries", "Win64");
    Directory.CreateDirectory(binaryRoot);
    try
    {
        var executable = Path.Combine(binaryRoot, "ACDM.exe");
        File.WriteAllBytes(executable, [0]); // Synthetic path fixture.
        Equal(proofRoot, UnrealClientLauncher.FindInstalledDirectory(proofRoot) ?? "", "saved valid Unreal location wins discovery");
        var config = new LaunchConfig { UnrealInstallPath = proofRoot, UseUnrealClient = true };
        config.EnsureSlots();
        config.SelectedSlotId = "2";
        config.Slots[1].Account = "fixture-account";
        config.Slots[1].Password = "synthetic-password";
        config.Slots[1].Port = 9100;
        var inheritedPassword = Environment.GetEnvironmentVariable("ACDM_PASSWORD");
        var userDirectory = Path.Combine(proofRoot, "Windows Profile With Spaces", "Slot2");
        var redData = Path.Combine(userDirectory, "Red", "Data");
        var whiteData = Path.Combine(userDirectory, "White", "Data");
        var start = UnrealClientLauncher.BuildStartInfo(config, "127.0.0.1", userDirectory);
        Equal(executable, start.FileName, "Unreal uses its inner executable");
        True(start.Arguments.StartsWith("-ACDMOnline -ACDMServer=127.0.0.1 -ACDMPort=9100 ", StringComparison.Ordinal),
            "Red reaches the expected online endpoint");
        True(start.Arguments.Contains($"-UserDir=\"{userDirectory}\"", StringComparison.Ordinal), "Unreal receives the full slot path");
        True(start.Arguments.Contains($"-ACDMPortalDat=\"{Path.Combine(redData, "portal.dat")}\"", StringComparison.Ordinal) &&
             start.Arguments.Contains($"-ACDMCellDat=\"{Path.Combine(redData, "cell.dat")}\"", StringComparison.Ordinal),
            "Unreal receives both full DAT paths with quotes placed after each equals sign");
        True(start.Arguments.Contains($"-ABSLOG=\"{UnrealDiagnostics.GetClientLogPath(userDirectory, 9100)}\"", StringComparison.Ordinal),
            "Unreal's runtime log uses the selected slot and realm");
        True(!start.Arguments.Contains("synthetic-password", StringComparison.Ordinal), "password is absent from command-line logs");
        Equal("fixture-account", start.Environment["ACDM_ACCOUNT"] ?? "", "selected account reaches only the child");
        Equal("synthetic-password", start.Environment["ACDM_PASSWORD"] ?? "", "selected password reaches only the child");
        Equal(inheritedPassword ?? "", Environment.GetEnvironmentVariable("ACDM_PASSWORD") ?? "", "parent environment is unchanged");
        config.Slots[1].Port = 9000;
        var whiteStart = UnrealClientLauncher.BuildStartInfo(config, "127.0.0.1", userDirectory);
        True(whiteStart.Arguments.Contains("-ACDMPort=9000", StringComparison.Ordinal) &&
             whiteStart.Arguments.Contains($"-ACDMCellDat=\"{Path.Combine(whiteData, "cell.dat")}\"", StringComparison.Ordinal),
            "White uses its own data folder");
        config.Slots[1].Port = 1234;
        var refused = false;
        try { UnrealClientLauncher.BuildStartInfo(config, "127.0.0.1", userDirectory); }
        catch (InvalidOperationException) { refused = true; }
        True(refused, "unsupported realm is rejected before process creation");

        var classicParent = Path.Combine(proofRoot, "Classic Install");
        var classic = Path.Combine(classicParent, "Dark Majesty");
        var packaged = Path.Combine(proofRoot, "ACDM", "Data");
        Directory.CreateDirectory(classic);
        Directory.CreateDirectory(packaged);
        var classicDat = CreateFixtureDat(7);
        foreach (var name in GameInstallLayout.RequiredDataFiles)
        {
            File.WriteAllBytes(Path.Combine(classic, name), classicDat);
            File.WriteAllBytes(Path.Combine(packaged, name), CreateFixtureDat(9));
        }
        foreach (var name in GameInstallLayout.RequiredClientLibraries.Append(GameInstallLayout.ClientFileName))
            File.WriteAllBytes(Path.Combine(classic, name), [0]);
        var classicSources = UnrealGameData.FindClassicDirectories(classicParent).Take(2).ToArray();
        True(classicSources.Contains(classic), "Unreal discovers the Classic install under its selected parent folder");

        Directory.CreateDirectory(redData);
        var portal = Path.Combine(redData, "portal.dat");
        var cell = Path.Combine(redData, "cell.dat");
        var oldPatch = Path.Combine(redData, "cell.clidat");
        File.WriteAllBytes(portal, []);
        File.WriteAllBytes(cell, classicDat[..1025]);
        File.WriteAllText(oldPatch, "stale patch fixture");
        UnrealGameData.EnsureReady(redData, classicSources, packaged, CancellationToken.None);
        True(File.ReadAllBytes(portal).SequenceEqual(classicDat) && File.ReadAllBytes(cell).SequenceEqual(classicDat),
            "empty and truncated DAT copies are rebuilt from the Classic installation");
        True(!File.Exists(oldPatch) && Directory.EnumerateFiles(redData, "cell.clidat.backup-*").Count() == 1,
            "the invalidated patch cache is archived for recovery");

        var healthyPatch = Path.Combine(redData, "portal.clidat");
        File.WriteAllBytes(portal, CreateFixtureDat(11));
        File.WriteAllText(healthyPatch, "valid slot patch fixture");
        File.Delete(cell);
        UnrealGameData.EnsureReady(redData, classicSources, packaged, CancellationToken.None);
        True(File.ReadAllBytes(portal).SequenceEqual(CreateFixtureDat(11)) && File.Exists(healthyPatch) && File.Exists(cell),
            "repairing one file preserves the other usable file and its patch cache");
        UnrealGameData.EnsureReady(whiteData, [Path.Combine(proofRoot, "Missing Classic")], packaged, CancellationToken.None);
        True(File.ReadAllBytes(Path.Combine(whiteData, "cell.dat")).SequenceEqual(CreateFixtureDat(9)),
            "Unreal uses packaged game data when the Classic install is unavailable");

        var downloaded = Path.Combine(proofRoot, "Downloaded Unreal Base");
        var fresh = Path.Combine(proofRoot, "Unreal Only", "Red", "Data");
        Directory.CreateDirectory(downloaded);
        foreach (var name in GameInstallLayout.RequiredDataFiles)
            File.WriteAllBytes(Path.Combine(downloaded, name), CreateFixtureDat(12, introArt: false));
        True(UnrealBaseDataInstaller.HasData(downloaded), "the Unreal-only seed contains a readable DAT pair");
        UnrealGameData.EnsureReady(fresh, [], Path.Combine(proofRoot, "Missing Packaged Data"),
            CancellationToken.None, downloadedDirectory: downloaded);
        True(UnrealBaseDataInstaller.HasData(fresh) &&
             !File.Exists(Path.Combine(fresh, GameInstallLayout.ClientFileName)),
            "a fresh Unreal-only slot uses its downloaded base DATs and can patch without a Classic client");
        var freshPatch = Path.Combine(fresh, "cell.clidat");
        File.WriteAllBytes(freshPatch, [1]);
        UnrealGameData.ArchivePatchCaches(fresh, CancellationToken.None);
        True(UnrealBaseDataInstaller.HasData(fresh) && !File.Exists(freshPatch) &&
             Directory.EnumerateFiles(fresh, "cell.clidat.backup-*").Count() == 1,
            "refreshing Unreal data archives the selected patch with the base DAT pair intact");

        var old = Path.Combine(proofRoot, "Classic Without Startup Art");
        Directory.CreateDirectory(old);
        File.WriteAllBytes(Path.Combine(old, "portal.dat"), CreateFixtureDat(13, introArt: false));
        File.WriteAllBytes(Path.Combine(old, "cell.dat"), CreateFixtureDat(13));
        var missingIntro = CreateFixtureDat(15, introArt: false);
        File.WriteAllBytes(portal, missingIntro);
        var diagnostics = UnrealDiagnostics.Begin(userDirectory, 9100, repair: false);
        diagnostics.Write(@"Checked C:\Users\Private Player\Games\Classic");
        UnrealGameData.EnsureReady(redData, [old, classic], packaged, CancellationToken.None, diagnostics.Write);
        True(File.ReadAllBytes(portal).SequenceEqual(classicDat),
            "a readable portal missing the startup record is repaired from the matching source");
        True(File.ReadAllBytes(cell).SequenceEqual(classicDat), "a portal content repair keeps the usable cell file");

        File.WriteAllBytes(portal, missingIntro);
        var patch = new byte[45];
        BinaryPrimitives.WriteUInt32LittleEndian(patch, 0x4c434341);
        BinaryPrimitives.WriteUInt32LittleEndian(patch.AsSpan(4), 2);
        BinaryPrimitives.WriteUInt32LittleEndian(patch.AsSpan(8), 6020);
        BinaryPrimitives.WriteUInt32LittleEndian(patch.AsSpan(12), 1);
        SHA1.HashData(missingIntro).CopyTo(patch, 16);
        BinaryPrimitives.WriteUInt32LittleEndian(patch.AsSpan(36), UnrealDatProbe.IntroArtId);
        BinaryPrimitives.WriteUInt32LittleEndian(patch.AsSpan(40), 1);
        File.WriteAllBytes(healthyPatch, patch);
        UnrealGameData.EnsureReady(redData, [classic], packaged, CancellationToken.None, diagnostics.Write);
        True(File.ReadAllBytes(portal).SequenceEqual(missingIntro) && File.Exists(healthyPatch),
            "the launcher keeps a valid client patch that supplies the startup record");

        var clientLog = UnrealDiagnostics.GetClientLogPath(userDirectory, 9100);
        File.WriteAllLines(clientLog,
        [
            "LogInit: Command Line: private-account test-secret",
            "LogACDMRuntime: Display: CLIDAT Update_Control start: portal iter 6020 records 10 bytes 4096",
        ]);
        File.WriteAllText(UnrealDiagnostics.GetWorldEntryLogPath(userDirectory, 9100),
            @"Terrain DAT record 0x1234FFFF could not be read in C:\Users\Private Player\AppData\Local\Aetherium\cell.dat");
        var report = UnrealDiagnostics.BuildReport(userDirectory, 9100);
        True(report.Contains("Selected Classic source", StringComparison.Ordinal) &&
             report.Contains("IntroUI record 0x06001924 present", StringComparison.Ordinal) &&
             report.Contains("CLIDAT Update_Control start", StringComparison.Ordinal),
            "the player can share the selected seed, startup record status, and patch trace");
        True(!report.Contains("Private Player", StringComparison.Ordinal) && !report.Contains("test-secret", StringComparison.Ordinal),
            "the report omits Windows usernames and raw process command lines");
        True(report.Contains("Terrain DAT record 0x1234FFFF", StringComparison.Ordinal),
            "the selected realm includes the shipping client's world-entry trace");
        True(!UnrealDiagnostics.BuildReport(userDirectory, 9000).Contains("0x1234FFFF", StringComparison.Ordinal),
            "Red world-entry records stay out of the White report");

        var cellDat = Path.Combine(redData, "cell.dat");
        var cellPatch = Path.ChangeExtension(cellDat, ".clidat");
        var truncatedCellPatch = patch[..^1];
        BinaryPrimitives.WriteUInt32LittleEndian(truncatedCellPatch.AsSpan(8), 6026);
        SHA1.HashData(File.ReadAllBytes(cellDat)).CopyTo(truncatedCellPatch, 16);
        BinaryPrimitives.WriteUInt32LittleEndian(truncatedCellPatch.AsSpan(36), 0x1234FFFF);
        File.WriteAllBytes(cellPatch, truncatedCellPatch);
        True(UnrealDiagnostics.BuildReport(userDirectory, 9100).Contains(
                "cell patch  client patch record 0x1234FFFF extends past the end of the file", StringComparison.Ordinal),
            "diagnostics catch a truncated cell patch payload even when its base binding matches");

        File.WriteAllBytes(portal, classicDat);
        var changedBaselineReport = UnrealDiagnostics.BuildReport(userDirectory, 9100);
        True(changedBaselineReport.Contains("client patch belongs to a different base DAT", StringComparison.Ordinal),
            "diagnostics show a mismatched patch even when the base already has the startup record");
        UnrealDiagnostics.Begin(userDirectory, 9100, repair: false);
        True(!File.Exists(UnrealDiagnostics.GetWorldEntryLogPath(userDirectory, 9100)),
            "a new Play attempt clears stale world-entry events");

        Console.WriteLine("Unreal launch handoff: PASS (quoted profile paths, realm isolation, data recovery, and shareable diagnostics)");
        if (proveUnrealLaunch) return 0;
    }
    finally
    {
        if (!Path.GetFullPath(proofRoot).StartsWith(Path.GetFullPath(Path.GetTempPath()),StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Unexpected proof path");
        Directory.Delete(proofRoot,true);
    }
}

static byte[] CreateFixtureDat(byte marker, bool introArt = true)
{
    var bytes = new byte[4096];
    const int headerOffset = 0x12c;
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(headerOffset), 0x5442);
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(headerOffset + 4), 1024);
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(headerOffset + 8), (uint)bytes.Length);
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(headerOffset + 12), 6013);
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(headerOffset + 28), 1024);
    if (introArt)
    {
        const int rootEntries = 1024 + 4 + 62 * 4;
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(rootEntries), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(rootEntries + 4), UnrealDatProbe.IntroArtId);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(rootEntries + 8), 2048);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(rootEntries + 12), 1);
    }
    bytes[^1] = marker;
    return bytes;
}

if (args.Length == 2 &&
    string.Equals(args[0], "--prove-display-repair", StringComparison.OrdinalIgnoreCase))
{
    return ProveDisplayRepair(args[1]);
}

static int ProveDisplayRepair(string installDirectory)
{
    var logPath = Path.Combine(Path.GetTempPath(), "aetherium-display-repair-proof.txt");
    var lines = new List<string>();
    Process? control = null;
    ClientLaunchResult? launch = null;
    try
    {
        var clientPath = Path.Combine(installDirectory, "client.exe");
        if (!File.Exists(clientPath))
        {
            throw new FileNotFoundException("Missing client.exe.", clientPath);
        }

        const string KeyPath = @"SOFTWARE\WOW6432Node\Microsoft\Microsoft Games\Asheron's Call\1.00";
        using (var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
        using (var key = baseKey.OpenSubKey(KeyPath, writable: true)
            ?? throw new InvalidOperationException("The AC graphics key is missing or not writable."))
        {
            key.SetValue("DirectDrawDevice", "Retired GPU", RegistryValueKind.String);
        }

        lines.Add("planted=" + ReadDeviceName(KeyPath));
        control = Process.Start(new ProcessStartInfo
        {
            FileName = clientPath,
            WorkingDirectory = installDirectory,
            Arguments = "-a proof -h play.aetherium.ac -p 9100",
            UseShellExecute = false,
        }) ?? throw new InvalidOperationException("The control client did not start.");
        lines.Add("control=" + ObserveClient(control, TimeSpan.FromSeconds(5)));
        StopProcess(control);

        GraphicsBootstrap.EnsureDisplayDeviceForLaunch();
        lines.Add("afterRepair=" + ReadDeviceName(KeyPath));

        var configPath = Path.Combine(installDirectory, "launcher.json");
        var config = JsonSerializer.Deserialize<LaunchConfig>(File.ReadAllText(configPath))
            ?? throw new InvalidOperationException("launcher.json was empty.");
        config.InstallPath = installDirectory;
        launch = ClientLauncher.Start(config);
        if (launch.Process is null)
        {
            throw new InvalidOperationException("Play did not return a client process.");
        }

        lines.Add("play=" + ObserveClient(launch.Process, TimeSpan.FromSeconds(8)));
        return lines.Any(line => line.StartsWith("afterRepair=<missing>", StringComparison.Ordinal)) &&
               lines.Any(line => line.StartsWith("play=", StringComparison.Ordinal) &&
                                 line.Contains("alive=true", StringComparison.Ordinal))
            ? 0
            : 1;
    }
    catch (Exception ex)
    {
        lines.Add(ex.GetType().Name + ": " + ex.Message);
        return 1;
    }
    finally
    {
        if (control is not null)
        {
            StopProcess(control);
        }

        if (launch?.Process is not null)
        {
            StopProcess(launch.Process);
        }

        launch?.AntiTamperGuard?.Dispose();
        File.WriteAllText(logPath, string.Join(Environment.NewLine, lines));
    }
}

static string ReadDeviceName(string keyPath)
{
    using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
    using var key = baseKey.OpenSubKey(keyPath, writable: false);
    return key?.GetValue("DirectDrawDevice") as string ?? "<missing>";
}

static string ObserveClient(Process process, TimeSpan duration)
{
    var deadline = DateTime.UtcNow + duration;
    string title = string.Empty;
    while (DateTime.UtcNow < deadline)
    {
        process.Refresh();
        if (process.HasExited)
        {
            return $"alive=false exit={process.ExitCode} title={title}";
        }

        try
        {
            if (!string.IsNullOrWhiteSpace(process.MainWindowTitle))
            {
                title = process.MainWindowTitle;
            }
        }
        catch (InvalidOperationException)
        {
            // The process exited between the refresh and the title read.
        }

        Thread.Sleep(250);
    }

    process.Refresh();
    return $"alive={(process.HasExited ? "false" : "true")} title={title}";
}

static void StopProcess(Process process)
{
    try
    {
        process.Refresh();
        if (!process.HasExited)
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit(5_000);
        }
    }
    catch (InvalidOperationException)
    {
        // Already gone.
    }
    catch (System.ComponentModel.Win32Exception)
    {
        // Access to the exiting process was lost.
    }
}

static void ProveAccountSlots()
{
    var migrated = new LaunchConfig
    {
        TicketKey = "LegacyAccount",
        VArg = "secret",
        Port = AetheriumInstallationConfiguration.RedServerPort,
    };
    migrated.EnsureSlots();
    Equal("LegacyAccount", migrated.Slots[0].Account, "legacy account migrates to slot 1");
    Equal("secret", migrated.Slots[0].Password, "legacy password migrates to slot 1");
    Equal(AetheriumInstallationConfiguration.RedServerPort, migrated.Slots[0].Port, "legacy server migrates to slot 1");
    Equal(string.Empty, migrated.Slots[1].Account, "slot 2 starts empty");
    migrated.Slots[0].Account = "Kept";
    migrated.TicketKey = "Ignored";
    migrated.EnsureSlots();
    Equal("Kept", migrated.SelectedSlot.Account, "existing slot is not replaced by the legacy field");

    var fromJson = JsonSerializer.Deserialize<LaunchConfig>("""
        { "TicketKey": "JsonAccount", "VArg": "pw", "Port": 9100 }
        """) ?? throw new InvalidOperationException("launcher json did not deserialize");
    fromJson.EnsureSlots();
    Equal("JsonAccount", fromJson.Slots.Single(slot => slot.Id == "1").Account, "json without slots migrates");

    var launch = new LaunchConfig();
    launch.EnsureSlots();
    launch.SelectedSlotId = "2";
    launch.Slots[1].Account = "Second";
    launch.Slots[1].Password = "other";
    launch.Slots[1].Port = AetheriumInstallationConfiguration.RedServerPort;
    launch.SyncSelectedSlotToLaunchFields();
    var parts = ClientLauncher.BuildArgumentParts(launch);
    True(parts.Contains("Second"), "slot 2 account is launched");
    True(parts.Contains("9100"), "slot 2 red port is launched");
    Equal("Second", launch.TicketKey, "selected slot is mirrored to the legacy account field");

    var root = Path.Combine(Path.GetTempPath(), "aetherium-slots-" + Guid.NewGuid().ToString("N"));
    var retail = Path.Combine(root, "retail");
    var retailPreferences = Path.Combine(retail, "Asheron's Call");
    Directory.CreateDirectory(retailPreferences);
    var retailIni = Path.Combine(retailPreferences, "UserPreferences.ini");
    File.WriteAllText(retailIni, "retail-marker");
    var install = Path.Combine(root, "install");
    var maps = Path.Combine(install, "game", "ui", "inputmaps");
    Directory.CreateDirectory(maps);
    File.WriteAllText(Path.Combine(maps, "keys.txt"), "keymap-marker");
    var slotRoot = Path.Combine(root, "slot");
    var registryRoot = @"Software\AetheriumPlay\slot-tests\" + Guid.NewGuid().ToString("N");
    try
    {
        var environment = ClientSlotStore.Prepare("1", install, safeGraphics: false, new SlotStorePaths
        {
            SlotRoot = slotRoot,
            RetailDocuments = retail,
            SkipRegistry = true,
        });
        var slotIni = Path.Combine(environment.SlotDocuments, "Asheron's Call", "UserPreferences.ini");
        Equal("retail-marker", File.ReadAllText(slotIni), "empty slot copies retail preferences once");
        Equal(
            "keymap-marker",
            File.ReadAllText(Path.Combine(environment.SlotMaps, "keys.txt")),
            "empty slot copies input maps once");
        File.WriteAllText(retailIni, "changed-retail");
        ClientSlotStore.Prepare("1", install, false, new SlotStorePaths
        {
            SlotRoot = slotRoot,
            RetailDocuments = retail,
            SkipRegistry = true,
        });
        Equal("retail-marker", File.ReadAllText(slotIni), "later launch does not recopy retail preferences");
        Equal("changed-retail", File.ReadAllText(retailIni), "retail preferences stay untouched");

        var emptyRetail = Path.Combine(root, "missing-retail");
        var emptySlot = Path.Combine(root, "empty-slot");
        var seeded = ClientSlotStore.Prepare("2", install, false, new SlotStorePaths
        {
            SlotRoot = emptySlot,
            RetailDocuments = emptyRetail,
            SkipRegistry = true,
        });
        True(
            File.Exists(Path.Combine(seeded.SlotDocuments, "Asheron's Call", "UserPreferences.ini")),
            "missing retail prefs are seeded only in the slot");
        True(!Directory.Exists(emptyRetail), "missing retail documents folder is not created");

        using (var rootKey = Registry.CurrentUser.CreateSubKey(registryRoot))
        using (var machine = rootKey.CreateSubKey("machine"))
        using (var slotKey = rootKey.CreateSubKey("slot"))
        {
            machine.SetValue("ScreenWidth", 1024, RegistryValueKind.DWord);
            machine.SetValue("DirectDrawDevice", "stale", RegistryValueKind.String);
            machine.SetValue("FullScreen", 0, RegistryValueKind.DWord);
            ClientSlotStore.SeedGraphicsKey(slotKey, machine, safeDefaults: false);
            Equal(1024, (int)slotKey.GetValue("ScreenWidth")!, "slot graphics copy resolution once");
            Equal("stale", (string)machine.GetValue("DirectDrawDevice")!, "machine graphics key is not rewritten");
            True(slotKey.GetValue("DirectDrawDevice") is null, "stale device is cleared only on the slot key");
            Equal(1, (int)slotKey.GetValue("FullScreen")!, "slot graphics are repaired");
            Equal(0, (int)machine.GetValue("FullScreen")!, "retail fullscreen value stays put");
            machine.SetValue("ScreenWidth", 640, RegistryValueKind.DWord);
            ClientSlotStore.SeedGraphicsKey(slotKey, machine, safeDefaults: false);
            Equal(1024, (int)slotKey.GetValue("ScreenWidth")!, "later launch does not recopy machine graphics");
        }

        var rewritten = new byte[512];
        var rewrite = RewriteSlotPath(
            @"C:\Users\a\Documents\Asheron's Call\UserPreferences.ini",
            @"C:\Users\a\Documents",
            @"D:\slot\Documents",
            @"D:\slot\game\ui\inputmaps",
            rewritten);
        Equal(1, rewrite, "documents path is rewritten");
        Equal(
            @"D:\slot\Documents\Asheron's Call\UserPreferences.ini",
            Encoding.ASCII.GetString(rewritten).TrimEnd('\0'),
            "documents rewrite target");

        Array.Clear(rewritten);
        rewrite = RewriteSlotPath(
            @"C:\asheronscalldm\game\ui\inputmaps\keys.txt",
            @"C:\Users\a\Documents",
            @"D:\slot\Documents",
            @"D:\slot\game\ui\inputmaps",
            rewritten);
        Equal(1, rewrite, "input map path is rewritten");
        Equal(
            @"D:\slot\game\ui\inputmaps\keys.txt",
            Encoding.ASCII.GetString(rewritten).TrimEnd('\0'),
            "input map rewrite target");

        Array.Clear(rewritten);
        rewrite = RewriteSlotPath(
            @"C:\asheronscalldm\portal.dat",
            @"C:\Users\a\Documents",
            @"D:\slot\Documents",
            @"D:\slot\game\ui\inputmaps",
            rewritten);
        Equal(0, rewrite, "game dat path stays shared");
        Equal(
            @"C:\asheronscalldm\portal.dat",
            Encoding.ASCII.GetString(rewritten).TrimEnd('\0'),
            "portal.dat rewrite is a no-op");

        Array.Clear(rewritten);
        rewrite = RewriteSlotPath(
            @"C:\Users\a\DocumentsBackup\notes.txt",
            @"C:\Users\a\Documents",
            @"D:\slot\Documents",
            @"D:\slot\game\ui\inputmaps",
            rewritten);
        Equal(0, rewrite, "a longer folder name is not treated as documents");
    }
    finally
    {
        try
        {
            Registry.CurrentUser.DeleteSubKeyTree(registryRoot, throwOnMissingSubKey: false);
        }
        catch (ArgumentException)
        {
            // The graphics seed did not create the key.
        }

        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }
}

static void ProveClientDatWorkspaces()
{
    var root = Path.Combine(
        Path.GetTempPath(),
        "aetherium-dat-workspace-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(root);
    try
    {
        File.WriteAllBytes(Path.Combine(root, "client.exe"), [0x43, 0x4C, 0x49, 0x45, 0x4E, 0x54]);
        File.WriteAllBytes(Path.Combine(root, "portal.dat"), [0x10, 0x20, 0x30]);
        File.WriteAllBytes(Path.Combine(root, "cell.dat"), [0x40, 0x50, 0x60]);
        File.WriteAllBytes(Path.Combine(root, "runtime.dll"), [0x70, 0x80]);

        var slotOne = ClientDatWorkspace.PrepareFromSeed(root, "1");
        True(
            slotOne.WorkingDirectory.EndsWith(
                Path.Combine("multiclient", "slot-1"),
                StringComparison.OrdinalIgnoreCase),
            "slot 1 uses a private DAT workspace");
        BytesEqual(
            [0x10, 0x20, 0x30],
            File.ReadAllBytes(Path.Combine(slotOne.WorkingDirectory, "portal.dat")),
            "slot 1 portal seeded from install root");
        BytesEqual(
            [0x40, 0x50, 0x60],
            File.ReadAllBytes(Path.Combine(slotOne.WorkingDirectory, "cell.dat")),
            "slot 1 cell seeded from install root");
        BytesEqual(
            [0x70, 0x80],
            File.ReadAllBytes(Path.Combine(slotOne.WorkingDirectory, "runtime.dll")),
            "slot runtime files are private copies");

        File.WriteAllBytes(
            Path.Combine(slotOne.WorkingDirectory, "portal.dat"),
            [0x10, 0x20, 0x30, 0xAA]);
        File.WriteAllBytes(
            Path.Combine(slotOne.WorkingDirectory, "cell.dat"),
            [0x40, 0x50, 0x60, 0xBB]);
        ClientDatWorkspace.PromoteToSeed(slotOne.WorkingDirectory, root);

        BytesEqual(
            [0x10, 0x20, 0x30, 0xAA],
            File.ReadAllBytes(Path.Combine(root, "portal.dat")),
            "drained slot portal promotes to install seed");
        BytesEqual(
            [0x40, 0x50, 0x60, 0xBB],
            File.ReadAllBytes(Path.Combine(root, "cell.dat")),
            "drained slot cell promotes to install seed");

        // Simulate power loss after portal.dat was replaced but before cell.dat.
        // The durable stage+marker must replay the complete pair before any
        // subsequent slot is allowed to clone the seed.
        var interruptedTransaction = Guid.NewGuid().ToString("N");
        var interruptedStage = Path.Combine(
            root,
            ".aetherium-dat-seed-stage",
            interruptedTransaction);
        Directory.CreateDirectory(interruptedStage);
        File.WriteAllBytes(
            Path.Combine(interruptedStage, "portal.dat"),
            [0x10, 0x20, 0x30, 0xCC]);
        File.WriteAllBytes(
            Path.Combine(interruptedStage, "cell.dat"),
            [0x40, 0x50, 0x60, 0xDD]);
        File.WriteAllText(
            Path.Combine(root, ".aetherium-dat-seed.pending"),
            interruptedTransaction);
        File.WriteAllBytes(
            Path.Combine(root, "portal.dat"),
            [0x10, 0x20, 0x30, 0xCC]);

        ClientDatWorkspace.RecoverPendingSeedPromotion(root);
        BytesEqual(
            [0x10, 0x20, 0x30, 0xCC],
            File.ReadAllBytes(Path.Combine(root, "portal.dat")),
            "interrupted promotion replays portal from durable stage");
        BytesEqual(
            [0x40, 0x50, 0x60, 0xDD],
            File.ReadAllBytes(Path.Combine(root, "cell.dat")),
            "interrupted promotion repairs the paired cell before next launch");
        True(
            !File.Exists(Path.Combine(root, ".aetherium-dat-seed.pending")),
            "recovered seed transaction clears its pending marker");

        var slotTwo = ClientDatWorkspace.PrepareFromSeed(root, "2");
        True(
            !slotTwo.WorkingDirectory.Equals(
                slotOne.WorkingDirectory,
                StringComparison.OrdinalIgnoreCase),
            "account slots never share a writable DAT directory");
        BytesEqual(
            [0x10, 0x20, 0x30, 0xCC],
            File.ReadAllBytes(Path.Combine(slotTwo.WorkingDirectory, "portal.dat")),
            "queued slot receives recovered promoted portal revision");
        BytesEqual(
            [0x40, 0x50, 0x60, 0xDD],
            File.ReadAllBytes(Path.Combine(slotTwo.WorkingDirectory, "cell.dat")),
            "queued slot receives recovered promoted cell revision");

        var unsafeSlotRejected = false;
        try
        {
            _ = ClientDatWorkspace.GetWorkspaceDirectory(root, "../");
        }
        catch (ArgumentException)
        {
            unsafeSlotRejected = true;
        }

        True(unsafeSlotRejected, "unsafe slot path cannot escape private DAT root");
    }
    finally
    {
        Directory.Delete(root, recursive: true);
    }
}

static void ProveSharedDatLaunchGate()
{
    var root = Path.Combine(
        Path.GetTempPath(),
        "aetherium-dat-gate-" + Guid.NewGuid().ToString("N"));
    var otherRoot = root + "-other";
    Directory.CreateDirectory(root);
    Directory.CreateDirectory(otherRoot);
    try
    {
        Equal(
            SharedDatLaunchGate.GetMutexNameForTest(root),
            SharedDatLaunchGate.GetMutexNameForTest(root + Path.DirectorySeparatorChar),
            "shared DAT mutex normalizes trailing separators");
        Equal(
            SharedDatLaunchGate.GetMutexNameForTest(root),
            SharedDatLaunchGate.GetMutexNameForTest(root.ToUpperInvariant()),
            "shared DAT mutex normalizes Windows path casing");
        True(
            !string.Equals(
                SharedDatLaunchGate.GetMutexNameForTest(root),
                SharedDatLaunchGate.GetMutexNameForTest(otherRoot),
                StringComparison.Ordinal),
            "separate AC installs use independent shared DAT mutexes");

        using (var owner = SharedDatLaunchGate.Acquire(root))
        {
            var secondWriterRejected = false;
            try
            {
                using var duplicate = SharedDatLaunchGate.Acquire(root);
            }
            catch (SharedDatBusyException)
            {
                secondWriterRejected = true;
            }

            True(secondWriterRejected, "shared DAT gate rejects a concurrent writer");

            using var independentInstall = SharedDatLaunchGate.Acquire(otherRoot);
            True(
                !string.Equals(
                    owner.MutexName,
                    independentInstall.MutexName,
                    StringComparison.Ordinal),
                "another install can update while the first install is locked");

            using var canceled = new CancellationTokenSource();
            canceled.Cancel();
            var canceledWaitRejected = false;
            try
            {
                using var duplicate = SharedDatLaunchGate.AcquireWhenAvailable(
                    root,
                    canceled.Token);
            }
            catch (OperationCanceledException)
            {
                canceledWaitRejected = true;
            }

            True(
                canceledWaitRejected,
                "queued shared DAT launch cancels without creating a second writer");
        }

        var queuedOwner = SharedDatLaunchGate.Acquire(root);
        using var queuedStarted = new ManualResetEventSlim(false);
        var queuedAcquire = Task.Run(() =>
        {
            queuedStarted.Set();
            return SharedDatLaunchGate.AcquireWhenAvailable(
                root,
                CancellationToken.None);
        });
        queuedStarted.Wait();
        Thread.Sleep(SharedDatLaunchGate.PollInterval + SharedDatLaunchGate.PollInterval);
        True(
            !queuedAcquire.IsCompleted,
            "queued second launch waits while the first install owns the DAT mutex");
        queuedOwner.Dispose();
        using (var queuedLease = queuedAcquire.GetAwaiter().GetResult())
        {
            Equal(
                SharedDatLaunchGate.GetMutexNameForTest(root),
                queuedLease.MutexName,
                "queued second launch becomes the updater after the first releases");
        }

        using (var afterRelease = SharedDatLaunchGate.Acquire(root))
        {
            True(
                !afterRelease.RecoveredAbandonedOwner,
                "normal owner release is not reported as crash recovery");
        }

        var mutexName = SharedDatLaunchGate.GetMutexNameForTest(root);
        using var abandonedMutex = new Mutex(initiallyOwned: false, mutexName);
        using var abandonedReady = new ManualResetEventSlim(false);
        var crashedOwner = new Thread(() =>
        {
            abandonedMutex.WaitOne();
            abandonedReady.Set();
            // Deliberately exit without ReleaseMutex. Windows marks this mutex
            // abandoned exactly as it would if a launcher process were killed.
        });
        crashedOwner.Start();
        abandonedReady.Wait();
        crashedOwner.Join();

        using var recovered = SharedDatLaunchGate.Acquire(root);
        True(
            recovered.RecoveredAbandonedOwner,
            "abandoned/crashed shared DAT owner becomes the next retry owner");
    }
    finally
    {
        Directory.Delete(root, recursive: true);
        Directory.Delete(otherRoot, recursive: true);
    }
}

[DllImport("SlotIsolation.dll", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
static extern int SlotIsolation_RewriteA(
    string path,
    string retailDocs,
    string slotDocs,
    string slotMaps,
    byte[] output,
    int outputChars);

static int RewriteSlotPath(
    string path,
    string retailDocs,
    string slotDocs,
    string slotMaps,
    byte[] output)
{
    Array.Clear(output);
    return SlotIsolation_RewriteA(path, retailDocs, slotDocs, slotMaps, output, output.Length);
}

static void Equal<T>(T expected, T actual, string label)
    where T : notnull
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
    {
        throw new InvalidOperationException(
            $"{label}: expected {expected}, got {actual}");
    }
}

static void True(bool value, string label)
{
    if (!value)
    {
        throw new InvalidOperationException($"{label}: expected true");
    }
}

static void BytesEqual(byte[] expected, byte[] actual, string label)
{
    if (!actual.AsSpan().SequenceEqual(expected))
    {
        throw new InvalidOperationException(
            $"{label}: expected {Convert.ToHexString(expected)}, got {Convert.ToHexString(actual)}");
    }
}

static int DecodeInternalNearBranch(byte[] code, int instructionOffset)
{
    int length;
    int displacementOffset;
    if (code[instructionOffset] == 0xE9)
    {
        length = 5;
        displacementOffset = instructionOffset + 1;
    }
    else if (code[instructionOffset] == 0x0F &&
             code[instructionOffset + 1] is >= 0x80 and <= 0x8F)
    {
        length = 6;
        displacementOffset = instructionOffset + 2;
    }
    else
    {
        throw new InvalidOperationException(
            $"No near branch at wrapper offset {instructionOffset}.");
    }

    var displacement = BinaryPrimitives.ReadInt32LittleEndian(
        code.AsSpan(displacementOffset, sizeof(int)));
    return instructionOffset + length + displacement;
}

const string GraphicsRepairTestKey = @"Software\AetheriumPlayTests\GraphicsRepair";
Registry.CurrentUser.DeleteSubKeyTree(GraphicsRepairTestKey, throwOnMissingSubKey: false);
using (var graphicsKey = Registry.CurrentUser.CreateSubKey(GraphicsRepairTestKey, writable: true)
    ?? throw new InvalidOperationException("Could not create the graphics repair test key."))
{
    graphicsKey.SetValue("DirectDrawDevice", "Retired GPU");
    graphicsKey.SetValue("DirectDrawGUID", new byte[16], RegistryValueKind.Binary);
    graphicsKey.SetValue("UseHardware", 0, RegistryValueKind.DWord);
    graphicsKey.SetValue("DoubleBuffer", 0, RegistryValueKind.DWord);
    graphicsKey.SetValue("FullScreen", 0, RegistryValueKind.DWord);
    graphicsKey.SetValue("ScreenWidth", 1600, RegistryValueKind.DWord);
    True(GraphicsBootstrap.HasStaleDisplayDevice(graphicsKey), "stale display device detected");
    GraphicsBootstrap.ClearStaleDisplayDevice(graphicsKey);
    True(!GraphicsBootstrap.HasStaleDisplayDevice(graphicsKey), "stale display device cleared");
    Equal(1600, (int)graphicsKey.GetValue("ScreenWidth")!, "resolution preserved");
    True(
        !graphicsKey.GetValueNames().Any(name =>
            name.Equals("DirectDrawDevice", StringComparison.OrdinalIgnoreCase)),
        "DirectDrawDevice removed");
    True(
        !graphicsKey.GetValueNames().Any(name =>
            name.Equals("DirectDrawGUID", StringComparison.OrdinalIgnoreCase)),
        "DirectDrawGUID removed");
}

Registry.CurrentUser.DeleteSubKeyTree(GraphicsRepairTestKey, throwOnMissingSubKey: false);

var parsedWorldStatus = ServerStatusService.ParseForTest("""
    {
      "realms": [
        { "id": "white", "kind": "npk", "worldReady": true, "onlineCount": 2 },
        { "id": "red", "kind": "pk", "worldReady": false, "onlineCount": 0 }
      ]
    }
    """);
True(parsedWorldStatus.StatusKnown, "launcher world status payload recognized");
var parsedWhiteStatus = parsedWorldStatus.White
    ?? throw new InvalidOperationException("launcher status payload missing White");
var parsedRedStatus = parsedWorldStatus.Red
    ?? throw new InvalidOperationException("launcher status payload missing Red");
True(parsedWhiteStatus.IsOnline, "launcher White online state");
Equal(2, parsedWhiteStatus.OnlineCount, "launcher White online count");
True(!parsedRedStatus.IsOnline, "launcher Red offline state");
Equal(0, parsedRedStatus.OnlineCount, "launcher Red online count");
True(
    !ServerStatusService.ParseForTest("{\"isOnline\":false}").StatusKnown,
    "launcher incomplete world status stays unknown");

var useTimeSignature = NativeClientDddAcceleration.SupportedSignatureForTest();
Equal(32, useTimeSignature.Length, "UseTime signature length");
BytesEqual(
    Convert.FromHexString(
        "558BEC83E4F883EC08535556578BF98B470485C0BEF8B77E007537A178086600"),
    useTimeSignature,
    "UseTime signature");

var downloadStatusSignature =
    NativeClientDddAcceleration.DownloadStatusSignatureForTest();
Equal(50, downloadStatusSignature.Length, "download-status signature length");
BytesEqual(
    Convert.FromHexString(
        "8B41108B54240489028B41148B54240889028B411C8B54240C89028B41208B542410" +
        "89028B511833C083FA030F94C0C21000"),
    downloadStatusSignature,
    "download-status signature");

var originalUseTime = NativeClientDddAcceleration.OriginalUseTimePrologueForTest();
var originalDownloadStatus =
    NativeClientDddAcceleration.OriginalDownloadStatusTailForTest();
BytesEqual(
    Convert.FromHexString("558BEC83E4F8"),
    originalUseTime,
    "UseTime rollback bytes");
BytesEqual(
    Convert.FromHexString("8B511833C083FA030F94C0C21000"),
    originalDownloadStatus,
    "download-status rollback bytes");

var originalSpellRegion = NativeClientDddAcceleration.OriginalSpellRegionPrologueForTest();
BytesEqual(
    Convert.FromHexString("83EC18568BF1"),
    originalSpellRegion,
    "SpellRegion rollback bytes");

BytesEqual(
    Convert.FromHexString("83EC0C5355568BF1"),
    NativeClientDddAcceleration.OriginalAllegPanelPrologueForTest(),
    "AllegPanel rollback bytes");

var originalVersion = NativeClientDddAcceleration.OriginalVersionForTest();
var capabilityVersion = NativeClientDddAcceleration.CapabilityVersionForTest();
Equal(12, originalVersion.Length, "original version literal length");
Equal(12, capabilityVersion.Length, "capability version literal length");
BytesEqual("2005.02.001\0"u8.ToArray(), originalVersion, "original version literal");
BytesEqual("2005.02.A10\0"u8.ToArray(), capabilityVersion, "capability version literal");

var publicProfile = NativeClientDddAcceleration.PublicProfileForTest();
Equal(NativeClientDddAcceleration.PublicProfileId, publicProfile.Id, "public profile id");
Equal(CommunityClientBootstrap.ExpectedSize, publicProfile.ExpectedSize, "public profile size");
Equal(
    CommunityClientBootstrap.ExpectedSha256,
    publicProfile.ExpectedSha256,
    "public profile SHA-256");
Equal(NativeClientDddAcceleration.UseTimeRva, publicProfile.UseTimeRva, "public UseTime RVA");
Equal(
    NativeClientDddAcceleration.DownloadStatusRva,
    publicProfile.DownloadStatusRva,
    "public download-status RVA");
Equal(
    NativeClientDddAcceleration.VersionLiteralRva,
    publicProfile.VersionLiteralRva,
    "public version-literal RVA");
BytesEqual(useTimeSignature, publicProfile.ExpectedUseTimeSignature, "public profile UseTime signature");
Equal(
    publicProfile.Id,
    NativeClientDddAcceleration.IdentifySupportedProfileForTest(
        publicProfile.ExpectedSize,
        publicProfile.ExpectedSha256.ToLowerInvariant()).Id,
    "case-insensitive public profile selection");

var adminProfile = NativeClientDddAcceleration.AdminProfileForTest();
Equal(NativeClientDddAcceleration.AdminProfileId, adminProfile.Id, "admin profile id");
Equal(NativeClientDddAcceleration.AdminExpectedSize, adminProfile.ExpectedSize, "admin profile size");
Equal(
    NativeClientDddAcceleration.AdminExpectedSha256,
    adminProfile.ExpectedSha256,
    "admin profile SHA-256");
Equal(
    NativeClientDddAcceleration.AdminUseTimeRva,
    adminProfile.UseTimeRva,
    "admin UseTime RVA");
Equal(
    NativeClientDddAcceleration.AdminDownloadStatusRva,
    adminProfile.DownloadStatusRva,
    "admin download-status RVA");
Equal(
    NativeClientDddAcceleration.AdminVersionLiteralRva,
    adminProfile.VersionLiteralRva,
    "admin version-literal RVA");
BytesEqual(
    Convert.FromHexString(
        "558BEC83E4F883EC08535556578BF98B470485C0BE787E93007537A1D0C27A00"),
    adminProfile.ExpectedUseTimeSignature,
    "admin profile UseTime signature");
BytesEqual(
    downloadStatusSignature,
    adminProfile.ExpectedDownloadStatusSignature,
    "admin profile download-status signature");
BytesEqual(originalVersion, adminProfile.OriginalVersionLiteral, "admin original version literal");
Equal(
    adminProfile.Id,
    NativeClientDddAcceleration.IdentifySupportedProfileForTest(
        adminProfile.ExpectedSize,
        adminProfile.ExpectedSha256).Id,
    "exact admin profile selection");
var unknownProfileRejected = false;
try
{
    _ = NativeClientDddAcceleration.IdentifySupportedProfileForTest(
        adminProfile.ExpectedSize,
        new string('0', 64));
}
catch (InvalidDataException)
{
    unknownProfileRejected = true;
}

True(unknownProfileRejected, "unknown same-size admin image rejection");

var processNameMatch = new RunningProgramIdentity(
    101,
    "cheatengine-x86_64",
    "Cheat Engine 7.5",
    "cheatengine-x86_64.exe",
    null,
    null,
    null,
    null);
True(ClientAntiTamper.IsKnownCheatEngineIdentity(processNameMatch),
    "official Cheat Engine process name");

var renamedMetadataMatch = new RunningProgramIdentity(
    102,
    "calculator",
    "Cheat Engine 7.5",
    "calculator.exe",
    "cheatengine-x86_64.exe",
    "Cheat Engine",
    "Cheat Engine",
    "Cheat Engine 7.5");
True(ClientAntiTamper.IsKnownCheatEngineIdentity(renamedMetadataMatch),
    "renamed Cheat Engine version metadata");

var safeBrowser = new RunningProgramIdentity(
    103,
    "chrome",
    "Cheat Engine download - Google Chrome",
    "chrome.exe",
    "chrome.exe",
    "Google LLC",
    "Google Chrome",
    "Google Chrome");
True(!ClientAntiTamper.IsKnownCheatEngineIdentity(safeBrowser),
    "ordinary browser identity");

var safeSimilarName = new RunningProgramIdentity(
    104,
    "cheat-sheet",
    "Cheat Engine Notes - Notepad",
    "cheat-sheet.exe",
    "cheat-sheet.exe",
    "Example Company",
    "Study helper",
    "Study helper");
True(!ClientAntiTamper.IsKnownCheatEngineIdentity(safeSimilarName),
    "non-Cheat-Engine similar process name");

var renamedWindowMatch = new RunningProgramIdentity(
    105,
    "calculator",
    "Cheat Engine 7.5",
    "calculator.exe",
    "calculator.exe",
    null,
    null,
    null);
True(ClientAntiTamper.IsKnownCheatEngineIdentity(renamedWindowMatch),
    "renamed Cheat Engine exact top-level title");

var megaDnsFailure = new HttpRequestException(
    "No such host is known. (gfs270n223.userstorage.mega.co.nz:80)");
True(
    DownloadProgressForm.FormatSetupFailure(megaDnsFailure)
        .Contains("could not reach MEGA", StringComparison.OrdinalIgnoreCase),
    "MEGA storage DNS failure message");
Equal(
    "bad hash",
    DownloadProgressForm.FormatSetupFailure(new InvalidDataException("bad hash")),
    "non-DNS setup failure message");

Equal(
    processNameMatch,
    ClientAntiTamper.FindKnownMemoryEditor([safeBrowser, processNameMatch])!,
    "first prohibited running program");

// Test-only accessors must not expose mutable runtime guards or rollback bytes.
useTimeSignature[0] = 0;
downloadStatusSignature[0] = 0;
originalUseTime[0] = 0;
originalDownloadStatus[0] = 0;
originalSpellRegion[0] = 0;
originalVersion[0] = 0;
capabilityVersion[0] = 0;
Equal((byte)0x55, NativeClientDddAcceleration.SupportedSignatureForTest()[0],
    "UseTime signature clone");
Equal((byte)0x8B, NativeClientDddAcceleration.DownloadStatusSignatureForTest()[0],
    "download-status signature clone");
Equal((byte)0x55, NativeClientDddAcceleration.OriginalUseTimePrologueForTest()[0],
    "UseTime rollback clone");
Equal((byte)0x8B, NativeClientDddAcceleration.OriginalDownloadStatusTailForTest()[0],
    "download-status rollback clone");
Equal((byte)0x83, NativeClientDddAcceleration.OriginalSpellRegionPrologueForTest()[0],
    "SpellRegion rollback clone");
Equal((byte)0x83, NativeClientDddAcceleration.OriginalAllegPanelPrologueForTest()[0],
    "AllegPanel rollback clone");
Equal((byte)0x8B, NativeClientDddAcceleration.OriginalSetIntPrologueForTest()[0],
    "SetInt rollback clone");
Equal((byte)0x51, NativeClientDddAcceleration.OriginalInfoBoxPrologueForTest()[0],
    "InfoBox rollback clone");
Equal((byte)'2', NativeClientDddAcceleration.OriginalVersionForTest()[0],
    "original-version clone");
Equal((byte)'2', NativeClientDddAcceleration.CapabilityVersionForTest()[0],
    "capability-version clone");

var remoteBase = new IntPtr(0x0100_0000);
var datDrainStateAddress = IntPtr.Add(remoteBase, 0x10_000);
var remoteCode = NativeClientDddAcceleration.BuildRemoteCode(remoteBase);
Equal(NativeClientDddAcceleration.RemoteCodeSize, remoteCode.Length, "remote code size");
var wrapperLength =
    NativeClientDddAcceleration.UseTimeWrapperLengthForTest(remoteBase);
Equal(129, wrapperLength, "UseTime wrapper length");
True(wrapperLength <= NativeClientDddAcceleration.UseTimeTrampolineOffset,
    "UseTime wrapper/trampoline non-overlap");

var expectedUseTimeWrapper = Convert.FromHexString(
    "5356578BF1BF00000101833F020F846A000000BB080000008B460485C00F8433000000" +
    "8338000F842A0000008B7E0885FF0F840A000000837F60200F833C0000008B7E0C85FF" +
    "0F840A000000837F60200F83270000008BCEE8330000004B0F84190000008B460485C0" +
    "0F840E0000008338000F8405000000E99BFFFFFF5F5E5BC3");
BytesEqual(expectedUseTimeWrapper, remoteCode[..wrapperLength],
    "high-water queue-drain wrapper");

// Every internal branch must land on the intended instruction boundary.
var expectedBranches = new (int Instruction, int Target)[]
{
    (13, 125),
    (29, 86),
    (38, 86),
    (49, 65),
    (59, 125),
    (70, 86),
    (80, 125),
    (94, 125),
    (105, 125),
    (114, 125),
    (120, 24),
};
foreach (var (instruction, target) in expectedBranches)
{
    Equal(target, DecodeInternalNearBranch(remoteCode, instruction),
        $"wrapper branch at {instruction}");
}

var originalCall =
    NativeClientDddAcceleration.UseTimeOriginalCallOffsetForTest(remoteBase);
Equal(88, originalCall, "wrapper original-call offset");
Equal((byte)0xE8, remoteCode[originalCall], "wrapper CALL opcode");
Equal(
    IntPtr.Add(remoteBase, NativeClientDddAcceleration.UseTimeTrampolineOffset),
    NativeClientDddAcceleration.DecodeRelativeTarget(remoteCode, originalCall, remoteBase),
    "wrapper call target");

var trampoline = NativeClientDddAcceleration.UseTimeTrampolineOffset;
BytesEqual(
    Convert.FromHexString("558BEC83E4F8"),
    remoteCode[trampoline..(trampoline + 6)],
    "trampoline prologue");
Equal((byte)0xE9, remoteCode[trampoline + 6], "trampoline jump opcode");
Equal(
    new IntPtr(unchecked((int)(NativeClientDddAcceleration.PreferredImageBase +
                               NativeClientDddAcceleration.UseTimeRva + 6))),
    NativeClientDddAcceleration.DecodeRelativeTarget(remoteCode, trampoline + 6, remoteBase),
    "trampoline continuation");

var adminRemoteCode = NativeClientDddAcceleration.BuildRemoteCode(remoteBase, adminProfile);
Equal(
    new IntPtr(unchecked((int)(adminProfile.PreferredImageBase + adminProfile.UseTimeRva + 6))),
    NativeClientDddAcceleration.DecodeRelativeTarget(
        adminRemoteCode,
        trampoline + 6,
        remoteBase),
    "admin trampoline continuation");

var statusWrapper = NativeClientDddAcceleration.DownloadStatusDrainWrapperForTest(datDrainStateAddress);
BytesEqual(
    Convert.FromHexString(
        "33C0BA00000101833A030F8456000000837918030F85500000008B510485D20F84" +
        "45000000833A000F853C0000008B510885D20F840A000000837A60000F85270000" +
        "008B510C85D20F840A000000837A60000F8512000000BA00000101C70202000000" +
        "C2100040C21000BA00000101C70201000000C21000"),
    statusWrapper,
    "download-status drain wrapper source");
BytesEqual(
    statusWrapper,
    remoteCode[
        NativeClientDddAcceleration.DownloadStatusWrapperOffset..
        (NativeClientDddAcceleration.DownloadStatusWrapperOffset + statusWrapper.Length)],
    "download-status drain wrapper placement");
statusWrapper[0] = 0;
Equal((byte)0x33,
    NativeClientDddAcceleration.DownloadStatusDrainWrapperForTest(datDrainStateAddress)[0],
    "download-status wrapper clone");

var spellSignature = NativeClientDddAcceleration.SpellRegionSignatureForTest();
Equal(32, spellSignature.Length, "SpellRegion signature length");
BytesEqual(
    Convert.FromHexString(
        "83EC18568BF18B8EC4000000E8FFA4F6FF8B86D400000085C00F84BD000000B9"),
    spellSignature,
    "public SpellRegion::Update signature");
BytesEqual(
    Convert.FromHexString("83EC18568BF1"),
    NativeClientDddAcceleration.OriginalSpellRegionPrologueForTest(),
    "SpellRegion rollback bytes");
Equal(
    NativeClientDddAcceleration.SpellRegionUpdateRva,
    publicProfile.SpellRegion.UpdateRva,
    "public SpellRegion RVA");
Equal(
    NativeClientDddAcceleration.SpellRegionUpdateFileOffset,
    publicProfile.SpellRegion.UpdateFileOffset,
    "public SpellRegion file offset");
Equal(
    NativeClientDddAcceleration.SpellRegionUpdateSize,
    publicProfile.SpellRegion.UpdateSize,
    "public SpellRegion size");
Equal(NativeClientDddAcceleration.SpellDurationRva, publicProfile.SpellRegion.SpellDurationRva,
    "public SpellDuration RVA");
Equal(NativeClientDddAcceleration.TextRegionGetTextRva, publicProfile.SpellRegion.GetTextRva,
    "public GetText RVA");
Equal(NativeClientDddAcceleration.TextRegionSetTextRva, publicProfile.SpellRegion.SetTextRva,
    "public SetText RVA");
BytesEqual(spellSignature, publicProfile.SpellRegion.ExpectedSignature,
    "public profile SpellRegion signature");
spellSignature[0] = 0;
Equal((byte)0x83, NativeClientDddAcceleration.SpellRegionSignatureForTest()[0],
    "SpellRegion signature clone");
BytesEqual(
    Convert.FromHexString(
        "83EC18568BF18B8EC4000000E8AF59F6FF8B86D400000085C00F84BD000000B9"),
    adminProfile.SpellRegion.ExpectedSignature,
    "admin profile SpellRegion signature");
Equal(
    NativeClientDddAcceleration.AdminSpellRegionUpdateRva,
    adminProfile.SpellRegion.UpdateRva,
    "admin SpellRegion RVA");
Equal(
    NativeClientDddAcceleration.SpellRegionUpdateSize,
    adminProfile.SpellRegion.UpdateSize,
    "admin SpellRegion size");

var spellWrapper = NativeClientDddAcceleration.SpellRegionWrapperForTest(remoteBase);
var spellWrapperLength =
    NativeClientDddAcceleration.SpellRegionWrapperLengthForTest(remoteBase);
Equal(spellWrapperLength, spellWrapper.Length, "SpellRegion wrapper length accessor");
True(
    NativeClientDddAcceleration.SpellRegionWrapperOffset + spellWrapperLength <=
    NativeClientDddAcceleration.SetIntSignedWrapperOffset,
    "SpellRegion wrapper/SetInt containment");
BytesEqual(
    spellWrapper,
    remoteCode[
        NativeClientDddAcceleration.SpellRegionWrapperOffset..
        (NativeClientDddAcceleration.SpellRegionWrapperOffset + spellWrapperLength)],
    "SpellRegion wrapper placement");
spellWrapper[0] = 0;
Equal((byte)0x55,
    NativeClientDddAcceleration.SpellRegionWrapperForTest(remoteBase)[0],
    "SpellRegion wrapper clone");

var spellWrapperAddress =
    IntPtr.Add(remoteBase, NativeClientDddAcceleration.SpellRegionWrapperOffset);
var placedSpellWrapper = remoteCode[
    NativeClientDddAcceleration.SpellRegionWrapperOffset..
    (NativeClientDddAcceleration.SpellRegionWrapperOffset + spellWrapperLength)];
var spellDurationAddress = new IntPtr(unchecked((int)(
    NativeClientDddAcceleration.PreferredImageBase +
    NativeClientDddAcceleration.SpellDurationRva)));
var spellFtol2Address = new IntPtr(unchecked((int)(
    NativeClientDddAcceleration.PreferredImageBase +
    NativeClientDddAcceleration.Ftol2Rva)));
var spellGetTextAddress = new IntPtr(unchecked((int)(
    NativeClientDddAcceleration.PreferredImageBase +
    NativeClientDddAcceleration.TextRegionGetTextRva)));
var spellSetTextAddress = new IntPtr(unchecked((int)(
    NativeClientDddAcceleration.PreferredImageBase +
    NativeClientDddAcceleration.TextRegionSetTextRva)));
var spellKnownRelCalls = new HashSet<IntPtr>
{
    spellDurationAddress,
    spellFtol2Address,
    spellGetTextAddress,
    spellSetTextAddress,
};
var spellRelCalls = new List<IntPtr>();
var spellAbsCalls = new List<IntPtr>();
for (var i = 0; i + 5 < placedSpellWrapper.Length; i++)
{
    if (placedSpellWrapper[i] == 0xE8)
    {
        var target = NativeClientDddAcceleration.DecodeRelativeTarget(
            placedSpellWrapper,
            i,
            spellWrapperAddress);
        if (spellKnownRelCalls.Contains(target))
        {
            spellRelCalls.Add(target);
            i += 4;
        }

        continue;
    }

    if (placedSpellWrapper[i] == 0xFF && placedSpellWrapper[i + 1] == 0x15)
    {
        spellAbsCalls.Add(new IntPtr(unchecked((int)BinaryPrimitives.ReadUInt32LittleEndian(
            placedSpellWrapper.AsSpan(i + 2, sizeof(int))))));
        i += 5;
    }
}

Equal(4, spellRelCalls.Count, "SpellRegion wrapper relative-call count");
True(
    spellRelCalls.Contains(spellDurationAddress),
    "SpellRegion wrapper calls SpellDuration");
True(
    spellRelCalls.Contains(spellFtol2Address),
    "SpellRegion wrapper calls _ftol2");
Equal(
    2,
    spellRelCalls.Count(target => target == spellFtol2Address),
    "SpellRegion wrapper _ftol2 pair");
True(
    !spellRelCalls.Contains(spellGetTextAddress),
    "SpellRegion wrapper does not call GetText");
True(
    spellRelCalls.Contains(spellSetTextAddress),
    "SpellRegion wrapper calls SetText");
True(
    placedSpellWrapper.AsSpan().IndexOf(new byte[] { 0x83, 0xB9, 0x0C, 0x01, 0x00, 0x00, 0x00 }) >= 0,
    "SpellRegion wrapper compares duration lineCount");
True(
    placedSpellWrapper.AsSpan().IndexOf(new byte[] { 0x88, 0x47, 0x08 }) >= 0,
    "SpellRegion wrapper pokes duration glyph characters");
Equal(1, spellAbsCalls.Count, "SpellRegion wrapper sprintf IAT count");
Equal(
    new IntPtr(unchecked((int)(
        NativeClientDddAcceleration.PreferredImageBase +
        NativeClientDddAcceleration.SprintfIatRva))),
    spellAbsCalls[0],
    "SpellRegion wrapper sprintf IAT");

var adminSpellWrapper = NativeClientDddAcceleration.BuildRemoteCode(remoteBase, adminProfile);
var adminPlacedSpell = adminSpellWrapper[
    NativeClientDddAcceleration.SpellRegionWrapperOffset..
    (NativeClientDddAcceleration.SpellRegionWrapperOffset + spellWrapperLength)];
var adminSpellRelCalls = new List<IntPtr>();
for (var i = 0; i + 5 < adminPlacedSpell.Length; i++)
{
    if (adminPlacedSpell[i] == 0xE8)
    {
        adminSpellRelCalls.Add(
            NativeClientDddAcceleration.DecodeRelativeTarget(
                adminPlacedSpell,
                i,
                spellWrapperAddress));
        i += 4;
    }
}

True(
    !adminSpellRelCalls.Contains(new IntPtr(unchecked((int)(
        adminProfile.PreferredImageBase + adminProfile.SpellRegion.GetTextRva)))),
    "admin SpellRegion wrapper does not call GetText");
True(
    adminSpellRelCalls.Contains(new IntPtr(unchecked((int)(
        adminProfile.PreferredImageBase + adminProfile.SpellRegion.SetTextRva)))),
    "admin SpellRegion wrapper calls SetText");
True(
    !spellRelCalls.Contains(new IntPtr(unchecked((int)(
        adminProfile.PreferredImageBase + adminProfile.SpellRegion.GetTextRva)))),
    "public SpellRegion wrapper does not use admin GetText");

var trampolineEnd = trampoline + 6 + 5;
True(trampolineEnd <= NativeClientDddAcceleration.SpellRegionWrapperOffset,
    "trampoline/SpellRegion non-overlap");
True(
    NativeClientDddAcceleration.DownloadStatusWrapperOffset +
        NativeClientDddAcceleration.DownloadStatusDrainWrapperForTest(datDrainStateAddress).Length <=
    NativeClientDddAcceleration.RemoteCodeSize,
    "status-wrapper remote-block containment");
True(
    NativeClientDddAcceleration.SpellRegionWrapperOffset + spellWrapperLength <=
    NativeClientDddAcceleration.SetIntSignedWrapperOffset,
    "SpellRegion wrapper/SetInt non-overlap");
True(remoteCode[wrapperLength..trampoline].All(value => value == 0xCC),
    "wrapper/trampoline padding");
True(remoteCode[trampolineEnd..NativeClientDddAcceleration.SpellRegionWrapperOffset]
        .All(value => value == 0xCC),
    "trampoline/SpellRegion padding");
var statusEnd = NativeClientDddAcceleration.DownloadStatusWrapperOffset +
    NativeClientDddAcceleration.DownloadStatusDrainWrapperForTest(datDrainStateAddress).Length;
True(remoteCode[statusEnd..NativeClientDddAcceleration.RemoteCodeSize]
        .All(value => value == 0xCC),
    "status-wrapper tail padding");
True(remoteCode[
        (NativeClientDddAcceleration.SpellRegionWrapperOffset + spellWrapperLength)..
        NativeClientDddAcceleration.SetIntSignedWrapperOffset]
        .All(value => value == 0xCC),
    "SpellRegion/SetInt padding");

var useTimeAddress = new IntPtr(unchecked((int)(
    NativeClientDddAcceleration.PreferredImageBase + NativeClientDddAcceleration.UseTimeRva)));
var entryPatch = NativeClientDddAcceleration.BuildEntryPatch(useTimeAddress, remoteBase);
BytesEqual(Convert.FromHexString("E9FB25BF0090"), entryPatch, "UseTime entry detour");
Equal(remoteBase,
    NativeClientDddAcceleration.DecodeRelativeTarget(entryPatch, 0, useTimeAddress),
    "UseTime entry-detour target");

var downloadStatusTailAddress = new IntPtr(unchecked((int)(
    NativeClientDddAcceleration.PreferredImageBase +
    NativeClientDddAcceleration.DownloadStatusTailRva)));
var statusWrapperAddress =
    IntPtr.Add(remoteBase, NativeClientDddAcceleration.DownloadStatusWrapperOffset);
var statusPatch = NativeClientDddAcceleration.BuildDownloadStatusTailPatch(
    downloadStatusTailAddress,
    statusWrapperAddress);
BytesEqual(
    Convert.FromHexString("E92737BF00909090909090909090"),
    statusPatch,
    "download-status tail detour");
Equal(statusWrapperAddress,
    NativeClientDddAcceleration.DecodeRelativeTarget(
        statusPatch,
        0,
        downloadStatusTailAddress),
    "download-status tail-detour target");

var spellRegionAddress = new IntPtr(unchecked((int)(
    NativeClientDddAcceleration.PreferredImageBase +
    NativeClientDddAcceleration.SpellRegionUpdateRva)));
var spellRegionPatch = NativeClientDddAcceleration.BuildEntryPatch(
    spellRegionAddress,
    spellWrapperAddress);
Equal(6, spellRegionPatch.Length, "SpellRegion entry detour length");
Equal((byte)0xE9, spellRegionPatch[0], "SpellRegion entry JMP");
Equal((byte)0x90, spellRegionPatch[5], "SpellRegion entry NOP");
Equal(spellWrapperAddress,
    NativeClientDddAcceleration.DecodeRelativeTarget(
        spellRegionPatch,
        0,
        spellRegionAddress),
    "SpellRegion entry-detour target");

// Check the largest normal x86 user-mode allocation neighborhood too; every
// absolute rel32 edge must still decode to the intended target.
var highRemoteBase = new IntPtr(0x7000_0000);
var highRemoteCode = NativeClientDddAcceleration.BuildRemoteCode(highRemoteBase);
var highOriginalCall =
    NativeClientDddAcceleration.UseTimeOriginalCallOffsetForTest(highRemoteBase);
Equal(
    IntPtr.Add(highRemoteBase, NativeClientDddAcceleration.UseTimeTrampolineOffset),
    NativeClientDddAcceleration.DecodeRelativeTarget(
        highRemoteCode,
        highOriginalCall,
        highRemoteBase),
    "high-address wrapper call");
Equal(
    new IntPtr(unchecked((int)(NativeClientDddAcceleration.PreferredImageBase +
                               NativeClientDddAcceleration.UseTimeRva + 6))),
    NativeClientDddAcceleration.DecodeRelativeTarget(
        highRemoteCode,
        NativeClientDddAcceleration.UseTimeTrampolineOffset + 6,
        highRemoteBase),
    "high-address trampoline continuation");
var highStatusWrapper =
    IntPtr.Add(highRemoteBase, NativeClientDddAcceleration.DownloadStatusWrapperOffset);
var highStatusPatch = NativeClientDddAcceleration.BuildDownloadStatusTailPatch(
    downloadStatusTailAddress,
    highStatusWrapper);
Equal(highStatusWrapper,
    NativeClientDddAcceleration.DecodeRelativeTarget(
        highStatusPatch,
        0,
        downloadStatusTailAddress),
    "high-address download-status detour");
var highSpellWrapper =
    IntPtr.Add(highRemoteBase, NativeClientDddAcceleration.SpellRegionWrapperOffset);
var highSpellPatch = NativeClientDddAcceleration.BuildEntryPatch(
    spellRegionAddress,
    highSpellWrapper);
Equal(highSpellWrapper,
    NativeClientDddAcceleration.DecodeRelativeTarget(
        highSpellPatch,
        0,
        spellRegionAddress),
    "high-address SpellRegion detour");
var highSpellPlaced = highRemoteCode[
    NativeClientDddAcceleration.SpellRegionWrapperOffset..
    (NativeClientDddAcceleration.SpellRegionWrapperOffset + spellWrapperLength)];
True(
    Enumerable.Range(0, highSpellPlaced.Length - 4).Any(index =>
    {
        if (highSpellPlaced[index] != 0xE8)
        {
            return false;
        }

        try
        {
            return NativeClientDddAcceleration.DecodeRelativeTarget(
                highSpellPlaced,
                index,
                highSpellWrapper) == spellSetTextAddress;
        }
        catch (OverflowException)
        {
            return false;
        }
    }),
    "high-address SpellRegion SetText call");

var setIntSignedSignature = NativeClientDddAcceleration.SetIntSignedSignatureForTest();
Equal(32, setIntSignedSignature.Length, "signed SetInt signature length");
BytesEqual(
    Convert.FromHexString(
        "8B44240483EC1456508BF18D4C24086840A95E0051FF1528935E0083C40C8BCE"),
    setIntSignedSignature,
    "public signed TextRegion::SetInt signature");
BytesEqual(
    Convert.FromHexString("8B44240483EC1456"),
    NativeClientDddAcceleration.OriginalSetIntPrologueForTest(),
    "public SetInt stolen prologue");
setIntSignedSignature[0] = 0;
Equal((byte)0x8B, NativeClientDddAcceleration.SetIntSignedSignatureForTest()[0],
    "signed SetInt signature clone");
BytesEqual(
    Convert.FromHexString(
        "8B44240483EC1456508BF18D4C240868ECC75E0051FF1528935E0083C40C8BCE"),
    NativeClientDddAcceleration.SetIntUnsignedSignatureForTest(),
    "public unsigned TextRegion::SetInt signature");
BytesEqual(
    Convert.FromHexString(
        "8B44240483EC1456508BF18D4C240868F019630051FF15F403630083C40C8BCE"),
    adminProfile.XpLabel.ExpectedSetIntSignedSignature,
    "admin signed TextRegion::SetInt signature");
BytesEqual(
    Convert.FromHexString(
        "8B44240483EC1456508BF18D4C2408684042630051FF15F403630083C40C8BCE"),
    adminProfile.XpLabel.ExpectedSetIntUnsignedSignature,
    "admin unsigned TextRegion::SetInt signature");
Equal(
    NativeClientDddAcceleration.TextRegionSetIntSignedRva,
    publicProfile.XpLabel.SetIntSignedRva,
    "public signed SetInt RVA");
Equal(
    NativeClientDddAcceleration.AdminTextRegionSetIntSignedRva,
    adminProfile.XpLabel.SetIntSignedRva,
    "admin signed SetInt RVA");
Equal(
    NativeClientDddAcceleration.TextRegionSetIntUnsignedRva,
    publicProfile.XpLabel.SetIntUnsignedRva,
    "public unsigned SetInt RVA");
Equal(
    NativeClientDddAcceleration.AdminTextRegionSetIntUnsignedRva,
    adminProfile.XpLabel.SetIntUnsignedRva,
    "admin unsigned SetInt RVA");
Equal(
    NativeClientDddAcceleration.StatRegionSetIntRva,
    publicProfile.XpLabel.StatRegionSetIntRva,
    "public StatRegion::SetInt RVA");
Equal(
    NativeClientDddAcceleration.AdminStatRegionSetIntRva,
    adminProfile.XpLabel.StatRegionSetIntRva,
    "admin StatRegion::SetInt RVA");
BytesEqual(
    Convert.FromHexString(
        "51A168CC7E005355568944240C5783C004508BF1FF15E0915E008B44241883C0"),
    NativeClientDddAcceleration.StatRegionSignatureForTest(),
    "public StatRegion::SetInt signature");
BytesEqual(
    Convert.FromHexString(
        "51A1709393005355568944240C5783C004508BF1FF15240263008B44241883C0"),
    adminProfile.XpLabel.ExpectedStatRegionSignature,
    "admin StatRegion::SetInt signature");
Equal(
    NativeClientDddAcceleration.InfoBoxSetAvailableRva,
    publicProfile.XpLabel.InfoBoxSetAvailableRva,
    "public InfoBox::SetAvailable RVA");
Equal(
    NativeClientDddAcceleration.AdminInfoBoxSetAvailableRva,
    adminProfile.XpLabel.InfoBoxSetAvailableRva,
    "admin InfoBox::SetAvailable RVA");
Equal(
    NativeClientDddAcceleration.InfoBoxSetParentTailRva,
    publicProfile.XpLabel.InfoBoxSetParentTailRva,
    "public InfoBox SetParent tail RVA");
Equal(
    NativeClientDddAcceleration.AdminInfoBoxSetParentTailRva,
    adminProfile.XpLabel.InfoBoxSetParentTailRva,
    "admin InfoBox SetParent tail RVA");
BytesEqual(
    Convert.FromHexString(
        "518B442408568BF13B86B8000000578986BC000000720E8B0D14D368008B8930"),
    NativeClientDddAcceleration.InfoBoxSignatureForTest(),
    "public InfoBox::SetAvailable signature");
BytesEqual(
    Convert.FromHexString(
        "518B442408568BF13B86B8000000578986BC000000720E8B0DA4927D008B8930"),
    adminProfile.XpLabel.ExpectedInfoBoxSignature,
    "admin InfoBox::SetAvailable signature");
BytesEqual(
    Convert.FromHexString("518B442408"),
    NativeClientDddAcceleration.OriginalInfoBoxPrologueForTest(),
    "InfoBox stolen prologue");
Equal(
    NativeClientDddAcceleration.AllegPanelSetXpChangeRva,
    publicProfile.XpLabel.AllegPanelSetXpChangeRva,
    "public AllegPanel::SetXPChange RVA");
Equal(
    NativeClientDddAcceleration.AdminAllegPanelSetXpChangeRva,
    adminProfile.XpLabel.AllegPanelSetXpChangeRva,
    "admin AllegPanel::SetXPChange RVA");
BytesEqual(
    Convert.FromHexString(
        "83EC0C5355568BF18B0657FF50348B2D1CD368008B4C24248B5424208BF833C0"),
    publicProfile.XpLabel.ExpectedAllegPanelSignature,
    "public AllegPanel::SetXPChange signature");
BytesEqual(
    Convert.FromHexString(
        "83EC0C5355568BF18B0657FF50348B2DAC927D008B4C24248B5424208BF833C0"),
    adminProfile.XpLabel.ExpectedAllegPanelSignature,
    "admin AllegPanel::SetXPChange signature");

static bool WrapperJumpsTo(byte[] wrapper, IntPtr wrapperAddress, IntPtr target)
{
    for (var i = 0; i + 5 <= wrapper.Length; i++)
    {
        if (wrapper[i] != 0xE9)
        {
            continue;
        }

        if (NativeClientDddAcceleration.DecodeRelativeTarget(wrapper, i, wrapperAddress) == target)
        {
            return true;
        }

        i += 4;
    }

    return false;
}

static bool WrapperCalls(byte[] wrapper, IntPtr wrapperAddress, IntPtr target)
{
    for (var i = 0; i + 5 <= wrapper.Length; i++)
    {
        if (wrapper[i] != 0xE8)
        {
            continue;
        }

        if (NativeClientDddAcceleration.DecodeRelativeTarget(wrapper, i, wrapperAddress) == target)
        {
            return true;
        }

        i += 4;
    }

    return false;
}

var setIntSignedWrapper = NativeClientDddAcceleration.SetIntSignedWrapperForTest(remoteBase);
True(
    NativeClientDddAcceleration.SetIntSignedWrapperOffset + setIntSignedWrapper.Length <=
    NativeClientDddAcceleration.SetIntSignedTrampolineOffset,
    "signed SetInt wrapper/trampoline non-overlap");
BytesEqual(
    setIntSignedWrapper,
    remoteCode[
        NativeClientDddAcceleration.SetIntSignedWrapperOffset..
        (NativeClientDddAcceleration.SetIntSignedWrapperOffset + setIntSignedWrapper.Length)],
    "signed SetInt wrapper placement");
setIntSignedWrapper[0] = 0;
Equal((byte)0x55,
    NativeClientDddAcceleration.SetIntSignedWrapperForTest(remoteBase)[0],
    "signed SetInt wrapper clone");

var setIntSignedWrapperAddress =
    IntPtr.Add(remoteBase, NativeClientDddAcceleration.SetIntSignedWrapperOffset);
var setIntSignedTrampolineAddress =
    IntPtr.Add(remoteBase, NativeClientDddAcceleration.SetIntSignedTrampolineOffset);
var placedSetIntSigned = remoteCode[
    NativeClientDddAcceleration.SetIntSignedWrapperOffset..
    (NativeClientDddAcceleration.SetIntSignedWrapperOffset + setIntSignedWrapper.Length)];
var getTextAddress = new IntPtr(unchecked((int)(
    NativeClientDddAcceleration.PreferredImageBase +
    NativeClientDddAcceleration.TextRegionGetTextRva)));
True(!WrapperCalls(placedSetIntSigned, setIntSignedWrapperAddress, getTextAddress),
    "signed SetInt wrapper does not call GetText");
True(
    WrapperJumpsTo(placedSetIntSigned, setIntSignedWrapperAddress, setIntSignedTrampolineAddress),
    "signed SetInt wrapper falls through to trampoline");
True(
    placedSetIntSigned.AsSpan().IndexOf(new byte[] { 0x8B, 0xCE, 0x5B, 0x5F, 0x5E, 0x5D, 0xE9 }) >= 0,
    "signed SetInt fallthrough restores ecx before the trampoline");
True(
    placedSetIntSigned.AsSpan().IndexOf(new byte[] { 0xF7, 0xD8 }) >= 0,
    "signed SetInt wrapper negates negative values");

var setIntSignedAddress = new IntPtr(unchecked((int)(
    NativeClientDddAcceleration.PreferredImageBase +
    NativeClientDddAcceleration.TextRegionSetIntSignedRva)));
var setIntSignedPatch = NativeClientDddAcceleration.BuildStolenDetourPatch(
    setIntSignedAddress,
    setIntSignedWrapperAddress);
Equal(8, setIntSignedPatch.Length, "signed SetInt entry detour length");
Equal((byte)0xE9, setIntSignedPatch[0], "signed SetInt entry JMP");
Equal((byte)0x90, setIntSignedPatch[5], "signed SetInt entry NOP");
Equal(setIntSignedWrapperAddress,
    NativeClientDddAcceleration.DecodeRelativeTarget(
        setIntSignedPatch, 0, setIntSignedAddress),
    "signed SetInt entry-detour target");

var placedSetIntSignedTrampoline = remoteCode[
    NativeClientDddAcceleration.SetIntSignedTrampolineOffset..
    (NativeClientDddAcceleration.SetIntSignedTrampolineOffset + 13)];
BytesEqual(
    Convert.FromHexString("8B44240483EC1456"),
    placedSetIntSignedTrampoline[..8],
    "signed SetInt trampoline stolen prologue");
Equal((byte)0xE9, placedSetIntSignedTrampoline[8], "signed SetInt trampoline continuation JMP");
Equal(
    IntPtr.Add(setIntSignedAddress, NativeClientDddAcceleration.StolenDetourLength),
    NativeClientDddAcceleration.DecodeRelativeTarget(
        placedSetIntSignedTrampoline,
        8,
        setIntSignedTrampolineAddress),
    "signed SetInt trampoline continues at SetInt+8");

var setIntUnsignedWrapper = NativeClientDddAcceleration.SetIntUnsignedWrapperForTest(remoteBase);
var setIntUnsignedWrapperAddress =
    IntPtr.Add(remoteBase, NativeClientDddAcceleration.SetIntUnsignedWrapperOffset);
var setIntUnsignedTrampolineAddress =
    IntPtr.Add(remoteBase, NativeClientDddAcceleration.SetIntUnsignedTrampolineOffset);
BytesEqual(
    setIntUnsignedWrapper,
    remoteCode[
        NativeClientDddAcceleration.SetIntUnsignedWrapperOffset..
        (NativeClientDddAcceleration.SetIntUnsignedWrapperOffset + setIntUnsignedWrapper.Length)],
    "unsigned SetInt wrapper placement");
True(
    WrapperJumpsTo(
        remoteCode[
            NativeClientDddAcceleration.SetIntUnsignedWrapperOffset..
            (NativeClientDddAcceleration.SetIntUnsignedWrapperOffset + setIntUnsignedWrapper.Length)],
        setIntUnsignedWrapperAddress,
        setIntUnsignedTrampolineAddress),
    "unsigned SetInt wrapper falls through to trampoline");
True(
    remoteCode[
        NativeClientDddAcceleration.SetIntUnsignedWrapperOffset..
        (NativeClientDddAcceleration.SetIntUnsignedWrapperOffset + setIntUnsignedWrapper.Length)]
        .AsSpan()
        .IndexOf(new byte[] { 0xF7, 0xD8 }) < 0,
    "unsigned SetInt wrapper does not negate");

var setIntUnsignedAddress = new IntPtr(unchecked((int)(
    NativeClientDddAcceleration.PreferredImageBase +
    NativeClientDddAcceleration.TextRegionSetIntUnsignedRva)));
Equal(
    IntPtr.Add(setIntUnsignedAddress, NativeClientDddAcceleration.StolenDetourLength),
    NativeClientDddAcceleration.DecodeRelativeTarget(
        remoteCode,
        NativeClientDddAcceleration.SetIntUnsignedTrampolineOffset +
            NativeClientDddAcceleration.StolenDetourLength,
        remoteBase),
    "unsigned SetInt trampoline continues at SetInt+8");

var statRegionWrapper = NativeClientDddAcceleration.StatRegionWrapperForTest(remoteBase);
var statRegionWrapperAddress =
    IntPtr.Add(remoteBase, NativeClientDddAcceleration.StatRegionWrapperOffset);
var statRegionTrampolineAddress =
    IntPtr.Add(remoteBase, NativeClientDddAcceleration.StatRegionTrampolineOffset);
BytesEqual(
    statRegionWrapper,
    remoteCode[
        NativeClientDddAcceleration.StatRegionWrapperOffset..
        (NativeClientDddAcceleration.StatRegionWrapperOffset + statRegionWrapper.Length)],
    "StatRegion wrapper placement");
True(
    WrapperJumpsTo(statRegionWrapper, statRegionWrapperAddress, statRegionTrampolineAddress),
    "StatRegion wrapper falls through to trampoline");
True(
    statRegionWrapper.AsSpan().IndexOf(new byte[] { 0x83, 0x7C, 0x24, 0x04, 0x15 }) >= 0,
    "StatRegion wrapper inspects quality 0x15");
True(
    statRegionWrapper.AsSpan().IndexOf(new byte[] { 0xC2, 0x08, 0x00 }) >= 0,
    "StatRegion skip returns 8");

var statRegionAddress = new IntPtr(unchecked((int)(
    NativeClientDddAcceleration.PreferredImageBase +
    NativeClientDddAcceleration.StatRegionSetIntRva)));
Equal(
    IntPtr.Add(statRegionAddress, NativeClientDddAcceleration.StolenDetourLength),
    NativeClientDddAcceleration.DecodeRelativeTarget(
        remoteCode,
        NativeClientDddAcceleration.StatRegionTrampolineOffset +
            NativeClientDddAcceleration.StolenDetourLength,
        remoteBase),
    "StatRegion trampoline continues at SetInt+8");
BytesEqual(
    publicProfile.XpLabel.OriginalStatRegionPrologue,
    remoteCode[
        NativeClientDddAcceleration.StatRegionTrampolineOffset..
        (NativeClientDddAcceleration.StatRegionTrampolineOffset + 8)],
    "StatRegion trampoline copies the A1 absolute prologue");

var infoBoxWrapper = NativeClientDddAcceleration.InfoBoxWrapperForTest(remoteBase);
var infoBoxWrapperAddress =
    IntPtr.Add(remoteBase, NativeClientDddAcceleration.InfoBoxWrapperOffset);
var infoBoxTrampolineAddress =
    IntPtr.Add(remoteBase, NativeClientDddAcceleration.InfoBoxTrampolineOffset);
var infoBoxSetParentTail = new IntPtr(unchecked((int)(
    NativeClientDddAcceleration.PreferredImageBase +
    NativeClientDddAcceleration.InfoBoxSetParentTailRva)));
BytesEqual(
    infoBoxWrapper,
    remoteCode[
        NativeClientDddAcceleration.InfoBoxWrapperOffset..
        (NativeClientDddAcceleration.InfoBoxWrapperOffset + infoBoxWrapper.Length)],
    "InfoBox wrapper placement");
True(
    WrapperJumpsTo(infoBoxWrapper, infoBoxWrapperAddress, infoBoxTrampolineAddress),
    "InfoBox wrapper falls through to trampoline");
True(
    WrapperJumpsTo(infoBoxWrapper, infoBoxWrapperAddress, infoBoxSetParentTail),
    "InfoBox equal-value skip jumps to SetParent tail");

var infoBoxAddress = new IntPtr(unchecked((int)(
    NativeClientDddAcceleration.PreferredImageBase +
    NativeClientDddAcceleration.InfoBoxSetAvailableRva)));
var infoBoxPatch = NativeClientDddAcceleration.BuildNearJumpPatch(
    infoBoxAddress,
    infoBoxWrapperAddress);
Equal(5, infoBoxPatch.Length, "InfoBox entry detour length");
Equal((byte)0xE9, infoBoxPatch[0], "InfoBox entry JMP");
Equal(infoBoxWrapperAddress,
    NativeClientDddAcceleration.DecodeRelativeTarget(infoBoxPatch, 0, infoBoxAddress),
    "InfoBox entry-detour target");
Equal(
    IntPtr.Add(infoBoxAddress, NativeClientDddAcceleration.InfoBoxStolenLength),
    NativeClientDddAcceleration.DecodeRelativeTarget(
        remoteCode,
        NativeClientDddAcceleration.InfoBoxTrampolineOffset +
            NativeClientDddAcceleration.InfoBoxStolenLength,
        remoteBase),
    "InfoBox trampoline continues at SetAvailable+5");

var adminInfoBoxWrapper = NativeClientDddAcceleration.BuildRemoteCode(remoteBase, adminProfile)[
    NativeClientDddAcceleration.InfoBoxWrapperOffset..];
var adminInfoBoxPlaced = adminInfoBoxWrapper[
    ..NativeClientDddAcceleration.InfoBoxWrapperForTest(remoteBase).Length];
True(
    WrapperJumpsTo(
        adminInfoBoxPlaced,
        infoBoxWrapperAddress,
        new IntPtr(unchecked((int)(
            adminProfile.PreferredImageBase +
            adminProfile.XpLabel.InfoBoxSetParentTailRva)))),
    "admin InfoBox skip jumps to the admin SetParent tail");

var allegPanelWrapper = NativeClientDddAcceleration.AllegPanelWrapperForTest(remoteBase);
True(
    NativeClientDddAcceleration.AllegPanelWrapperOffset + allegPanelWrapper.Length <=
    NativeClientDddAcceleration.AllegPanelTrampolineOffset,
    "AllegPanel wrapper/trampoline non-overlap");
BytesEqual(
    allegPanelWrapper,
    remoteCode[
        NativeClientDddAcceleration.AllegPanelWrapperOffset..
        (NativeClientDddAcceleration.AllegPanelWrapperOffset + allegPanelWrapper.Length)],
    "AllegPanel wrapper placement");

var allegPanelAddress = new IntPtr(unchecked((int)(
    NativeClientDddAcceleration.PreferredImageBase +
    NativeClientDddAcceleration.AllegPanelSetXpChangeRva)));
var allegPanelWrapperAddress =
    IntPtr.Add(remoteBase, NativeClientDddAcceleration.AllegPanelWrapperOffset);
var allegPanelTrampolineAddress =
    IntPtr.Add(remoteBase, NativeClientDddAcceleration.AllegPanelTrampolineOffset);
var allegPanelPatch = NativeClientDddAcceleration.BuildStolenDetourPatch(
    allegPanelAddress,
    allegPanelWrapperAddress);
Equal(allegPanelWrapperAddress,
    NativeClientDddAcceleration.DecodeRelativeTarget(
        allegPanelPatch,
        0,
        allegPanelAddress),
    "AllegPanel entry-detour target");
Equal(
    IntPtr.Add(allegPanelAddress, NativeClientDddAcceleration.StolenDetourLength),
    NativeClientDddAcceleration.DecodeRelativeTarget(
        remoteCode,
        NativeClientDddAcceleration.AllegPanelTrampolineOffset +
            NativeClientDddAcceleration.OriginalAllegPanelPrologueForTest().Length,
        remoteBase),
    "AllegPanel trampoline continuation");

var highSetIntWrapper =
    IntPtr.Add(highRemoteBase, NativeClientDddAcceleration.SetIntSignedWrapperOffset);
var highSetIntPatch = NativeClientDddAcceleration.BuildStolenDetourPatch(
    setIntSignedAddress,
    highSetIntWrapper);
Equal(highSetIntWrapper,
    NativeClientDddAcceleration.DecodeRelativeTarget(
        highSetIntPatch,
        0,
        setIntSignedAddress),
    "high-address signed SetInt detour");
var highSetIntPlaced = highRemoteCode[
    NativeClientDddAcceleration.SetIntSignedWrapperOffset..
    (NativeClientDddAcceleration.SetIntSignedWrapperOffset +
        NativeClientDddAcceleration.SetIntSignedWrapperForTest(highRemoteBase).Length)];
True(
    WrapperJumpsTo(
        highSetIntPlaced,
        highSetIntWrapper,
        IntPtr.Add(highRemoteBase, NativeClientDddAcceleration.SetIntSignedTrampolineOffset)),
    "high-address signed SetInt trampoline jump");
True(!WrapperCalls(highSetIntPlaced, highSetIntWrapper, getTextAddress),
    "high-address signed SetInt does not call GetText");

var highInfoBoxWrapper =
    IntPtr.Add(highRemoteBase, NativeClientDddAcceleration.InfoBoxWrapperOffset);
var highInfoBoxPlaced = highRemoteCode[
    NativeClientDddAcceleration.InfoBoxWrapperOffset..
    (NativeClientDddAcceleration.InfoBoxWrapperOffset +
        NativeClientDddAcceleration.InfoBoxWrapperForTest(highRemoteBase).Length)];
True(
    WrapperJumpsTo(highInfoBoxPlaced, highInfoBoxWrapper, infoBoxSetParentTail),
    "high-address InfoBox skip still reaches SetParent tail");

var examineBlockBase = 0x00420000u;
var examineBlock = new byte[0x240];
new byte[]
{
    0x8B, 0x44, 0x24, 0x04, 0x48, 0x83, 0xF8, 0x4C, 0x0F, 0x87,
    0x00, 0x00, 0x00, 0x00, 0x90, 0x90, 0x90,
}.CopyTo(examineBlock, 0);
const int examineSwitchOffset = 0x20;
var examineSwitch = examineBlockBase + examineSwitchOffset;
var examineTable = examineBlockBase + 0x100;
var examineCase = examineBlockBase + 0x80;
new byte[]
{
    0x8B, 0x44, 0x24, 0x04, 0x48, 0x83, 0xF8, 0x4C, 0x0F, 0x87,
    0x00, 0x00, 0x00, 0x00, 0xFF, 0x24, 0x85,
}.CopyTo(examineBlock, examineSwitchOffset);
BinaryPrimitives.WriteUInt32LittleEndian(
    examineBlock.AsSpan(examineSwitchOffset + 17, 4),
    examineTable);
new byte[] { 0xB9, 0x11, 0x22, 0x33, 0x44, 0xE9, 0x00, 0x00, 0x00, 0x00 }
    .CopyTo(examineBlock, 0x60);
new byte[] { 0xB9, 0x11, 0x22, 0x33, 0x44, 0xEB, 0x05, 0xB9, 0x00, 0x00, 0x00, 0x00, 0x8B, 0xC1 }
    .CopyTo(examineBlock, 0x80);
BinaryPrimitives.WriteUInt32LittleEndian(examineBlock.AsSpan(0x100, 4), examineBlockBase + 0x60);
BinaryPrimitives.WriteUInt32LittleEndian(
    examineBlock.AsSpan(0x100 + (76 * 4), 4),
    examineCase);

byte[]? ReadExamineImage(byte[] image, uint imageBase, uint address, int length)
{
    if (length <= 0 || length > image.Length || address < imageBase)
    {
        return null;
    }

    var offset = address - imageBase;
    if (offset > (uint)(image.Length - length))
    {
        return null;
    }

    return image[(int)offset..((int)offset + length)];
}

True(
    NativeClientDddAcceleration.TryLocateExamineNameSiteForTest(
        [(examineBlockBase, examineBlock)],
        (address, length) => ReadExamineImage(examineBlock, examineBlockBase, address, length),
        out var examineSite,
        out var examineDetail),
    "synthetic examine-name site locates");
Equal(string.Empty, examineDetail, "synthetic examine-name locate detail");
Equal(examineSwitch, examineSite.SwitchAddress, "synthetic examine-name switch");
Equal(examineCase + 12, examineSite.EpilogueAddress, "synthetic examine-name epilogue");

var brokenCase = (byte[])examineBlock.Clone();
brokenCase[0x85] = 0x06;
True(
    !NativeClientDddAcceleration.TryLocateExamineNameSiteForTest(
        [(examineBlockBase, brokenCase)],
        (address, length) => ReadExamineImage(brokenCase, examineBlockBase, address, length),
        out _,
        out var brokenCaseDetail),
    "type 77 case without jmp short +5 is skipped");
True(
    brokenCaseDetail.Contains("jmp short +5", StringComparison.Ordinal),
    "type 77 mismatch is logged in the skip detail");

True(
    !NativeClientDddAcceleration.TryLocateExamineNameSiteForTest(
        [(examineBlockBase, examineBlock), (examineBlockBase + 0x1000, examineBlock)],
        (address, length) => ReadExamineImage(examineBlock, examineBlockBase, address, length),
        out _,
        out var duplicateExamineDetail),
    "two examine-name signatures are skipped");
True(
    duplicateExamineDetail.Contains("matched 2 times", StringComparison.Ordinal),
    "duplicate examine-name signature is logged");

True(
    !NativeClientDddAcceleration.TryLocateExamineNameSiteForTest(
        [(examineBlockBase, examineBlock)],
        (_, _) => null,
        out _,
        out var unreadableTableDetail),
    "unreadable examine-name jump table is skipped");
True(
    unreadableTableDetail.Contains("not readable", StringComparison.Ordinal),
    "unreadable jump table is logged");

True(
    !NativeClientDddAcceleration.TryLocateExamineNameSiteForTest(
        [],
        (_, _) => null,
        out _,
        out var missingExamineDetail),
    "missing examine-name signature is skipped");
True(
    missingExamineDetail.Contains("not found", StringComparison.Ordinal),
    "missing examine-name signature is logged");

var examineCaveAddress = new IntPtr(0x01000000);
var examineSwitchAddress = new IntPtr(unchecked((int)examineSite.SwitchAddress));
var examineEpilogueAddress = new IntPtr(unchecked((int)examineSite.EpilogueAddress));
var examineCave = NativeClientDddAcceleration.BuildExamineNameCave(
    examineCaveAddress,
    examineSwitchAddress,
    examineEpilogueAddress);
Equal(
    NativeClientDddAcceleration.ExamineNameCaveCodeLength + "Dachshund\0"u8.Length,
    examineCave.Length,
    "examine-name cave size");
BytesEqual(
    [0x8B, 0x44, 0x24, 0x04, 0x83, 0xF8, 102, 0x74, 0x06, 0x48],
    examineCave[..10],
    "examine-name cave type check");
Equal(
    new IntPtr(unchecked((int)(examineSite.SwitchAddress +
        NativeClientDddAcceleration.ExamineNameStolenLength))),
    NativeClientDddAcceleration.DecodeRelativeTarget(examineCave, 10, examineCaveAddress),
    "examine-name cave returns to cmp eax, 76");
Equal((byte)0xB9, examineCave[15], "examine-name cave loads the string");
Equal(
    (uint)(examineCaveAddress.ToInt64() + NativeClientDddAcceleration.ExamineNameCaveCodeLength),
    BinaryPrimitives.ReadUInt32LittleEndian(examineCave.AsSpan(16, 4)),
    "examine-name string address");
Equal(
    examineEpilogueAddress,
    NativeClientDddAcceleration.DecodeRelativeTarget(examineCave, 20, examineCaveAddress),
    "examine-name cave jumps to the shared epilogue");
BytesEqual("Dachshund\0"u8.ToArray(), examineCave[25..], "examine-name remote string");
var examineDetour = NativeClientDddAcceleration.BuildExamineNameDetour(
    examineSwitchAddress,
    examineCaveAddress);
Equal(
    NativeClientDddAcceleration.ExamineNameStolenLength,
    examineDetour.Length,
    "examine-name detour width");
Equal(
    examineCaveAddress,
    NativeClientDddAcceleration.DecodeRelativeTarget(examineDetour, 0, examineSwitchAddress),
    "examine-name detour target");
var patchedSwitch = examineBlock.AsSpan(examineSwitchOffset, 21).ToArray();
examineDetour.CopyTo(patchedSwitch, 0);
BytesEqual(
    [0x83, 0xF8, 0x4C, 0x0F, 0x87],
    patchedSwitch[5..10],
    "types 1 through 77 still enter cmp eax, 76");

foreach (var knownClient in new (string Path, uint Switch, uint Epilogue)[]
{
    (@"C:\asheronscalldm\client.exe", 0x00582620, 0x005828FC),
    (@"C:\asheronscalldm\admin\client.exe", 0x005C30A0, 0x005C337C),
})
{
    if (!File.Exists(knownClient.Path))
    {
        Console.WriteLine($"SKIP: examine-name client image not present at {knownClient.Path}");
        continue;
    }

    var clientImage = File.ReadAllBytes(knownClient.Path);
    True(
        NativeClientDddAcceleration.TryLocateExamineNameSiteInFileForTest(
            clientImage,
            out var clientSite,
            out var clientDetail),
        $"examine-name site in {knownClient.Path}");
    Equal(string.Empty, clientDetail, $"examine-name detail for {knownClient.Path}");
    Equal(knownClient.Switch, clientSite.SwitchAddress, $"examine-name switch in {knownClient.Path}");
    Equal(
        knownClient.Epilogue,
        clientSite.EpilogueAddress,
        $"examine-name epilogue in {knownClient.Path}");
    var epilogueRva = (int)(clientSite.EpilogueAddress - NativeClientDddAcceleration.PreferredImageBase);
    BytesEqual(
        [0x8B, 0xC1],
        clientImage[epilogueRva..(epilogueRva + 2)],
        $"shared epilogue in {knownClient.Path}");
}

var emptyStartupOptions = LauncherStartupOptions.Parse([]);
True(emptyStartupOptions.GameInstallDirectory is null, "default UI install selection");
var startupTestDirectory = Path.Combine(
    Path.GetTempPath(),
    $"aetherium-startup-options-{Guid.NewGuid():N}");
var startupLinkDirectory = startupTestDirectory + "-link";
Directory.CreateDirectory(startupTestDirectory);
try
{
    foreach (var fileName in new[] { "client.exe", "portal.dat", "cell.dat" }
                 .Concat(GameInstallLayout.RequiredClientLibraries))
    {
        File.WriteAllBytes(Path.Combine(startupTestDirectory, fileName), [0x01]);
    }

    var missingRuntimePath = Path.Combine(startupTestDirectory, "msvcp70.dll");
    File.Delete(missingRuntimePath);
    if (!File.Exists(Path.Combine(Environment.SystemDirectory, "msvcp70.dll")))
    {
        var missingRuntimeRejected = false;
        try
        {
            _ = LauncherStartupOptions.Parse(
                ["--game-install", startupTestDirectory],
                _ => publicProfile);
        }
        catch (InvalidDataException error) when (error.Message.Contains("msvcp70.dll"))
        {
            missingRuntimeRejected = true;
        }

        True(missingRuntimeRejected, "game folder without the VC7 runtime is rejected by name");
        True(!GameInstallLayout.IsComplete(startupTestDirectory),
            "incomplete game folder is not offered by Browse");
    }

    File.WriteAllBytes(missingRuntimePath, [0x01]);
    Equal(
        startupTestDirectory,
        GameInstallLayout.FindCompleteInstallUnder(startupTestDirectory) ?? string.Empty,
        "complete game folder is accepted by Browse");

    var resolvedClientPath = string.Empty;
    var explicitStartupOptions = LauncherStartupOptions.Parse(
        ["--GAME-INSTALL", startupTestDirectory],
        clientPath =>
        {
            resolvedClientPath = clientPath;
            return publicProfile;
        });
    Equal(
        Path.GetFullPath(startupTestDirectory),
        explicitStartupOptions.GameInstallDirectory!,
        "explicit UI install selection");
    Equal(
        Path.Combine(Path.GetFullPath(startupTestDirectory), "client.exe"),
        resolvedClientPath,
        "explicit UI exact-profile validator path");
    True(ReferenceEquals(publicProfile, explicitStartupOptions.ClientProfile),
        "explicit UI resolved profile retention");

    var unsupportedClientRejected = false;
    try
    {
        _ = LauncherStartupOptions.Parse(["--game-install", startupTestDirectory]);
    }
    catch (InvalidDataException)
    {
        unsupportedClientRejected = true;
    }

    True(unsupportedClientRejected, "unsupported explicit UI client rejection");

    File.WriteAllBytes(Path.Combine(startupTestDirectory, "cell.dat"), []);
    var emptyDatRejected = false;
    try
    {
        _ = LauncherStartupOptions.Parse(
            ["--game-install", startupTestDirectory],
            _ => publicProfile);
    }
    catch (InvalidDataException)
    {
        emptyDatRejected = true;
    }

    True(emptyDatRejected, "empty explicit UI DAT rejection");
    File.WriteAllBytes(Path.Combine(startupTestDirectory, "cell.dat"), [0x01]);

    var legacyWorkspace = Path.Combine(startupTestDirectory, "multiclient");
    Directory.CreateDirectory(legacyWorkspace);
    var legacyMarker = Path.Combine(legacyWorkspace, "must-remain.bin");
    File.WriteAllBytes(legacyMarker, [0xA5]);
    var failedStartRejectedBeforeCleanup = false;
    try
    {
        _ = ClientLauncher.Start(
            new LaunchConfig
            {
                InstallPath = startupTestDirectory,
                TicketKey = "profile-validation-test",
            },
            prepareGraphics: false);
    }
    catch (InvalidDataException)
    {
        failedStartRejectedBeforeCleanup = true;
    }

    True(failedStartRejectedBeforeCleanup, "unsupported launch rejected before side effects");
    True(File.Exists(legacyMarker), "unsupported launch preserved legacy multiclient marker");
    ProveAccountSlots();
    ProveClientDatWorkspaces();
    ProveSharedDatLaunchGate();

    foreach (var disallowedPath in new[]
             {
                 @"\\server\share\Aetherium",
                 @"\\?\C:\Aetherium",
                 @"\??\C:\Aetherium",
             })
    {
        var disallowedRootRejected = false;
        try
        {
            _ = LauncherStartupOptions.Parse(
                ["--game-install", disallowedPath],
                _ => publicProfile);
        }
        catch (ArgumentException)
        {
            disallowedRootRejected = true;
        }

        True(disallowedRootRejected, $"UNC/device UI path rejection: {disallowedPath}");
    }

    foreach (var label in new[] { "install root", "required DAT" })
    {
        var reparseAttributesRejected = false;
        try
        {
            LauncherStartupOptions.EnsureNotReparsePointForTest(
                FileAttributes.ReparsePoint | FileAttributes.Archive,
                label);
        }
        catch (InvalidDataException)
        {
            reparseAttributesRejected = true;
        }

        True(reparseAttributesRejected, $"deterministic {label} reparse rejection");
    }

    var cellPath = Path.Combine(startupTestDirectory, "cell.dat");
    var cellTargetPath = Path.Combine(startupTestDirectory, "cell-target.dat");
    try
    {
        File.WriteAllBytes(cellTargetPath, [0x01]);
        File.Delete(cellPath);
        File.CreateSymbolicLink(cellPath, cellTargetPath);
        var reparseFileRejected = false;
        try
        {
            _ = LauncherStartupOptions.Parse(
                ["--game-install", startupTestDirectory],
                _ => publicProfile);
        }
        catch (InvalidDataException)
        {
            reparseFileRejected = true;
        }

        True(reparseFileRejected, "reparse DAT rejection");
    }
    catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or
                               PlatformNotSupportedException)
    {
        Console.WriteLine($"SKIP: file reparse test unavailable: {ex.Message}");
    }
    finally
    {
        if (File.Exists(cellPath))
        {
            File.Delete(cellPath);
        }

        if (File.Exists(cellTargetPath))
        {
            File.Delete(cellTargetPath);
        }

        File.WriteAllBytes(cellPath, [0x01]);
    }

    try
    {
        Directory.CreateSymbolicLink(startupLinkDirectory, startupTestDirectory);
        var reparseRootRejected = false;
        try
        {
            _ = LauncherStartupOptions.Parse(
                ["--game-install", startupLinkDirectory],
                _ => publicProfile);
        }
        catch (InvalidDataException)
        {
            reparseRootRejected = true;
        }

        True(reparseRootRejected, "reparse install-root rejection");
    }
    catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or
                               PlatformNotSupportedException)
    {
        Console.WriteLine($"SKIP: directory reparse test unavailable: {ex.Message}");
    }
}
finally
{
    if (Directory.Exists(startupLinkDirectory))
    {
        Directory.Delete(startupLinkDirectory);
    }

    Directory.Delete(startupTestDirectory, recursive: true);
}

var unknownUiArgumentRejected = false;
try
{
    _ = LauncherStartupOptions.Parse(["--unknown"]);
}
catch (ArgumentException)
{
    unknownUiArgumentRejected = true;
}

True(unknownUiArgumentRejected, "unknown UI argument rejection");

True(
    WineRuntime.IsWine || WineRuntime.LaunchDetail.Length == 0,
    "native Windows launch detail is empty");
True(
    !WineRuntime.IsWine || WineRuntime.LaunchDetail.Contains("Wine", StringComparison.Ordinal),
    "Wine launch detail names the compatibility layer");

Console.WriteLine(
    "PASS: A10 public/admin profiles, UI install override, known memory-editor identity matching, " +
    "exact client signatures, SpellRegion in-place duration-glyph hitch bypass, " +
    "rollback bytes, bounded high-water wrapper, worker-drain completion wrapper, " +
    "private DAT workspaces, shared-seed serialization, layouts, branches, and detours verified.");

if (args is ["--verify-game-install", var gameInstallDirectory])
{
    var options = LauncherStartupOptions.Parse(
        ["--game-install", gameInstallDirectory]);
    Console.WriteLine(
        $"PASS: verified physical game install {options.GameInstallDirectory} as " +
        $"{options.ClientProfile?.Id}.");
}

if (args is ["--scan-active"])
{
    var timings = new List<long>();
    for (var pass = 0; pass < 3; pass++)
    {
        var started = Stopwatch.StartNew();
        ClientAntiTamper.EnsureNoKnownMemoryEditorRunning();
        started.Stop();
        timings.Add(started.ElapsedMilliseconds);
    }

    Console.WriteLine(
        $"PASS: active-program identity scans completed locally in {string.Join(", ", timings)} ms.");
}

if (args is ["--trigger-live-integrity-canary", var canaryProcessIdText])
{
    True(
        int.TryParse(canaryProcessIdText, out var canaryProcessId) && canaryProcessId > 0,
        "live integrity canary process id");
    using var canaryProcess = Process.GetProcessById(canaryProcessId);
    RemoteMemoryTest.TriggerLiveIntegrityCanary(canaryProcess);

    True(
        canaryProcess.WaitForExit(ClientAntiTamper.ScanIntervalMilliseconds + 8_000),
        "launcher monitor terminated the live DDD canary client");
    Console.WriteLine(
        $"PASS: live A10 integrity canary ended hash-verified client PID {canaryProcessId}.");
}

if (args is ["--prepare-release-client", var releaseClientDirectory])
{
    var fullDirectory = Path.GetFullPath(releaseClientDirectory);
    Directory.CreateDirectory(fullDirectory);
    var placeholderLibraries = new List<string>();
    foreach (var placeholderName in GameInstallLayout.RequiredDataFiles
                 .Concat(GameInstallLayout.RequiredClientLibraries))
    {
        var placeholderPath = Path.Combine(fullDirectory, placeholderName);
        if (!File.Exists(placeholderPath) || new FileInfo(placeholderPath).Length == 0)
        {
            File.WriteAllBytes(placeholderPath, [0x00]);
            if (placeholderName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            {
                placeholderLibraries.Add(placeholderPath);
            }
        }
    }

    try
    {
        CommunityClientBootstrap.InstallFromCommunityAsync(fullDirectory)
            .GetAwaiter()
            .GetResult();
        CommunityClientBootstrap.VerifyInstalledClientAsync(fullDirectory)
            .GetAwaiter()
            .GetResult();
    }
    finally
    {
        // A one-byte stand-in must never sit beside a real client.exe that a
        // later integration step might resume.
        foreach (var placeholderPath in placeholderLibraries)
        {
            File.Delete(placeholderPath);
        }
    }
    Console.WriteLine(
        $"PASS: downloaded and hash-verified release integration client at {fullDirectory}.");
}

if (args is [var integrationMode, var clientPath] &&
    integrationMode is "--integration" or "--suspended-integration")
{
    var resumeClient = integrationMode == "--integration";
    var fullClientPath = Path.GetFullPath(clientPath);
    var workingDirectory = Path.GetDirectoryName(fullClientPath)
        ?? throw new InvalidOperationException("The integration client path has no directory.");
    var process = NativeProcess.StartSuspendedClient(
        fullClientPath,
        workingDirectory,
        "-a ddd-hook-integration-test -h 127.0.0.1 -p 9 -nd",
        out var processHandle,
        out var threadHandle);
    ClientAntiTamperContainment? integrationContainment = null;
    ClientAntiTamperRuntimeGuard? integrationGuard = null;
    using var violationSeen = new ManualResetEventSlim(initialState: false);
    string? observedViolation = null;
    try
    {
        integrationContainment = ClientAntiTamper.CreateRuntimeContainment(processHandle);
        var installation = NativeClientDddAcceleration.Apply(fullClientPath, processHandle);
        var detail = installation.Detail;
        True(detail.Contains(NativeClientDddAcceleration.CapabilityVersion,
                StringComparison.Ordinal),
            "runtime patch detail capability marker");
        True(detail.Contains("async writer guard active", StringComparison.Ordinal),
            "runtime patch detail writer guard");
        True(detail.Contains("number-label hitch bypass active", StringComparison.Ordinal),
            "runtime patch detail number-label hitch bypass");
        Equal(12, installation.Regions.Count, "monitored runtime patch region count");
        True(
            installation.Detail.Contains("Dachshund", StringComparison.Ordinal),
            "runtime patch detail names creature type 102");
        True(
            installation.Regions.Any(region =>
                region.Label.Contains("examine-name detour", StringComparison.Ordinal)),
            "examine-name detour is an integrity region");
        NativeClientDddAcceleration.VerifyInstalled(processHandle, installation);

        foreach (var region in installation.Regions)
        {
            var originalByte = region.ExpectedBytes[0];
            RemoteMemoryTest.WriteByte(
                processHandle,
                region.Address,
                (byte)(originalByte ^ 0xFF));
            var mutationDetected = false;
            try
            {
                NativeClientDddAcceleration.VerifyInstalled(processHandle, installation);
            }
            catch (InvalidDataException)
            {
                mutationDetected = true;
            }
            finally
            {
                RemoteMemoryTest.WriteByte(
                    processHandle,
                    region.Address,
                    originalByte);
            }

            True(mutationDetected, $"integrity mismatch detected for {region.Label}");
            NativeClientDddAcceleration.VerifyInstalled(processHandle, installation);
        }

        var duplicateRejected = false;
        try
        {
            _ = NativeClientDddAcceleration.Apply(fullClientPath, processHandle);
        }
        catch (InvalidDataException)
        {
            duplicateRejected = true;
        }

        True(duplicateRejected, "already-modified process signature rejection");

        integrationGuard = ClientAntiTamper.StartRuntimeMonitor(
            process,
            installation,
            integrationContainment,
            displayWarnings: false,
            violationObserver: reason =>
            {
                observedViolation = reason;
                violationSeen.Set();
            });
        if (resumeClient)
        {
            NativeProcess.ResumeAndClose(ref processHandle, ref threadHandle);
        }

        integrationGuard.VerifyNow();

        var liveCanaryRegion = installation.Regions.Single(region =>
            region.Label.Contains("UseTime", StringComparison.Ordinal));
        RemoteMemoryTest.TriggerLiveIntegrityCanary(process);
        True(
            violationSeen.Wait(ClientAntiTamper.ScanIntervalMilliseconds + 8_000),
            "resident monitor reported the live-canary detour mutation");
        True(
            observedViolation?.Contains(liveCanaryRegion.Label, StringComparison.Ordinal) == true,
            "resident monitor identified the live-canary detour region");
        True(
            process.WaitForExit(ClientAntiTamper.ScanIntervalMilliseconds + 8_000),
            $"resident monitor terminated a {(resumeClient ? "resumed" : "suspended")} " +
            "client after the live-canary detour mutation");

        Console.WriteLine(
            $"PASS: installed the transactional runtime patch, detected real mutations in all " +
            $"twelve regions, monitored PID {process.Id} while " +
            $"{(resumeClient ? "resumed" : "suspended")}, and ended it after runtime tamper: " +
            detail);
    }
    finally
    {
        integrationGuard?.Dispose();
        integrationContainment?.Dispose();

        if (processHandle != IntPtr.Zero)
        {
            if (!process.HasExited && !NativeProcess.TerminateProcess(processHandle, 0))
            {
                throw new InvalidOperationException(
                    "TerminateProcess failed for the suspended integration client.");
            }

            if (!process.WaitForExit(5_000))
            {
                throw new InvalidOperationException(
                    "The suspended integration client did not terminate within five seconds.");
            }
        }

        if (threadHandle != IntPtr.Zero)
        {
            NativeProcess.CloseHandle(threadHandle);
        }

        if (processHandle != IntPtr.Zero)
        {
            NativeProcess.CloseHandle(processHandle);
        }

        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: false);
                process.WaitForExit(5_000);
            }
        }
        catch
        {
            // The assertion above retains the primary integration failure. The
            // kill-on-close job is the remaining fail-closed cleanup path.
        }

        process.Dispose();
    }
}

if (args is [
        "--job-kill-child",
        var childClientPath,
        var childSignalPath,
        var childAcknowledgementPath
    ])
{
    var fullClientPath = Path.GetFullPath(childClientPath);
    var workingDirectory = Path.GetDirectoryName(fullClientPath)
        ?? throw new InvalidOperationException("The job test client path has no directory.");
    Process? childClientProcess = null;
    var childProcessHandle = IntPtr.Zero;
    var childThreadHandle = IntPtr.Zero;
    ClientAntiTamperContainment? childContainment = null;
    try
    {
        childClientProcess = NativeProcess.StartSuspendedClient(
            fullClientPath,
            workingDirectory,
            "-a job-kill-integration-test -h 127.0.0.1 -p 9 -nd",
            out childProcessHandle,
            out childThreadHandle);
        childContainment = ClientAntiTamper.CreateRuntimeContainment(childProcessHandle);
        var installation = NativeClientDddAcceleration.Apply(
            fullClientPath,
            childProcessHandle);
        _ = ClientAntiTamper.StartRuntimeMonitor(
            childClientProcess,
            installation,
            childContainment,
            displayWarnings: false);
        var childSignalTemporaryPath = childSignalPath + ".tmp";
        File.WriteAllText(
            childSignalTemporaryPath,
            $"{childClientProcess.Id}|" +
            $"{childClientProcess.StartTime.ToUniversalTime().Ticks}|{fullClientPath}");
        File.Move(childSignalTemporaryPath, childSignalPath);

        var acknowledgementDeadline = Stopwatch.StartNew();
        while (!File.Exists(childAcknowledgementPath) &&
               acknowledgementDeadline.Elapsed < TimeSpan.FromSeconds(15))
        {
            Thread.Sleep(25);
        }

        // Simulate Task Manager ending the launcher: bypass managed finally blocks
        // so only JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE can end the suspended A09 client.
        RemoteMemoryTest.TerminateCurrentProcessImmediately();
        throw new InvalidOperationException("TerminateProcess unexpectedly returned.");
    }
    finally
    {
        childContainment?.Dispose();
        if (childProcessHandle != IntPtr.Zero)
        {
            NativeProcess.TerminateProcess(childProcessHandle, 0);
            NativeProcess.CloseHandle(childProcessHandle);
        }

        if (childThreadHandle != IntPtr.Zero)
        {
            NativeProcess.CloseHandle(childThreadHandle);
        }

        try
        {
            if (childClientProcess is not null && !childClientProcess.HasExited)
            {
                childClientProcess.Kill(entireProcessTree: false);
                childClientProcess.WaitForExit(5_000);
            }
        }
        catch
        {
            // Best-effort cleanup for a failed child-test setup.
        }

        childClientProcess?.Dispose();
    }
}

if (args is ["--job-kill-integration", var jobClientPath])
{
    var outerSignalPath = Path.Combine(
        Path.GetTempPath(),
        $"aetherium-job-kill-{Guid.NewGuid():N}.txt");
    var acknowledgementPath = outerSignalPath + ".ack";
    Process? child = null;
    Process? containedClient = null;
    try
    {
        var executablePath = Environment.ProcessPath
            ?? throw new InvalidOperationException("Could not resolve the patch-test executable.");
        var startInfo = new ProcessStartInfo
        {
            FileName = executablePath,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        if (Path.GetFileNameWithoutExtension(executablePath)
            .Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
            startInfo.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
        }

        startInfo.ArgumentList.Add("--job-kill-child");
        startInfo.ArgumentList.Add(Path.GetFullPath(jobClientPath));
        startInfo.ArgumentList.Add(outerSignalPath);
        startInfo.ArgumentList.Add(acknowledgementPath);

        child = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Could not start the launcher-kill child test.");
        var deadline = Stopwatch.StartNew();
        while (!File.Exists(outerSignalPath) &&
               !child.HasExited &&
               deadline.Elapsed < TimeSpan.FromSeconds(15))
        {
            Thread.Sleep(50);
        }

        if (!File.Exists(outerSignalPath))
        {
            if (!child.HasExited)
            {
                child.Kill(entireProcessTree: false);
                child.WaitForExit(5_000);
            }

            var output = child.StandardOutput.ReadToEnd();
            var error = child.StandardError.ReadToEnd();
            throw new InvalidOperationException(
                "The launcher-kill child did not publish its client PID. " +
                $"stdout={output} stderr={error}");
        }

        var signalParts = File.ReadAllText(outerSignalPath).Split('|', 3);
        Equal(3, signalParts.Length, "launcher-kill child identity field count");
        var clientProcessId = int.Parse(signalParts[0]);
        var clientStartTicks = long.Parse(signalParts[1]);
        var expectedClientPath = Path.GetFullPath(signalParts[2]);
        containedClient = Process.GetProcessById(clientProcessId);
        _ = containedClient.Handle;
        Equal(
            clientStartTicks,
            containedClient.StartTime.ToUniversalTime().Ticks,
            "launcher-kill client start identity");
        Equal(
            expectedClientPath,
            Path.GetFullPath(RemoteMemoryTest.QueryImagePath(containedClient.Handle)),
            "launcher-kill client image identity");

        File.WriteAllText(acknowledgementPath, "parent holds validated client handle");
        True(child.WaitForExit(10_000), "forced launcher child exit");
        var clientExited = containedClient.WaitForExit(10_000);
        if (!clientExited)
        {
            // This is the already-validated process handle, never a recycled PID.
            containedClient.Kill(entireProcessTree: false);
            containedClient.WaitForExit(5_000);
        }

        True(clientExited, "kill-on-launcher-exit job ended the admitted client");
        Console.WriteLine(
            $"PASS: forced launcher termination also ended contained client PID {clientProcessId}.");
    }
    finally
    {
        try
        {
            if (child is not null && !child.HasExited)
            {
                child.Kill(entireProcessTree: false);
                child.WaitForExit(5_000);
            }
        }
        catch
        {
            // Best-effort negative-test cleanup.
        }

        try
        {
            if (containedClient is not null && !containedClient.HasExited)
            {
                containedClient.Kill(entireProcessTree: false);
                containedClient.WaitForExit(5_000);
            }
        }
        catch
        {
            // Best-effort cleanup through the validated process handle only.
        }

        containedClient?.Dispose();
        child?.Dispose();
        if (File.Exists(outerSignalPath))
        {
            File.Delete(outerSignalPath);
        }

        if (File.Exists(acknowledgementPath))
        {
            File.Delete(acknowledgementPath);
        }

        var temporarySignalPath = outerSignalPath + ".tmp";
        if (File.Exists(temporarySignalPath))
        {
            File.Delete(temporarySignalPath);
        }
    }
}

return 0;

internal static class RemoteMemoryTest
{
    private const uint PageExecuteReadWrite = 0x40;

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool VirtualProtectEx(
        IntPtr process,
        IntPtr address,
        nuint size,
        uint newProtect,
        out uint oldProtect);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadProcessMemory(
        IntPtr process,
        IntPtr address,
        byte[] buffer,
        nuint size,
        out nuint bytesRead);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WriteProcessMemory(
        IntPtr process,
        IntPtr address,
        byte[] buffer,
        nuint size,
        out nuint bytesWritten);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FlushInstructionCache(
        IntPtr process,
        IntPtr address,
        nuint size);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(
        IntPtr process,
        uint flags,
        StringBuilder executableName,
        ref int size);

    internal static void WriteByte(IntPtr process, IntPtr address, byte value)
    {
        if (!VirtualProtectEx(
                process,
                address,
                1,
                PageExecuteReadWrite,
                out var oldProtect))
        {
            throw Failure("VirtualProtectEx failed before test mutation");
        }

        try
        {
            var bytes = new[] { value };
            if (!WriteProcessMemory(process, address, bytes, 1, out var written) || written != 1)
            {
                throw Failure("WriteProcessMemory failed for test mutation");
            }

            if (!FlushInstructionCache(process, address, 1))
            {
                throw Failure("FlushInstructionCache failed for test mutation");
            }
        }
        finally
        {
            if (!VirtualProtectEx(process, address, 1, oldProtect, out _))
            {
                throw Failure("VirtualProtectEx failed after test mutation");
            }
        }
    }

    internal static void TriggerLiveIntegrityCanary(Process process)
    {
        var processHandle = process.Handle;
        var imagePath = Path.GetFullPath(QueryImagePath(processHandle));
        var image = new FileInfo(imagePath);
        if (!image.Name.Equals("client.exe", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Live integrity canary refused non-client executable {image.Name}.");
        }

        var profile = NativeClientDddAcceleration.ResolveSupportedClientProfile(imagePath);

        var capabilityAddress = new IntPtr(unchecked((int)(
            profile.PreferredImageBase + profile.VersionLiteralRva)));
        var expectedCapability = NativeClientDddAcceleration.CapabilityVersionForTest();
        if (!ReadBytes(processHandle, capabilityAddress, expectedCapability.Length)
                .SequenceEqual(expectedCapability))
        {
            throw new InvalidDataException(
                "Live integrity canary refused a client without the exact A10 marker.");
        }

        var useTimeAddress = new IntPtr(unchecked((int)(
            profile.PreferredImageBase + profile.UseTimeRva)));
        var useTimePatch = ReadBytes(processHandle, useTimeAddress, 6);
        if (useTimePatch[0] != 0xE9 || useTimePatch[5] != 0x90)
        {
            throw new InvalidDataException(
                "Live integrity canary refused a client without the expected A10 UseTime detour.");
        }

        WriteByte(processHandle, useTimeAddress, 0x90);
    }

    internal static byte[] ReadBytes(IntPtr process, IntPtr address, int length)
    {
        var bytes = new byte[length];
        if (!ReadProcessMemory(process, address, bytes, (nuint)length, out var read) ||
            read != (nuint)length)
        {
            throw Failure("ReadProcessMemory failed for canary verification");
        }

        return bytes;
    }

    internal static void TerminateCurrentProcessImmediately()
    {
        if (!NativeProcess.TerminateProcess(GetCurrentProcess(), 0))
        {
            throw Failure("TerminateProcess failed for launcher-kill simulation");
        }
    }

    internal static string QueryImagePath(IntPtr process)
    {
        var capacity = 1024;
        var path = new StringBuilder(capacity);
        if (!QueryFullProcessImageNameW(process, 0, path, ref capacity))
        {
            throw Failure("QueryFullProcessImageNameW failed for contained client identity");
        }

        return path.ToString();
    }

    private static Win32Exception Failure(string message) =>
        new(Marshal.GetLastWin32Error(), message);
}
