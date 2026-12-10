# DEDUCER

A Windows app for browsing the files of your own detective game install: tables, text, 3D models, animations, cutscenes, videos and sound, plus what each patch changed.

**[ภาษาไทย](../README.md)** · [Changelog](CHANGELOG.md) · [Architecture](ARCHITECTURE.md) · [Auto Pipeline & Locked Index](LOCKED_AND_AUTO_PIPELINE.md)
## Prototype (only support 1game for now)
> [!IMPORTANT]
> - This is a fan project. It is not affiliated with the game's developer or publisher.
> - The app is **read-only**. It never changes game files and never touches the running game or its anti-cheat.

## Pages

| Page | Use |
|---|---|
| Home | Beginner-friendly landing page that auto-detects the install, scans containers, validates keys, and runs checkpointed extraction with Pause/Resume/Cancel |
| Library | Browse extracted and verified outputs (`EXTRACTED_VERIFIED` / `EXTRACTED_UNVERIFIED`) separately from locked paths |
| Needs attention | Inspect locked packs, search/filter the Known Asset Index (`57,568` paths), import `locked_known_names.tsv`, and add authorized keys |
| Files | Search, preview and export files, and see which patch each came from |
| Tables & text | Read the game's data tables, and its text in 13 languages |
| Patch diff | See row by row what each patch added, removed or changed |
| Protocol | Search the commands and message definitions used with the server |
| Models | View characters with their weapons and items, play animations, move and resize every bone including the face, save poses, export glTF |
| Timeline | Play cutscenes with voice, music and sound effects, through the game camera or a free camera. Scenes the game plays are kept apart from their parts, with the sound each has. Export to MP4 video with sound |
| Videos | Play cutscene videos with their voices (the game's video files are silent) |
| Sound | Listen to sound effects, music and voice lines in 4 languages |
| Diagnostics | Inspect container metadata, Key GUID mappings, pipeline history, redacted logs, and export diagnostic reports |

## System Requirements

The recommended column follows the machine DEDUCER is developed and tested on (Windows 11, Ryzen 5 5600, 32 GB RAM, RTX 5060 Ti 16 GB, NVMe SSD, 4K display); the minimum column is an estimate, not tested on weaker machines.

| Item | Minimum (data and file pages) | Recommended (Timeline and World Scene) |
|---|---|---|
| OS | Windows 10 64-bit + WebView2 Runtime | Windows 11 64-bit |
| CPU | 4 cores (estimate) | 6 cores / 12 threads or more, e.g. Ryzen 5 5600 (test machine) |
| RAM | 8 GB (estimate) | 16 GB or more (test machine 32 GB; measured when opening the Cut020_H timeline: the app plus WebView2 peaked near 6.5 GB) |
| GPU | WebGL2 capable (estimate) | Discrete GPU, e.g. RTX 5060 Ti with 16 GB VRAM (test machine; smaller cards untested) |
| Disk | About 5 GB free, not counting the game (estimate) | NVMe SSD with 10 GB or more free, not counting the game: the converted-file cache trims itself to 3 GB (`DEDUCER_CACHE_MAX_MB` changes it) |
| Game | Silver Palace installed (packs total about 39 GB) and your own key | Same |
| Display | 1280x720 (estimate) | 1920x1080 or larger (test machine 3840x2160) |

Note: the first open of a Timeline scene waits for loading and shader preparation (tens of seconds up to about two minutes on the test machine); later opens are faster because of the cache. Blender and Unreal are not required (see Rendering Backends).

## Setup

### Quick Summary: What You Need

| Software | Required? | What happens if omitted | Download |
|---|---|---|---|
| Windows 10/11 + WebView2 Runtime | **Required** | App cannot open (included in Windows 11) | [WebView2](https://developer.microsoft.com/microsoft-edge/webview2/) |
| Silver Palace | **Required** | No game files to open | - |
| Game AES key | **Required** | Cannot decrypt encrypted packs (not included here) | - |
| [vgmstream](https://vgmstream.org) | Optional | App works normally, only silent | vgmstream.org |
| [Blender](https://www.blender.org/download/) 5.3 (recommended; 4.2+) | Optional | In-app 3D viewer works; offline **high-quality rendering** disabled | blender.org |
| Unreal Engine 5.4 | Optional (advanced) | Exports reconstruction bundles (`BLOCKED` for live UE render) | Epic Games Launcher |
| .NET 10 SDK + Node.js | Build from source only | Not needed for GitHub Releases | [.NET](https://dotnet.microsoft.com/download) · [Node.js](https://nodejs.org) |

**You need**
- Windows 10 or 11 with the WebView2 Runtime (included in Windows 11)
- The [.NET 10 SDK](https://dotnet.microsoft.com/download) and [Node.js](https://nodejs.org) (only if building from source)
- An installed copy of Silver Palace
- The game's AES key (not included here)
- For sound: [vgmstream](https://vgmstream.org) (`vgmstream-cli.exe`, can also be imported from `.zip` in Settings)
- For offline rendering: Blender 4.2+ / 5.3 (can be installed via winget in Setup Doctor)

**Without building:** download from the GitHub Releases page. .NET and Node.js are not needed.
- `DEDUCER-x.y.z-win-x64.msi` installs for the current user into `%LocalAppData%\Programs\DEDUCER`, with no administrator rights, shows install screens, and adds Start menu and desktop shortcuts. On first start the program asks for the game folder and the key.
- `DEDUCER-x.y.z-win-x64.zip` runs from any folder you can write to.

The first start makes `config/settings.json`. Fill in the values below and start it again. Uninstalling keeps settings, cache and output.

**Steps (building yourself)**
1. Copy `config/settings.example.json` to `config/settings.json`.
2. Fill in the values below.
3. Double-click `DEDUCER.bat`.

It builds itself the first time and opens at once after that. After changing code, run `DEDUCER.bat build`.

| Setting | Value |
|---|---|
| `game_dir` | The game folder (the one that contains `SilverPalace`) |
| `aes_key` | The AES key as 64 hex digits. The environment variable `DEDUCER_AES_KEY` works too |
| `key_from` | Instead of `aes_key`: path of a JSON file with `aes_keys.SilverPalace` |
| `audio_decoder` | Path of `vgmstream-cli.exe`. Without it the app still opens, only silent |
| `output_dir` | Where exports go (default `output`) |
| `blender_path` | Optional: path to `blender.exe` (auto-detected if empty) |
| `preferred_renderer` | Optional: `blender-native-gpu` or `unreal-native` |
| `unreal_engine_path` | Optional: UE 5.4 folder (e.g. `C:\Program Files\Epic Games\UE_5.4`) |
| `unreal_project_path` | Optional: `.uproject` file used for UE scene import |
| `default_render_width` / `default_render_height` / `default_render_samples` | Optional: render resolution & samples (default 1280×720, 24 samples) |
| `render_timeout_seconds` | Optional: timeout per render in seconds (30–1800, default 240) |

Git ignores `config/settings.json`, `output/` and `cache/`, so your key and anything taken from the game stay on your machine.
If `game_dir` or keys are not configured yet, the app still opens Home so you can pick the game folder once or import authorized keys securely (stored encrypted per-user via Windows DPAPI in `%LOCALAPPDATA%\Deducer\`).
The app refuses an output or cache folder inside the game folder.

## Rendering Backends (Blender / Unreal, Optional)

The built-in 3D viewer (three.js) works out of the box. For **offline high-quality renders** with Silver Palace toon/face-SDF/hair shaders, DEDUCER invokes an external renderer in a headless child process:
1. DEDUCER reads game assets into a renderer-independent `NormalizedSceneGraph` (`.glb`, `.png`, `scene_*.json`).
2. Launches `blender.exe --background` (or `UnrealEditor-Cmd.exe`) to render a PNG, then exits cleanly.

DEDUCER **does not bundle Blender or Unreal**; install them separately (Setup Doctor in **First-time setup** and **Settings** can detect them, install Blender via `winget`, or import a `vgmstream` `.zip`).

- **Blender (Recommended, 5.3 / min 4.2):** Auto-detected from `blender_path`, `DEDUCER_BLENDER_EXE`, Windows Registry, `Program Files\Blender Foundation\Blender *`, Steam, `%LocalAppData%\Programs`, and `PATH`.
- **Unreal Engine 5.4 (Advanced):** Auto-detected from `unreal_engine_path`, `DEDUCER_UE54_DIR`, `C:\Program Files\Epic Games\UE_5.4`, `D:\Epic Games\UE_5.4`, and Epic Registry. Requires **Python Editor Script Plugin**. Without UE 5.4 installed, DEDUCER exports `UnrealSceneManifest.json` bundles and reports live rendering as `BLOCKED` (live UE 5.4 execution has not yet been tested on a host with UE 5.4 installed).

## Shortcuts

**Camera** (Models and Timeline)

| Input | Action |
|---|---|
| Left drag / middle drag / wheel | Orbit / pan / zoom |
| Hold right button + `W` `A` `S` `D` `Q` `E` | Fly (the wheel changes speed while flying) |
| `F` | Frame the character |
| `L` | Lock the camera to the character |
| `Home` | Back to the start view |
| `Alt+Z` | Previous camera view |
| `Numpad 1` `3` `7` `9` | Front / right / top / back |

**Models:** `W` move · `E` rotate · `R` scale · `Esc` deselect bone · `Space` play/pause · `Ctrl+Z` undo · `Ctrl+Y` redo

**Timeline:** `Space` play/pause · `X` large picture · `Ctrl+Z` / `Ctrl+Y` undo/redo seeking and hiding tracks

Shortcuts work with any keyboard layout.

## MCP server for AI assistants

An MCP server lets an assistant such as Claude Code read the game data on your machine. No port is opened.

```
dotnet build src/Deducer.Mcp -c Release
claude mcp add deducer -- "<project folder>\src\Deducer.Mcp\bin\Release\net10.0\Deducer.Mcp.exe"
```

Tools: `status`, `find`, `table`, `text`, `patch`, `proto`, `info`, `export`.
Replies are short text with a length limit. Large results are written to `output/` and only the path is returned.

## Limits

- Only unlocked files open. Most scenery, characters and sound of later chapters are in locked packs.
- Colours and light differ from the game: its shaders cannot run outside it, so standard materials are used. Parts with no known colour are grey.
- Hair and cloth do not swing by themselves, but their bones can be posed.
- Cutscenes lack scenery, lights and effects that are locked or not supported. Missing files are listed beside the picture.
- Cutscene sound belongs to the cutscene's main file (ending in `MAINSEQ`); a shot opened on its own is silent. Sound in locked packs shows as dashed bars. Dialogue subtitles are locked, so there are none yet.
- In the game, cutscene music follows live sound states. The app plays the `Mus_` track named after the state; when that track is locked or missing there is no music, and changes may not land exactly where the game makes them.
- ImageSharp 3.1.12 has known vulnerabilities, and CUE4Parse-Conversion does not allow a fixed version yet. Only open files from your own install.

## Development

```
dotnet test
cd web && npm run build && npm run test:mock
src\Deducer.App\bin\Release\net10.0-windows\Deducer.exe --selftest <picture folder>
```

- Backend: C# (.NET 10) with [CUE4Parse](https://github.com/FabianFG/CUE4Parse) for Unreal files.
- Frontend: React, TypeScript, Tailwind and three.js inside WebView2, with no local port.
- Tests use synthetic files only; no game is needed.
- Structure and API: [ARCHITECTURE.md](ARCHITECTURE.md), [EXTENDING.md](EXTENDING.md), [ADR-001-MULTI-ENGINE-RENDERING.md](ADR-001-MULTI-ENGINE-RENDERING.md), and [LOCKED_AND_AUTO_PIPELINE.md](LOCKED_AND_AUTO_PIPELINE.md).

## Roadmap & Contributing (PRs Welcome)

| Horizon | Area | Status / Next Work |
|---|---|---|
| **Near-term** | Setup Doctor & UX | Tool discovery (`ToolLocator`), winget Blender install, `vgmstream` `.zip` import, and `scripts/` release bundling implemented; UI wiring for offline render triggers and clean-machine MSI testing remain. |
| **Mid-term** | Live UE 5.4 Validation | `UnrealRendererBackend` and `scripts/ue54_scene_importer.py` are ready, currently `BLOCKED` pending a host with UE 5.4 installed. |
| **Mid-term** | World & Shader Fidelity | Multi-ring World Partition / Landscape recovery, `FrontHair OpacityBrow` EEVEE approximations, and Niagara VFX fidelity. |
| **Long-term** | Multi-Game `GameProfile` & Unity | Decouple Silver Palace specifics into a `GameProfile` abstraction and build/validate `UnityAssetAdapter` + `UnityRendererBackend` (`NotValidated`). |

**PR Rules:** Never commit AES keys, game assets, screenshots, or `config/settings.json`; keep game folders strictly read-only; run `dotnet test` and `cd web && npm run build && npm run test:mock` before submitting. See [EXTENDING.md](EXTENDING.md).

## License

[AGPL-3.0](../LICENSE), for the code in this repository only. It does not cover any game files or data, which belong to their owners.
