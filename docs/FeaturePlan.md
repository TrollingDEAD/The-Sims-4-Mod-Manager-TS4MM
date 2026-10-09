# Feature Plan: Sims 4 Mod Manager as "one tool for everything"

Goal: bring together every tool and manual chore that Simmers regularly need while modding, in a
single program - without Sims 4 Studio, Tray Importer, Mod Conflict Detector, Better Exceptions, Mod
Hound, CurseForge or clean-up scripts on the side.

Basis: research in forums and community sites (sources at the end) and a comparison with real data
from a Sims 4 folder (Options.ini, GameVersion.txt, lastException files).

---

## Inventory: what already exists

| Area | Already in the tool |
|---|---|
| Mods | Scanning, enabling/disabling, profiles, search/filters |
| Conflicts | Detection at resource and script level, identical duplicates ignored, suggested solutions, package editing |
| Library | Tray entries, CC detection, export, installation (ZIP/RAR/7z), cleaning up misplaced files |
| Safety | Change journal with undo for all file actions (except cache clearing, which is regenerable), ZIP backup of Tray/Saves/Mods |
| Folders | Detection in every game language and OneDrive, warning for mod files outside `Mods` |

The new features build on this. Every feature that changes files goes through the change journal and
can therefore be undone.

---

## A. Diagnosis & troubleshooting

### A1 Error log analysis *(replaces: reading logs by hand, partly Better Exceptions)*
**Problem:** "Last Exception" reports are the most common forum question. The files sit in the game
folder as `lastException_*.txt`, `lastUIException_*.txt`, `lastCrash_*.txt`, `MC_LastException.html`
(MCCC) or `BE-ExceptionReport`, and are unreadable for laypeople (XML with an HTML-encoded Python
traceback).

**Feature:**
- List all logs: date, kind (exception/UI/crash/desync), game version from `buildsignature`.
- Present the traceback readably and **attribute the culprit**:
  - Paths like `Mods\XYZ.ts4script\module.py` → directly the script mod.
  - Python module names → via the existing script-module index to the `.ts4script`.
  - Object/tuning names (e.g. `object_bedDoubleSC_01`) → via name maps (`0x0166038C`) and the
    packages' object definitions to the CC file.
- Group identical errors ("12× the same error").
- **Recognize old logs:** if the error was written under an older game version than the current one
  (`GameVersion.txt`), it is usually obsolete. Example from the test data: error from 1.121, the game
  has since moved on to 1.126.
- Straight from the error: "Disable suspect mod" and "Clean up old logs".

**Technique:** XML parser + regex over the traceback, existing indexes (script modules, package
resources).
**Effort:** medium · **Benefit:** very high

### A2 50/50 assistant *(replaces: the manual 50/50 method)*
**Problem:** The standard method recommended in all forums: remove half of the mods, test, repeat. No
tool takes this off your hands, because only the player can see in the game whether the error still
occurs.

**Feature:** A guided flow that handles the switching:
1. Describe the error (optionally with a reference to an error log).
2. The tool disables half of the active mods. Files that belong together stay together: script mod +
   package, mesh + recolors, entries from the same folder.
3. Start the game, test, click "Error still there? Yes/No" in the tool.
4. Repeat until only the culprit is left. Progress survives restarts of the app and the PC.
5. At the end: show the culprit, everything else is enabled again.

After roughly 11-12 rounds the culprit is found among 2,266 mods. Every step is in the journal.
**Effort:** medium · **Benefit:** very high

### A3 Patch detection *(replaces: EA forum lists "Broken and Updated Mods", partly Mod Hound)*
**Problem:** After every game update, script mods and tuning overrides break. The community maintains
lists for this by hand.

**Feature:**
- Compare `GameVersion.txt` on every start → notice "Game was updated from 1.125 to 1.126".
- List of **at-risk mods:** script mods and packages with tuning/SimData whose file is older than the
  patch.
- One-click profile "Safe mode after patch": script mods and tuning mods off, CC stays on.
- Link to the current EA forum thread "Broken and Updated Mods" for the version.

**Effort:** low · **Benefit:** high

### A4 Game settings in `Options.ini` *(replaces: searching in the game menu)*
**Problem:** After patches the game often disables mods. "Mods are not loading" is one of the top
questions.

**Feature:** Display and toggle `modsdisabled`, `scriptmodsenabled` and `showmodliststartup` (the CC
list at startup lengthens load time according to the forums). A clear warning appears when mods are
switched off in the game. Writing only while the game is closed and via the journal.
**Effort:** low · **Benefit:** high

### A5 Wrong and broken files *(replaces: ModFix, Mod Folder Cleaner, partly Mod Conflict Detector)*
- **Detect Sims 2/3 files:** TS2 uses DBPF 1.x, TS3 DBPF 2.0, TS4 DBPF 2.1. According to the forums,
  TS3 CC in the Mods folder often makes the game crash even before the main menu. Also
  `.sims3pack`/`.sims2pack`.
- Empty (0 byte) and truncated files, packages without resources.
- Clutter in the Mods folder: `.txt`, `.jpg`, `.url`, `Thumbs.db`, empty folders. Default: move to a
  subfolder, deleting as an option.

**Effort:** low · **Benefit:** high

### A6 Folder rules & file names *(replaces: troubleshooting checklists)*
- `.ts4script` deeper than **1 subfolder** → not loaded (the community's most important folder rule).
- `.package` deeper than **5 subfolders** → not loaded.
- Windows path length over 260 characters, special characters in file names (the forums recommend
  removing them).
- `Resource.cfg` missing or modified → regenerate with the default content.
- Each with "Fix automatically": move files up or rename, via the journal.

**Effort:** low · **Benefit:** high

### A7 OneDrive check
**Problem:** Many posts in the EA forums revolve around OneDrive. The game only reads the local copy;
"Files On-Demand" leaves mods as placeholders in the cloud.

**Feature:** Detect whether the game folder lives in OneDrive. Count online-only placeholders via the
attributes `RECALL_ON_DATA_ACCESS`/`OFFLINE`. Offer "Keep on this device" or instructions for moving
it. Warning if OneDrive is full.
**Effort:** low · **Benefit:** medium-high

### A8 Game running? + clear cache
- If `TS4_x64.exe` is running, actions that change files are blocked or a warning is shown (otherwise
  renaming fails).
- **Clear cache:** `localthumbcache.package`, `cachestr`, `onlinethumbnailcache` - the standard chore
  after every mod change. Automatic notice when mods have changed since the last clearing. Optional:
  automatically before every game launch.

**Effort:** low · **Benefit:** high

---

## B. CC management

### B1 CC catalog with preview images *(replaces: CurseForge view, S4S search)*
**Problem:** Mod lists only show file names like `yooniesimImperfectionTeethSetMergedRandom`.

**Feature:** Preview images straight from the packages. CAS thumbnails (`0x3C1AF1F2`) and Build/Buy
thumbnails (`0x3C2A8647`, `0x5B282D45`) are JPEG/PNG with an alpha block, so they can be decoded -
unlike the encrypted Tray images. Plus names from CAS parts, catalog entries and string tables. Tile
view with filters (hair, clothing, makeup, furniture, build …) as well as age and gender from the CAS
flags.
**Effort:** medium-high · **Benefit:** very high

### B2 Automatic categorization & folder sorting *(replaces: manual sorting, "Mod Manager")*
- Classify each file by content: CAS, build/buy, gameplay tuning, script, sliders/presets, poses,
  default replacement.
- Creator from naming conventions (`[Creator]`, `Creator_`) and package metadata.
- "Sort Mods folder": preview of the target structure (e.g. `Mods\CAS\Hair\<Creator>`), respects the
  depth rules from A6, executed via the journal.

**Effort:** medium · **Benefit:** high

### B3 Missing meshes & orphaned recolors *(replaces: S4S search, Tray Importer tricks)*
**Problem:** A classic in the forums: recolor installed, mesh missing → invisible CC. CAS parts
reference their geometry by resource key; object recolors reference the model.

**Feature:** For each recolor, check whether the referenced mesh is present in the mods or in the game
(the latter needs C1). Show "Recolor without mesh" with the name of the mesh being looked for.
**Effort:** medium · **Benefit:** high

### B4 Dependencies *(replaces: Mod Hound "Missing requirements", CurseForge dependencies)*
- Detect known libraries that other mods depend on (S4CL, XML Injector, Lot 51 Core Library …), based
  on module names in `.ts4script` and tuning references.
- "Mod X needs Y, Y is missing/disabled". When disabling a library, warn which mods depend on it.

**Effort:** medium · **Benefit:** high

### B5 Merge / unmerge *(replaces: Sims 4 Studio "Merge Packages")*
- Combine many small CC files into one package. The community limits (max. ~500 files or 2 GB,
  preferably smaller packages) are respected.
- **Unmerge:** the S4S merge manifest (`0x7FB6AD8A`) lists the original files → split merged packages
  apart again, e.g. to remove part of them.
- Note from the forums: merging shortens load times but does not make the game faster. That is
  communicated honestly.

**Technique:** The existing DBPF writer is extended from "without" to "from several".
**Effort:** medium · **Benefit:** medium

### B6 Package tools *(partial replacement for S4S batch fixes)*
- Remove duplicate resources within a package.
- Compress uncompressed resources (saves storage).
- Remove empty packages or packages consisting only of metadata.
- Package content view (resource list, types, sizes) for advanced users.

**Effort:** medium · **Benefit:** medium

### B7 Storage analysis
Largest mods, distribution by category and creator, space wasted by duplicates and uncompressed data.
Presented as a tile or treemap view.
**Effort:** low · **Benefit:** medium

### B8 Notes, tags & origin *(replaces: "Mod Manager" notes, Excel lists)*
Per mod: note, custom tags, download link, creator link, "Why installed?".
Stored outside the Mods folder, bound to the file ID.
**Effort:** low · **Benefit:** medium

---

## C. Game integration

### C1 Game installation & base-game index *(foundation for several features)*
- Find the installation folder via registry, EA app or Steam, plus installed expansions
  (`EP*`, `GP*`, `SP*`, `FP*`).
- Read the resource indexes of the game packages (indexes only, as with the mods) and cache them.

**Enables:**
- **Detecting default replacements and tuning overrides:** mods that replace game resources - the
  biggest risk after patches (A3).
- Reliable checking of **missing meshes** (B3).
- **Missing CC in Tray entries:** references that exist neither in the mods nor in the game belong to
  CC that is missing. This closes today's gap in the library.
- **Required packs** for Tray entries and CC. The Tray Importer shows this.

**Effort:** high · **Benefit:** very high

### C2 Saves *(new, no tool does this conveniently)*
- List saves (`saves\Slot_*.save`, also DBPF) with date, size and household names.
- **Which CC does a save use?** Same technique as the Tray CC detection.
- **Warning before disabling:** "This mod is used in the save 'Miller Family'."
- Back up and restore individual saves and manage the `.ver0`-`.ver4` versions.

**Effort:** medium · **Benefit:** high

### C3 Play with profile
"Play" button: apply profile → clear cache (A8) → start the game (EA app/Steam/exe). After the game
ends, automatically evaluate new error logs (A1) and optionally back up the saves.
**Effort:** low-medium · **Benefit:** high

---

## D. Downloads, updates & security

### D1 Watch the download folder
New `.package`/`.ts4script`/archives in the Windows Downloads folder → notification "Install in
Sims 4?" using the existing installer (preview, duplicate check, journal).
**Effort:** low · **Benefit:** high

### D2 Update check *(partly replaces the CurseForge app, Mod Hound)*
- **CurseForge:** The official API (with a key) offers versions, dependencies and downloads. Mods can
  be recognized via file fingerprints, updates installed with one click.
- **Other sources** (Patreon, Tumblr, own sites): no automatic matching possible. Instead the stored
  download link (B8) and the patch warning (A3).
- **Export the mod list** (text/CSV/HTML) for Mod Hound, Discord support or friends.

**Effort:** high (CurseForge) / low (export) · **Benefit:** high

### D3 Malware protection for script mods *(replaces: ModGuard by TwistedMexi)*
After known incidents of malicious code in mods, TwistedMexi released ModGuard. We statically scan
`.ts4script` archives for suspicious patterns:
- `subprocess`, `os.system`, `ctypes`, network access (`urllib`, `socket`, `requests`).
- `exec`/`eval` on decoded data, embedded `.exe`/`.dll`.

The result is a warning, not a verdict: some legitimate mods (e.g. with an update check) access the
network. Installed scripts are checked on installation and during scans.
**Effort:** medium · **Benefit:** high

---

## E. Convenience

- **E1 Change comparison:** "What has changed since yesterday / since the last time I played?"
  (new, removed and changed files) - from snapshots and the journal.
- **E2 Global search** across mods, CC names, library and saves.
- **E3 Automatic backup** of saves and Tray before every game launch or on a schedule, with retention
  rules.
- **E4 English interface**, so the tool can be shared in international forums and Discords.
- **E5 Setup wizard** on first start: check folders (incl. OneDrive), enable mods in `Options.ini`,
  first backup, overview of problems.
- **E6 "Health check" overview:** a start page that summarizes all checks (A1-A8, B3, B4, D3):
  "3 problems, 2 fixable automatically".

---

## Prioritization

**Tier 1 - quick wins (each low effort, high benefit):** ✅ implemented ("Overview" tab)
A4 Options.ini · A5 wrong/broken files · A6 folder rules · A7 OneDrive · A8 game running + cache ·
A3 patch detection · D2 mod list export · E6 health check as the framework

**Tier 2 - the big everyday helpers:** ✅ implemented ("Diagnostics" and "Saves" tabs, "Play" button)
A1 error log analysis · A2 50/50 assistant · C3 play with profile · D1 download monitoring ·
C2 saves · B4 dependencies · D3 malware protection

**Tier 3 - catalog & depth:** ✅ implemented ("Catalog" and "Storage" tabs, "Sort …", notes, "What has changed?", global search, automatic backup, setup wizard, English interface)
B1 CC catalog with preview images · B2 sorting · B7 storage · B8 notes · E1-E5

**Tier 4 - game index & online:** ✅ implemented ("Game" and "Updates" tabs, "Merge …", mod details → "Contents", required packs and missing CC in the library)
C1 base-game index (then B3, missing Tray CC, default replacements) · B5 merge/unmerge ·
B6 package tools · D2 CurseForge integration
*Limits:* For some patches now, game tuning has been stored as a binary block - tuning overrides are
therefore detected via SimData key and EA-typical ID/name (an estimate). Missing CC is only checked
for households; the game stores lots and rooms compressed (only "at least" figures for packs there).
CurseForge needs the user's own API key.

---

## Deliberately not planned

- **Creating CC yourself** (editing meshes, creating recolors, painting textures): this remains the
  domain of Sims 4 Studio and Blender. Rebuilding it would be huge and is hardly needed by players, as
  opposed to creators.
- **Fully automatic troubleshooting without the player:** the forums rightly stress that no tool sees
  what happens in the game. Hence the guided 50/50 assistant instead of false certainty.
- **Preview images of the library:** the format of the Tray images is encrypted and undocumented.

---

## Sources

- [SnootySims – Alternatives to the Mod Conflict Detector](https://snootysims.com/wiki/sims-4/the-sims-4-mod-conflict-detector/)
- [Pro Game Guides – Mod Conflict Detectors](https://progameguides.com/sims-4/sims-4-best-mod-conflict-detectors/)
- [Mod The Sims – Mod Conflict Detector](https://modthesims.info/d/561550/mod-conflict-detector-update-03-03-2018.html)
- [Simularity – Finding conflicts](https://simularity.cc/articles/finding-conflicts/) · [Finding broken CC with the Tray Importer](https://simularity.cc/articles/find-broken-cc/)
- [Lumpinou – TS4 Mod Hound](https://lumpinoumods.com/2024/11/06/ts4-mod-hound-mod-checker-tracker-for-mod-users/)
- [SnootySims – Better Exceptions](https://snootysims.com/wiki/sims-4/better-exceptions-by-twisted-mexi/)
- [GGRecon – Last Exception and the 50/50 method](https://www.ggrecon.com/guides/sims4-how-to-fix-last-exception-error/)
- [Sacrificial Mods – Understanding Last Exception reports](https://sacrificialmods.com/understanding-last-exception-error-reports.html) · [MCCC Troubleshooting](https://deaderpool-mccc.com/troubleshooting.html)
- [EA Forums – Broken and Updated Mods, Patch 1.127](https://forums.ea.com/discussions/the-sims-4-mods-and-custom-content-en/old-broken-and-updated-sims-4-mods-and-cc-patch-1-127-august-25-2026/13670124)
- [Sims 4 Studio – Batch Fix Information](https://sims4studio.com/thread/37124/batch-fix-information) · [Merge Packages](https://sims4studio.com/thread/402/merge-packages-using-sims-studio?page=10)
- [EA Forums – Does merging packages make Sims run better?](https://forums.ea.com/discussions/the-sims-4-general-discussion-en/does-merging-packages-make-sims-run-better/305339) · [Steam guide on merging](https://steamcommunity.com/sharedfiles/filedetails/?id=2153837001)
- [Sims After Dark – Organizing the Mods folder](https://simsafterdark.com/diy-troubleshooting-library/how-to-organize-your-mods-folder/) · [Kemzima – Folder rules](https://kemzimamods.com/how-to-organise-your-sims-4-mods-folder/)
- [EA Forums – CC not showing up (localthumbcache)](https://forums.ea.com/discussions/the-sims-4-mods-and-custom-content-en/re-cc-not-showing-up-in-game/11752299)
- [EA Forums – Mods don't work with OneDrive](https://forums.ea.com/discussions/the-sims-4-technical-issues-pc-en/why-doesnt-mods-work-in-onedrive-sims4/11777696)
- [Mod The Sims – TS3 CC in the TS4 folder](https://modthesims.info/t/541781) · [TheSimsTree – Missing meshes](https://thesimstree.com/en/blog/the-sims-tips/sims-4-mesh-guide-why-cc-disappears-and-how-to-fix-missing-meshes.html)
- [ModFix](https://missyai87.itch.io/modfix) · [Sims 4 Mod Folder Cleaner](https://squishy-taco.itch.io/sims-4-mod-folder-cleaner-pc-tool)
- [SnootySims – CurseForge Mod Manager](https://snootysims.com/news/curseforge-mod-manager-for-the-sims-4/) · [TwistedMexi (ModGuard)](https://twistedmexi.com/)
