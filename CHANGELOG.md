# Changelog

## 1.0.56 - 2027-01-01

- New server choice: Aetherium Research, an experimental world set in June 2002 Dereth where spells are learned by research on a Create Spell tab. It uses the Classic client and your existing account.
- The first Play on Aetherium Research asks to download about 162 MB and builds a separate copy of the game for it. Your White and Red install is not changed.
- World status moved to its own line.

## 1.0.55 - 2026-12-28

- Classic players with Aeth-Tank enabled can opt in to account add-on updates when clicking Play. Change that choice for each login in Tools > Account add-on updates.
- Play checks access and verifies the signed package before launch. Each login needs fresh approval from the service, even when the files are already on disk.
- Play offers a regular replacement for retired Aeth-Tank 0.1.74 and 0.1.75 installations. Your existing profiles stay in place.

## 1.0.54 - 2026-12-05

- Unreal updates and repairs can activate the verified client in a recovery folder when Windows blocks replacing the original install folder. The launcher remembers the active folder and keeps the verified download for retry if both folders are blocked.
- Unreal diagnostics record which install folder Windows blocked and where the launcher activated the update.

## 1.0.53 - 2026-12-04

- Choose Classic, Unreal, or both in Aetherium Play Setup. Unreal can download its own base game data and update it when you connect.
- **Tools → Refresh Unreal Game Data** backs up the selected realm's patch cache and downloads it again on the next Play.
- **Copy Unreal Diagnostics** includes the client's world-entry trace when available. It shows spawn placement, destination terrain progress, and DAT records that failed to load.
- Setup accepts the verified original installer when the community folder serves it directly.
- Unreal diagnostics check every saved portal and cell patch record before reporting the patch as readable.

## 1.0.52 - 2026-12-04

### Added

- **Tools → Copy Unreal Diagnostics** shares the selected slot and world, which local game files were used, their revisions, and whether the patch cache matches. It includes relevant client update events when the Unreal build records them.

### Fixed

- If Unreal's `portal.dat` opens but is missing startup art, the launcher checks for a local Classic copy containing the record and restores the affected slot when it finds one.

## 1.0.51 - 2026-12-04

### Fixed

- Unreal opens game data and profile paths on Windows accounts with spaces in the folder name.
- **Play** finds the Classic data installed by Aetherium Play and rebuilds missing, empty, or truncated game files for the selected Unreal slot and world.
- **Repair Unreal** checks the game data before reporting success. When it replaces a damaged file, it archives the old patch cache so Unreal can rebuild it.

## 1.0.50 - 2026-12-04

### Added

- Choose **Repair Unreal** beside **Folder** in Unreal mode or select **Tools → Install or Repair Unreal**. The launcher can reinstall the current signed client and open it using your existing account slots and Unreal settings.

### Fixed

- Unreal downloads retry temporary failures and resume where the download server supports it. The launcher checks available disk space and verifies the replacement before switching to it.
- Play opens the verified Unreal folder selected by setup or repair.

## 1.0.49

### Added

- Open **Edit loot profiles** from the Aeth-Tank add-on window when the installed package includes the editor. The editor uses the same loot profiles as Classic, so file copies are unnecessary.

## 1.0.48 - 2026-11-20

### Fixed

- Dragging the title bar and resizing any edge of the Aeth-Tank panel now work inside native fullscreen while keeping the real Win32 windows parked off-screen so exclusive fullscreen and the chat bar stay intact.
- Resize cursors appear on panel borders, mousewheel scrolling forwards accurate screen coordinates, and the minimized `AT` button renders and reopens the panel when clicked.

## 1.0.47 - 2026-11-18

### Fixed

- The Aeth-Tank panel is drawn inside the client's fullscreen frame. The bottom chat stays usable, and the pointer stays visible over the panel.
- A leftover fake-fullscreen graphics setting is cleared so the client can use its own fullscreen mode.

## 1.0.44 - 2026-10-24

### Added

- Choose Classic or an already-installed Unreal client in the launcher. Each
  client remembers its own install folder and uses the selected account slot
  and White or Red realm. Unreal credentials are passed through the child
  process environment rather than the command line.
- Unreal settings are isolated by account slot; writable DAT files are isolated
  by slot and realm. This installer does not download or bundle the Unreal client.
- Classic creature examination displays Dachshund for creature type 102. The
  process-local hook is included in runtime integrity checks and rollback.

### Fixed

- Switching from a saved Unreal selection back to Classic restores the Classic
  launch options. Synthetic layout checks cover both client modes and switching.

## 1.0.43 - 2026-10-06

### Added

- The launcher now shows live Aetherium White and Red world status beside the
  server selector, including current player counts while a realm is online.
  Status refreshes every 15 seconds from the public portal endpoint; network or
  API failures display as Unknown and never block Play.
- Realm status is rendered in compact high-contrast brown/brass chips with a
  colored state dot. The chips size to their contents so White/Red status text
  remains readable without adding another form row or clipping the controls
  below it.

## 1.0.42 - 2026-09-30

### Fixed

- Incomplete game folders are rejected everywhere instead of failing at Play
  with "MSVCP70.dll was not found". The installers, Browse, folder
  auto-detect, `--game-install`, and Play all require `client.exe`,
  `portal.dat`, `cell.dat`, `ACmvhlp.dll`, `msvcp70.dll`, `msvcr70.dll`, and
  `msvci70.dll` (the DLLs may also come from the 32-bit system folder). The
  message names the missing files and, when a complete install exists
  elsewhere, shows where it is.
- Browse accepts a parent folder such as `C:\Turbine` and selects the complete
  game folder inside it.

## 1.0.41 - 2026-09-28

### Fixed

- Closing the game saves that session's `portal.dat` / `cell.dat` back to the
  install seed. v1.0.40 kept the patched files only in the private slot, so
  the next Play cloned the old seed and downloaded the same login repair again.

## 1.0.40 - 2026-09-28

### Fixed

- Multi-client DAT writes are isolated for the entire game session. Each account
  slot now runs from its own writable `portal.dat` / `cell.dat` workspace;
  the slot-isolation DLL no longer forces `FILE_SHARE_WRITE` on DAT handles.
- Login repair is sent once per install. A machine-wide seed mutex queues the
  second slot while A10 finishes the first slot's CLCache/DAT writers. A10 then
  freezes CLCache, the launcher atomically promotes that completed DAT pair to
  the install seed, acknowledges promotion, and only then releases the next
  queued slot. The second slot clones the promoted revision before connecting,
  so it does not request the same login repair.
- The DAT gates fail closed. Separate installs and account slots use independent
  mutexes; launcher shutdown cancels queued starts; a killed launcher produces
  an abandoned owner so the next launch retries normal revision repair instead
  of treating an interrupted write as complete.
- The required remote capability marker is now `2005.02.A10`, preventing older
  A09 launchers from bypassing the new DAT-isolation protocol.

## 1.0.39 - 2026-09-28

### Fixed

- Two account slots can no longer enter the shared `portal.dat` / `cell.dat`
  login update at the same time. The first client owns a machine-wide named mutex
  keyed to the normalized AC install path until the A09 hook proves CLCache is
  complete and both native DAT writers have drained. The second slot stays queued
  and only starts afterward, so it reads the already-updated revision instead of
  requesting the same repair concurrently.
- The shared-DAT gate fails closed. Separate AC installs use independent mutexes,
  and a killed launcher leaves an abandoned owner rather than a false completion;
  the next queued launch becomes the updater and re-enters normal revision
  checking/idempotent repair.

## 1.0.38 - 2026-09-25

### Fixed

- Players who ran 1.0.36 still had fake fullscreen and Alt+Enter turned off,
  which kept the game at 800x600. The next Play puts those dgVoodoo lines back
  to the way they were before that build. Resolution and Alt+Enter work again.

## 1.0.37 - 2026-09-25

### Fixed

- 1.0.36 forced a desktop-sized fullscreen window and turned Alt+Enter off,
  which stuck players at 800x600. Play no longer rewrites that display mode.
  Resolution and Alt+Enter are the player's again.

## 1.0.35 - 2026-09-25

### Added

- Two account slots on the parchment. Each slot keeps its own login, Red or
  White choice, and game settings. Both clients still launch from the install
  folder, so world-file updates stay in one place. Retail
  `Documents\Asheron's Call` and the machine graphics key are left alone.
- A second client can open `portal.dat` and `cell.dat` while the first is
  already running, instead of stopping with a missing-files message.

## 1.0.34 - 2026-09-24

### Fixed

- `client.exe` can crash inside dgVoodoo `DDraw.dll` on Windows 11 26H1
  (build 28000 and above). The bundled wrapper was 2.87.2, file version
  4.7.1.3000, built 16 May 2026, which matches that access violation. Play
  now ships dgVoodoo 2.87.5 and replaces the game-folder DLLs when their
  bytes change. `dgVoodoo.conf` is left alone.

## 1.0.33 - 2026-09-24

### Fixed

- The client closes before its window stays up when a saved 3D accelerator
  (`DirectDrawDevice` / `DirectDrawGUID`) is no longer present. Play and setup
  now clear that saved device and force hardware fullscreen. The update
  installer removes the same values. If Windows will not let the launcher
  write the real key, Play asks for permission once.

## 1.0.32 - 2026-09-21

### Fixed

- Buff-window hitch. `SpellsInEffectPanel::Global_Loop` already calls
  `SpellRegion::Update` at most once per second, so skip-if-same-string never
  fired and `SetText` still ran `ClearAllText` on every icon. Same-length `m:ss`
  ticks now poke the existing ASCII glyphs and skip that rebuild. Length changes
  (`9:59` to `10:00`) still take stock `SetText`.
- First-time MEGA downloads that asked for HTTP storage hosts (`:80`) and
  failed DNS with `One or more errors occurred.` Downloads now request HTTPS
  (`ssl=2`), retry a few times if a storage host is unreachable, and show a
  DNS/network message instead of the AggregateException wrapper.

## 1.0.31 - 2026-09-16

### Added

- Experimental Linux wrapper that downloads a private Wine 10 staging wow64
  runtime, extracts Dark Majesty from the original cabinets without the 2004
  wizard, and starts the existing Windows launcher so A09 still runs. Players
  do not install Wine themselves. dgVoodoo is skipped under Wine. GitHub
  Releases attach `AetheriumPlay-linux.tar.gz` next to the Windows setup.
- White and Red server buttons on the parchment (ports 9000 and 9100).

## 1.0.30 - 2026-08-27

### Fixed

- 1.0.29 crashed at startup with `{app} constant before it was initialized`
  because the Aetherium Play folder check ran during `InitializeWizard`. That
  check now uses `{autopf}` / `{pf32}` and only reads `{app}` after it exists.

## 1.0.29 - 2026-08-27

### Fixed

- First-time setup treated InstallShield's `setup.exe` stub exit as "the game
  is installed," then opened a folder picker that defaulted to Aetherium Play
  under Program Files. Players who accepted that default got
  `Runtime error (at 35:808)`. Setup now waits for the original wizard, tells
  the player not to pick the Aetherium Play folder, and will launch the 2004
  installer again if `client.exe`, `portal.dat`, and `cell.dat` never appear.
- The Dark Majesty archive is about 230 MB. Status text now says a slow
  connection can take several minutes so the download is not mistaken for a
  hang or a finished install.

## 1.0.28 - 2026-08-18

### Fixed

- Open panels that rewrite unchanged numbers hitch because those writers
  still call `ClearAllText`. 1.0.28 skips that rebuild when the integer is
  already on the widget: `TextRegion::SetInt` (signed and unsigned) compares
  glyphs to `%d`/`%u` without calling `GetText`, `StatRegion::SetInt` skips
  unchanged total-XP comma labels, `InfoBox::SetAvailable` skips the
  unchanged unassigned-XP number and its static label while still running
  `SetParent`, and `AllegPanel::SetXPChange` skips unchanged allegiance
  numbers. Global `TextRegion::SetText` stays stock so launch matches 1.0.27.
  Buff-duration skipping and DDD drain hooks are unchanged.

## 1.0.27 - 2026-08-18

### Fixed

- 1.0.26 still prevented the client from opening for updater installs. The
  global `TextRegion::SetText` and `AllegPanel::SetXPChange` hitch skips are
  no longer installed. Buff-duration skipping through `SpellRegion::Update`
  remains. DDD drain hooks are unchanged.

## 1.0.26 - 2026-08-18

### Fixed

- The client failed to open after the XP-label hitch skip. `TextRegion::SetText`
  is thiscall, and the skip path called `GetText` (which clobbers `ecx`) before
  jumping into a trampoline that still did `mov esi, ecx` / `call ClearAllText`.
  The first real label update during UI bring-up therefore ran `ClearAllText` on
  a garbage object. 1.0.26 restores the original TextRegion in `ecx` before that
  fallthrough. The hitch skip is unchanged.

### Added

- Process-local skip of unchanged buff/debuff `m:ss` duration labels
  (`SpellRegion::Update`).
- Process-local skip of unchanged XP and allegiance number labels
  (`TextRegion::SetText` when the glyphs already match, and
  `AllegPanel::SetXPChange` visuals for sworn characters).

These hooks stay in the launched process only. The launcher still does not
patch `client.exe` or DAT files on disk. DDD writer drain hooks are unchanged
from 1.0.25.

## 1.0.25 - 2026-08-02

- Extends the launcher patch for faster DDD updates.
- Adds optional `--game-install` pinning without changing the normal player
  install path.
