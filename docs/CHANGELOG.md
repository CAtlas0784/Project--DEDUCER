# Changelog

## 0.4.0 (2026-12-04)

- Automatic pipeline (`PipelineOrchestrator`) starting on launch: auto-detects the game folder (saved setting, registry/launcher config, standard paths) with a native Folder Picker fallback, scans `.pak`/`.utoc/.ucas` containers, auto-loads `locked_known_names.tsv`, discovers and validates multi-GUID keys, extracts and verifies outputs under `output/Library/SilverPalace/<Build>/Extracted/`, and supports incremental fingerprints, checkpoints, low-disk preflight, and Pause/Resume/Cancel/Retry.
- New beginner-friendly **Home** (`#/home`) and **Library** (`#/library`) pages, plus **Advanced Diagnostics** (`#/diagnostics`) for container inspection, Key GUID mapping, run history, redacted logs, and diagnostic report export.
- Upgraded **Needs attention / Locked** (`#/locked`): full paginated/virtualized Known Asset Browser (`57,568` rows) with Container/Category/Status filters, copy actions, atomic TSV importer with build-mismatch detection, and secure key import.
- Multi-GUID key discovery and local per-user Windows DPAPI keystore (`crypt32.dll`, zero new NuGet packages) validated with `IAesVfsReader.TestAesKey` and redacted from logs and reports.
- Timeline, Audio, and MCP (`status`, `find kind="locked"`, `info`) now distinguish `KNOWN_PATH_ONLY`, `KEY_MISSING`, `INDEX_LOCKED`, and `FILE_MISSING` without crashing or showing fake previews.

## 0.3.0 (2026-12-04)

- Sound. Sequences hold no sound tracks; their sound comes from the dialogue graph that the sequence's own event keys drive. Timelines now play its voices, music state and sound effects in step with the clock, with a lane per kind, mute per lane, and a voice language (Chinese, English, Japanese, Korean).
- Videos play the voices of the dialogue graph that names them.
- A Sound page lists Wwise events with their files and voice lines in every language, each playable.
- `.wem` is decoded by vgmstream (`audio_decoder`) and cached in `cache/audio`.
- Sound in locked packs shows as dashed bars and is counted, not hidden.
- After an export, a button opens Explorer at the saved file (in the message and beside the glTF button); Settings can open the export folder.

## 0.2.0 (2026-12-04)

- Bone size: with or without the children, thickness, length, each axis, exact numbers, half and double, and hide.
- Shape tab: head, hands, feet, limbs and the whole model, with left and right apart.
- Reset for one value, one bone, a bone and its children, or all sizes, rotations or moves.
- Camera on the Models and Timeline pages: follow the body or one bone, fly with the right mouse button and WASD, set views, go back to the last view. Speed is in metres and kept between runs.
- Timeline: starts at the game camera or near one character, not at the whole set; a larger picture with X.
- Ctrl+Z and Ctrl+Y on both pages, also with a Thai keyboard; they cover hiding parts and pieces.
- Weapons and items of the character set load with the body: the first goes in the right hand, the others can be shown and moved to any Wp_* socket. A clip made for an item (`AN_X_Rifle01` for `AN_X`) plays with the body clip and shows that item.
- Pieces of a part can be hidden one by one. Built-in weapons start hidden on the Models page.

## 0.1.0 (2026-12-03)

First version. Checked on game version 1.0.63.6.

- Archives: file list, patch origin, duplicate removal, locked packs.
- Tables, text in 13 languages, row and line patch diff.
- Protocol browser and export.
- Models: static and skeletal, character assembly, textures, bone and face posing, saved poses, glTF and PNG export.
- Animations, including additive layers and face curves.
- Timelines with game cameras and nested shots. Props used in several shots share one copy in memory.
- Videos: VP9 in WebM, with seeking. They are not encrypted.
- Desktop window without a port, `--selftest`, MCP server for AI assistants.
