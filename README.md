# PCBSJS

A BepInEx 5 mod for **PC Building Simulator** (`Unity 2018.4.16`, `.NET Framework 3.5` / Mono).  
Previously split into a C# JSON dumper + external HTML calculator (`pcbsjs.html`), now being migrated into an in-game C# mod with native UI and hot-reloading.

---

## Key Paths

### Repository Layout
- **Project / Solution:** `PCBSJS.csproj`, `PCBSJS.sln`
- **Mod entry point:** `Plugin.cs`
- **MP3 ID3v2 playback patch:** `Mp3Id3SkipPatch.cs`
- **Deploy script:** `deploy.bat` (auto-runs on `PostBuild`, loads paths from `.env`, copies both `PCBSJS.dll` and `PCBSJS.pdb`)
- **Environment config:** `.env.example` (committed empty template) → copy to `.env` (gitignored) and set `PCBS_GAME_DIR`
- **Legacy HTML calculator (feature reference):** `pcbsjs.html`
- **Game assembly references:** Resolved automatically from `%PCBS_GAME_DIR%\PCBS_Data\Managed\` (or local `Assembly-CSharp-firstpass.dll` / `UnityEngine.UI.dll` copies if present; both are gitignored)

### Game & BepInEx Installation
*(Let `<GameDir>` be your PC Building Simulator installation folder, e.g., `<SteamLibrary>\steamapps\common\PC Building Simulator`.)*
- **Managed game assemblies:** `<GameDir>\PCBS_Data\Managed`
  - Main game logic: `Assembly-CSharp-firstpass.dll`
  - Secondary assembly: `Assembly-CSharp.dll`
- **BepInEx version:** `5.4.23.6` (`win_x64`)
- **BepInEx plugins (static):** `<GameDir>\BepInEx\plugins`
  - Contains `ScriptEngine.dll` (`BepInEx.Debug r11.2`) for hot-reloading.
- **Hot-reload deploy target:** `<GameDir>\BepInEx\scripts`
  - Must contain **both** `PCBSJS.dll` and `PCBSJS.pdb` (ScriptEngine r11.2 loads with `ReadSymbols = true` and throws `SymbolsNotFoundException` if `.pdb` is missing).
- **BepInEx configs:**
  - `<GameDir>\BepInEx\config\BepInEx.cfg` (`[Logging.Console] Enabled = true`)
  - `<GameDir>\BepInEx\config\com.bepis.bepinex.scriptengine.cfg`

### Runtime Logs
- **BepInEx log:** `<GameDir>\BepInEx\LogOutput.log`
- **Unity log (uncaught Mono / ScriptEngine exceptions):** `%USERPROFILE%\AppData\LocalLow\The Irregular Corp\PC Building Simulator\output_log.txt`

---

## Build, Deploy & Hot-Reload Workflow

0. **One-time setup:**
   Copy `.env.example` to `.env` and set `PCBS_GAME_DIR` to your PC Building Simulator installation folder (and optionally `PCBS_DEPLOY_DIR` to override the deploy target). `.env` is gitignored.

1. **Build & deploy:**
   ```powershell
   dotnet build PCBSJS.csproj
   ```
   - Compiles `bin\Debug\net35\PCBSJS.dll` + `PCBSJS.pdb` and runs `deploy.bat` to copy both into `%PCBS_GAME_DIR%\BepInEx\scripts\` (or `%PCBS_DEPLOY_DIR%`).
   - To compile without deploying (e.g., in a sandbox): `dotnet build PCBSJS.csproj -p:DeployOnBuild=false`
2. **Hot-reload in-game:**
   - Press **`F6`** in-game (ScriptEngine reload key) — no game restart needed.
   - **Important:** Do not bind `F6` in the mod.
3. **Hot-reload hygiene:**
   - Always call `_harmony?.UnpatchSelf()` in `OnDestroy()`.
   - Tear down any created `GameObject`s, UI state, and cancel any background worker threads in `OnDestroy()`.

### Current In-Game Hotkeys
- **`F8`** — Toggle PCBSJS overlay window
- **`F6`** — Hot-reload mod via ScriptEngine
- **`F1`** — Inventory sort: Default
- **`F2`** — Inventory sort: Newest first
- **`F3`** — Inventory sort: Price ascending
- **`F4`** — Inventory sort: Price descending

### Implemented Patches
- **Inventory Sorting (`InventorySortPatch` in `Plugin.cs`):** Postfix on `CareerStatus.GetInventory` to sort inventory by Default, Newest First, Price Ascending, or Price Descending.
- **User MP3 Playback Fix (`Mp3Id3SkipPatch` in `Mp3Id3SkipPatch.cs`):** Prefix on `Crosstales.Radio.RadioPlayer.readStreamLegacy` for `file://` URLs. Skips leading ID3v2 tag headers (such as large embedded `APIC` album art) before feeding the 512 KB `MemoryCacheStream`, working around `CTNAudio.dll`'s broken `Id3v2Tag` parser (which fails to skip tag bodies and causes `Mp3FileReader` to misread cover-art bytes as invalid MP3 frames). Also opens local paths directly via `File.OpenRead` (preventing `Uri` issues with `#`/`%` in filenames) and sleeps briefly on EOF instead of busy-spinning.

---

## Decompiling Game Code

`ilspycmd` is installed as a global .NET tool. To decompile the main game assembly to a folder:

```powershell
ilspycmd -p -o <output_dir> -r "<GameDir>\PCBS_Data\Managed" "<GameDir>\PCBS_Data\Managed\Assembly-CSharp-firstpass.dll"
```

Key game classes for scoring, compatibility, jobs, and inventory:
- `ComputerSave` (`Get3dMarkScore`, `Get3dMarkCPUScore`, `Get3dMarkGPUScore`, `GetMemoryChannels`, `GetPeakConsumption`, `GetCPULoadInternalTemp`, `IsUpgraded`)
- `BiosConfig` (`SetRAMClock`, `GetRAMSpeed`, `GetCPUSpeed`, `Update`)
- `PartDesc`, `PartDescCPU`, `PartDescGPU`, `PartDescRAM`, `PartDescMotherboard`, `PartDescPSU`, `PartDescCooler`, `PartDescCase`, `CpuSocketExt`
- `CareerStatus`, `PartsDatabase`, `Job`, `ProgramRequirementsDesc`, and `*Objective` subclasses (`BenchmarkScoreObjective`, `CanPlayObjective`, `UpgradePartObjective`, `RamObjective`, `DoubleGPUObjective`, `UseBrandObjective`, `AllNewPartsObjective`, `MeetBudgetObjective`)
- Live constants: `HeatConstants`, `OverclockConstants`, `CareerConstants`
