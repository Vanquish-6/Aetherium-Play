```
             Nostalgia just kicked in

                   __      _______ ______
                ╱    /\__/\       //     ╲╲
        ______⊂╱    ( ´∇`  )     // ⊃     ||╲ フ 🡖
      ,´__▔▔▔▔╱  ▔╱▔  ⌒▔▔▔▔╱▔▔▔▔ 🡖▔ ▔▔▔▔▔🡖 ▔▔▔▔ |
    ,╱_ _╱   /-o—/ ___ ╱▔▔╱ ___/\  |     ▔ | /\__|
   ,========————´===================/⌒ ╲=/=======||🡖 ||
   | __  |#rarrisdeadlol|   __ "    |⌒| |/    ___/|  )╯
   )|🞕|_∈≡≡≡≡≡≡≡≡≡≡≡≡≡≡≡∋__|🞕|"  __|| ╯ ╯__ -‒‒‒‒‒┘  ╯
   ▔╲ ▔╲__╯▔▔▔▔▔▔▔▔▔▔▔▔▔▔三三三▔╲  ╲__╯ ▔▔     三三三三╯
     三三三三三三三三三三三三三三三三三三三三三三三三三三三三三三三三三三
       三三三三三三三三三三三三三三三三三三三三三三三三三三三三三三三三三三
```

# Aetherium Play

Developed by **Vanquish**, aka Chosen One.

Windows launcher + all-in-one installer for Asheron's Call: Dark Majesty on
`play.aetherium.ac:9000`. The setup does **not** embed `client.exe`; it downloads
and verifies disclosed community archives, then installs this launcher and
compatibility files.

## Accounts & support

- Create an account at [https://aetherium.ac](https://aetherium.ac)
- Issues or help: [aetheium-ac@proton.me](mailto:aetheium-ac@proton.me)

```
AetheriumPlay/
├── AetheriumLauncher/     # Self-contained .NET 8 WinForms launcher (x86)
├── Installer/             # Inno Setup scripts + player-facing notices
├── linux/                 # Bundled-Wine wrapper (experimental; no native client)
├── ThirdParty/            # Vendored MegaApiClient source (MIT)
├── tools/dgvoodoo/        # Bundled dgVoodoo binaries (no source; see NOTICE)
├── artifacts/             # Build output (gitignored) → setup.exe + Linux tarball
└── Build.ps1              # One-shot release build
```

## What players get

Windows players run `AetheriumPlaySetup.exe`. It downloads and verifies the
disclosed Dark Majesty installer and `client.exe`, runs the original
InstallShield wizard, closes the obsolete Turbine launcher, installs Aetherium
Launcher, and presets `play.aetherium.ac:9000`. The player does not need to
install .NET separately. Release builds carry the x86 .NET Desktop runtime
required by the launcher.

Linux players download `AetheriumPlay-linux.tar.gz` from the same GitHub
Release, extract it, and run `AetheriumPlay.sh`. That script downloads a
private Wine runtime, extracts Dark Majesty from the cabinets without the 2004
wizard, and starts the same Windows launcher so A10 still runs. Players do not
install Wine themselves. This is not a native Linux client. Player steps:
[`linux/README.md`](linux/README.md).

Launcher features:

- Account / password fields on the parchment form
- Legacy launch switches (`-a`, `-h`, `-p`, optional `-v`, `-z`, `-nd`)
- Seeds graphics registry values; buttons for `ACD3DSetup.exe` / `ACSET.EXE`
- Default and PK skins
- Settings in `<install>\launcher.json` (fallback: `%LocalAppData%\AcLegacyLauncher\`)
- Version 1.0.24 added hash-gated, process-local DDD acceleration. Current
  source recognizes the exact verified public client and the exact
  Aetherium-keyed admin build. It leaves `client.exe` on disk untouched;
  `portal.dat` and `cell.dat` are copied between a launcher-owned seed and
  per-slot writable workspaces so live clients never share one DAT allocator.
  Launch fails before resume if any runtime hook cannot be installed exactly.
- Version 1.0.28 keeps the 1.0.27 launch path (global `TextRegion::SetText`
  stays stock) and skips unchanged number-panel rebuilds through
  `TextRegion::SetInt`, `StatRegion::SetInt`, `InfoBox::SetAvailable`, and
  `AllegPanel::SetXPChange`. Buff-duration `m:ss` skipping remains.
- Version 1.0.29 fixes first-time setup: it waits for the original Dark
  Majesty wizard, refuses the Aetherium Play folder as a game path, and
  tells players the ~230 MB download can take several minutes.
- Version 1.0.30 fixes the 1.0.29 startup crash that expanded `{app}` before
  Inno Setup had initialized it.
- Version 1.0.32 rewrites open buff/debuff `m:ss` duration labels in place.
  Skip-if-same-string never fired: `SpellsInEffectPanel` already updates once
  per second, so every tick still ran `ClearAllText`. Same-length ticks poke
  existing glyphs; `9:59` to `10:00` still uses stock `SetText`. MEGA downloads
  request HTTPS storage URLs and retry a dead host.
- Version 1.0.42 refuses incomplete game folders with a message naming the
  missing files. `client.exe` also needs `ACmvhlp.dll`, `msvcp70.dll`,
  `msvcr70.dll`, and `msvci70.dll` beside it; a folder with only the exe and
  DATs used to fail at Play with "MSVCP70.dll was not found".
- Version 1.0.41 saves the slot `portal.dat` / `cell.dat` back to the install
  seed when the game exits. v1.0.40 left the patched files in the private slot,
  so the next Play cloned the old seed and repeated the login repair.
- Version 1.0.40 isolates each live account slot onto its own writable DAT
  workspace. A10 holds the patch UI at a fully-drained boundary while the
  launcher promotes the completed pair to the install seed, then the queued
  slot clones that revision before connecting. The native slot DLL no longer
  forces `FILE_SHARE_WRITE` on DAT files, and A09 launchers are rejected by
  servers requiring the new A10 capability marker.
- Version 1.0.38 clears the 1.0.36 display lock out of an existing
  `DgVoodoo.conf`. Fake fullscreen and the disabled Alt+Enter key are removed
  on the next Play, so resolution is no longer stuck at 800x600.
- Version 1.0.37 undoes the 1.0.36 display lock. That build forced a
  desktop fullscreen window and disabled Alt+Enter, which stuck players at
  800x600. Resolution and Alt+Enter are left to the player.
- Version 1.0.35 added two account slots. Version 1.0.40 supersedes its
  shared-writable-DAT behavior: the slots still share one install seed, but
  each running client now gets a private writable DAT workspace.
- Version 1.0.33 clears a saved 3D accelerator before Play. A `DirectDrawDevice`
  value that no longer enumerates makes `client.exe` exit before its window
  stays up. Setup deletes that value, and Play writes hardware fullscreen to
  the key the client reads.
- `--game-install <directory>` pins one launcher shortcut to a complete,
  physical local game installation without replacing the installer's normal
  `game.install.path`. The override rejects UNC/device/reparse paths, empty DATs,
  and any client outside the exact supported hashes before showing the launcher.

### Optional Aeth-Tank add-on

Tools > Aeth-Tank add-on opens the optional add-on manager. Once a verified
release is available, the launcher offers Install, Not now, and Don't ask again.
Installation is optional, and Aeth-Tank's macro starts paused. The manager also
supports updates, enable/disable for the next launch, rollback, and uninstall.
Character settings are retained when changing versions or uninstalling.

Aeth-Tank is a separately distributed proprietary native DLL. Its source,
development tools, and binaries are not part of the launcher installer. A
production launcher accepts only a signed release manifest from a compiled
trusted key, an approved HTTPS download host, the exact package/file hashes,
and a compatible native DLL matching the signed manifest. Windows code
signing is a separate check from the publisher's release signature.

For enabled installations, Play can check for account add-on updates before
starting Classic on the official White or Red server. This is optional for
each login. If you choose Yes, Play sends the selected game account name,
password and cached package digest to https://aetherium.ac/api/addons/account
over HTTPS when you click Play. It never follows redirects on this request.
Change your choice in Tools > Account add-on updates. Changing the account
name clears the choice for that slot.

Play asks before installing a new account package. It keeps one verified
package in a separate local cache. Reusing the files requires a fresh access
check for each launch. A declined or unavailable update leaves the regular
release available if installed. Close any open Classic windows to replace
an installed package. Versions 0.1.74 and 0.1.75 have been retired.

The signed manifest records the protection provider as `vmprotect`, `themida`,
or `xollvm`. These are distinct values; adding `xollvm` does not label its output
as VMProtect or weaken any signature, hash, native-DLL, or compatibility check.
The field is a signed publisher declaration about the build process. The
launcher verifies the approved bytes and publisher, but cannot prove from that
label or a file hash that obfuscation ran or how effective it is. The private
release workflow must verify the chosen transformation before declaring the
provider, then sign the manifest containing the final DLL hash.

Runtime files live under
%LocalAppData%\AetheriumPlay\Addons\AethTank\versions; stable character settings
and logs live under the adjacent data directory. Only the launched managed
client receives AETH_TANK_DATA_DIR. Install/update/rollback/remove operations
require closed classic clients and an exclusive add-on lease. Every classic
launch holds a shared lease until its process exits, including launches with
the add-on disabled. If add-on storage is unavailable or invalid, Play skips
the add-on and keeps ordinary launches available; an active install still
blocks a conflicting launch. The verified DLL is held open against replacement.

The old %USERPROFILE%\aeth-tank\private.enable shortcut is supported only in
DEBUG or explicitly marked AETH_TANK_DEVELOPER_BUILD builds. Release builds
cannot use that unsigned development shortcut. A managed disable or uninstall
also suppresses it in development builds. Existing unrelated per-slot plugin
registration is restored when Aeth-Tank is disabled.

The independent release workflow lives in the private Aeth-Tank project.

Build.ps1 runs the offline add-on verification/recovery tests before publishing
local build output. The optional UI regression command is
AetheriumLauncher.PatchTests.exe --verify-addon-ui <output-directory>.
The installer accepts a PublishDir preprocessor override so local candidates
can be built from an isolated publish directory.

### Process-local DDD acceleration

The launcher uses standard Windows process-memory APIs to install a handful of
runtime hooks while an exact supported `client.exe` is suspended. Two of them
increase the native cache drain rate, cap each native DAT writer at 32 pending
operations, and keep the patch UI incomplete until both writers drain. A third
replaces `SpellRegion::Update` so open buff/debuff duration labels rewrite the
existing `m:ss` glyphs in place and skip `SetText`/`ClearAllText` when the
string length is unchanged. Skip-if-same-string never helped: the panel already
updates once per second, so every call changed the label and still rebuilt
text. Number panels skip `ClearAllText` when `TextRegion::SetInt`,
`StatRegion::SetInt`, `InfoBox::SetAvailable`, or `AllegPanel::SetXPChange`
would rewrite the same value. Global `TextRegion::SetText` stays stock: 1.0.26
hooked it and that prevented the client from opening. The capability exists
only in that process; the launcher does not patch the executable or DAT files
on disk.

When the server's launcher requirement is enabled, only a login carrying the
exact A10 capability marker is admitted. An older launcher or direct start
receives the shipped client's native current-version rejection before
authentication or DDD begins. This marker is an admission/version gate, not
server-side proof that the public launcher or monitor is still present.

### A10 anti-tamper disclosure

Before launch, immediately after client resume, and every two seconds while the
client runs, Aetherium Play checks the identity metadata of active programs for
common Cheat Engine builds and verifies the exact client-memory regions
installed by its own A10 patch. It reads active process/image names, exact
top-level program titles, and version-resource identity. To read that version
resource reliably, it resolves each active executable's full path and keeps a
bounded in-memory cache keyed by process start and file metadata. Full paths are
not logged or uploaded. It does not scan directories, enumerate arbitrary
modules, upload a process list, or terminate another program.

If Cheat Engine or an A10 patch change is detected, the launcher refuses to
start or ends only the `client.exe` instance it launched. It writes the reason
locally to `%LocalAppData%\AetheriumPlay\anti-tamper.log`; it does not
automatically ban an account. The launcher monitor remains resident until the
game exits, and Windows ends that client if the launcher is forcibly terminated;
child programs are allowed to break away from that containment. This is a
deterrent for common tools, not cryptographic attestation against a purpose-built
client.

The launcher stays visibly open while monitoring. Choosing **Exit** with a game
running shows a warning; confirming Exit closes the contained client as well.

A10 fails closed if Windows cannot assign the suspended client to that
kill-on-close job. Some sandboxed or otherwise job-constrained launcher hosts,
and Windows versions without compatible nested-job behavior, can therefore be
refused with an explicit containment error instead of launching unmonitored.

The complete launcher implementation is public at
[Vanquish-6/Aetherium-Play](https://github.com/Vanquish-6/Aetherium-Play).
Each release must link its exact source commit, publish the setup SHA-256, and
state its signing status. The current release workflow produces an unsigned
setup and an attached `.sha256` file; it does not claim Authenticode signing.

This behavior may receive extra scrutiny from Defender, SmartScreen, or other
endpoint tools, especially for an unsigned release. Published builds should
include their exact SHA-256 and signing status. Players should not be asked to
disable security software.

## Transparency: downloads and third-party pieces

Player-facing disclosure is also shown during setup (`Installer\AetheriumPlaySources.txt`).

### Community game files (not in this repo)

| Item | Source | Gate |
|------|--------|------|
| DM installer archive | [ACCPP MEGA folder](https://mega.nz/folder/L1MniCKJ#1dQCCFPc2ddcFILa_JGeZw/folder/mlk0DQqR) | size + SHA-256 |
| `client.exe` v1.0.69 | [ACCPP MEGA folder](https://mega.nz/folder/L1MniCKJ#1dQCCFPc2ddcFILa_JGeZw/folder/T00V3ISI) | `2,682,016` bytes · SHA-256 `52DDFDD1BD3AF839A90898C9A2A3BA8983E1811A1F1E45A588B649C5615DD26B` |

Wrong or changed uploads are refused; an existing `client.exe` is left alone.

### Aetherium Research download

Choosing **Aetherium Research** downloads one package from
`https://aetherium.ac/downloads/research/`, only after you agree. It holds that
world's `cell.dat` and `portal.dat` and two closed-source add-in libraries,
`SpellResearch.dll` and a loader named `ACmvhlp.dll`, which add the Create Spell
tab inside the client. The launcher pins the package and library SHA-256 values
and keeps them in `%LocalAppData%\AetheriumPlay\Research`, apart from the
White/Red install.

### MegaApiClient (source in-tree)

MIT-licensed [MegaApiClient 1.10.5](https://github.com/gpailler/MegaApiClient)
lives under `ThirdParty\MegaApiClient`. Local fixes:

- Nested MEGA `/folder/<id>` URLs (library only understands the root share URL)
- Nodes with multiple overlapping share keys (try each key until attributes decrypt)
- Request HTTPS MEGA storage URLs (`ssl=2`) and retry if a storage host fails DNS/connect

Regression: `ThirdParty\MegaApiClient\MegaApiClient.Tests\MultipleNodeKeys.cs`.

### dgVoodoo 2 (binaries only — no source)

Closed-source DirectDraw/Direct3D wrapper by **Dege**. We ship only:

- `tools\dgvoodoo\extracted\MS\x86\DDraw.dll`
- `tools\dgvoodoo\extracted\MS\x86\D3DImm.dll`
- `tools\dgvoodoo\extracted\dgVoodoo.conf` (config `0x287`; binaries are 2.87.5)

See [`tools\dgvoodoo\NOTICE.md`](tools/dgvoodoo/NOTICE.md) for purpose,
upstream links, and redistribution summary. Aetherium does not own dgVoodoo and
does not include its source code.

## Build

Requires .NET 8 SDK and [Inno Setup 6](https://jrsoftware.org/isinfo.php).

Version lives in one place: [`version.txt`](version.txt). `Build.ps1`, the
csproj, and Inno Setup all consume it.

```powershell
.\Build.ps1
```

Output: `artifacts\installer\AetheriumPlaySetup.exe` and
`artifacts\linux\AetheriumPlay-linux.tar.gz`.

### Linux (experimental)

Player install is in [`linux/README.md`](linux/README.md). `.\Build.ps1` (or
`-LauncherOnly`) writes the tarball; the **Release** workflow attaches it next
to `AetheriumPlaySetup.exe`. Linux shares the Windows tag and DDD canary gate.
There is no separate Linux release. Linux players re-download the tarball;
**Help → Check for Updates** stays Windows-only.

## Releases & auto-update

Player-facing version notes are in [`CHANGELOG.md`](CHANGELOG.md).

Players' Windows launchers check GitHub Releases on startup (and via **Help →
Check for Updates**). If a newer `AetheriumPlaySetup.exe` is published, they get
a popup to download and run the installer. Linux players download the newer
`AetheriumPlay-linux.tar.gz` from that same release; the in-app updater does
not install it.

Update feed (edit if the repo moves): `Vanquish-6/Aetherium-Play` in
`AetheriumLauncher\UpdateChecker.cs`.

### Ship a new build

1. Bump `version.txt` (example: `1.0.8`)
2. Commit and push
3. Complete both destructive bad-DAT recovery canaries on disposable copies:
   force the launcher to end and force a hook-integrity violation during DDD,
   then relaunch and verify readable cell revision 6004 with 524,954 records.
   The already-complete portal must remain unchanged at revision 6002 with
   51,001 records and SHA-256
   `7A47FCCDE084B76DBF4B62DE9D28AD767ED7EA5EDEEC72033955252881BBE6DA`.
   Record an immutable log hash or HTTPS URL.
4. Tag and push the verified commit:

```powershell
git tag v1.0.8
git push origin v1.0.8
```

5. Run the **Release** workflow manually from the Actions tab, provide the tag
   and the recorded DDD canary evidence. The workflow refuses an existing
   release, verifies the tag resolves to the checked-out commit, downloads the
   exact hash-gated public client, and runs active-scan, suspended real
   remote-mutation monitor, and forced-launcher-termination integrations before
   creating the GitHub Release. The required recorded canaries are the
   live/resumed DDD recovery gate. The release attaches
   `AetheriumPlaySetup.exe`, `AetheriumPlay-linux.tar.gz`, and their `.sha256`
   files. The Linux tarball is the same win-x86 launcher plus
   `linux/AetheriumPlay.sh`; do not add a second Linux-only DDD canary.

Tag pushes do not publish automatically: the destructive DDD recovery evidence
is a required manual release gate.

Repo must be public (or players need a token) for the update check API to work
without auth.

Optional: `Installer\AetheriumLauncher.iss` installs the launcher into an
**existing** Dark Majesty folder (no full game bootstrap). The player-facing
path is `AetheriumPlay.iss` only.
