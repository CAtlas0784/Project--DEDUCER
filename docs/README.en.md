# DEDUCER

A read-only viewer for a local Silver Palace install on Windows. It never changes game files and never touches the running game or its anti-cheat.

[ภาษาไทย](../README.md) · [Changelog](CHANGELOG.md) · [Private server handoff](PS_HANDOFF.md) · [Architecture](ARCHITECTURE.md)

## Pages

| Page | Use |
|---|---|
| Files | Search, preview, export, and see which patch a file came from |
| Locked packs | See which packs cannot be opened |
| Tables & text | Game tables, and text in 13 languages |
| Patch diff | What each patch added, removed or changed |
| Protocol | Search commands and message definitions |
| Models | View characters, play animations, move bones and faces, save poses, export glTF |
| Timeline | Play cutscenes with voice, music and sound effects, with the game camera or a free camera |
| Videos | Play cutscene videos with the voices of their dialogue (the video files are silent) |
| Sound | Listen to sound events and voice lines in every readable language |

## Start

You need Windows 10/11, the [.NET 10 SDK](https://dotnet.microsoft.com/download), [Node.js](https://nodejs.org), an installed game, and the WebView2 Runtime (included in Windows 11).

1. Copy `config/settings.example.json` to `config/settings.json`.
2. Set `game_dir` to the folder that contains `SilverPalace`.
3. Give the AES key in one of three ways: environment variable `DEDUCER_AES_KEY`, `aes_key`, or `key_from` (path of a JSON file with `aes_keys.SilverPalace`).
   - For sound, set `audio_decoder` to `vgmstream-cli.exe`. When `key_from` points at Audio Diff's settings, its decoder is used. Without one the app still opens, only silent.
4. Double-click `DEDUCER.bat`. It builds the first time. After code changes run `DEDUCER.bat build`.

No key is included. Git ignores `config/settings.json`, `output/` and `cache/`.

## Keys on the Models page

`E` rotate, `W` move, `R` scale, `Space` play or pause, `Ctrl+Z` undo, `Ctrl+Y` redo, `Esc` deselect.

## MCP server for AI assistants

```
dotnet build src/Deducer.Mcp -c Release
claude mcp add deducer -- "<project folder>\src\Deducer.Mcp\bin\Release\net10.0\Deducer.Mcp.exe"
```

Tools: `status`, `find`, `table`, `text`, `patch`, `proto`, `info`, `export`. Replies are short text with a length limit. Large results go to `output/` and only the path is returned. No port is opened.

## Limits

- Only unlocked files open.
- Colours and light differ from the game, because standard materials are used. Parts with no known colour are grey.
- Hair and cloth do not swing by themselves.
- Cutscenes lack scenery, lights and effects that are locked or not supported. Missing items are listed.
- Cutscene sound comes from the dialogue tied to the timeline. Only the first chapter is readable; the rest is in locked sound packs (shown dashed). Dialogue subtitles are locked too.
- In the game, cutscene music is mixed live from Wwise states. The app plays the first file of that state, so it may differ.
- ImageSharp 3.1.12 has known vulnerabilities. CUE4Parse-Conversion does not allow a fixed version yet. Only open files from your own install.

## Development

```
dotnet test
cd web && npm run build && npm run test:mock
src\Deducer.App\bin\Release\net10.0-windows\Deducer.exe --selftest <picture folder>
```

One rule is left for you to write: which row differences count as real changes (`src/Deducer.Core/Patches/RowDiff.cs`).
