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

## Setup

**You need**
- Windows 10 or 11 with the WebView2 Runtime (included in Windows 11)
- The [.NET 10 SDK](https://dotnet.microsoft.com/download) and [Node.js](https://nodejs.org)
- An installed copy of Silver Palace
- The game's AES key (not included here)
- For sound: [vgmstream](https://vgmstream.org) (`vgmstream-cli.exe`)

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

Git ignores `config/settings.json`, `output/` and `cache/`, so your key and anything taken from the game stay on your machine.
If `game_dir` or keys are not configured yet, the app still opens Home so you can pick the game folder once or import authorized keys securely (stored encrypted per-user via Windows DPAPI in `%LOCALAPPDATA%\Deducer\`).
The app refuses an output or cache folder inside the game folder.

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
- Structure and API: [ARCHITECTURE.md](ARCHITECTURE.md) and [LOCKED_AND_AUTO_PIPELINE.md](LOCKED_AND_AUTO_PIPELINE.md).

## License

[AGPL-3.0](../LICENSE), for the code in this repository only. It does not cover any game files or data, which belong to their owners.
