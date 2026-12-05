# Changelog

## 0.7.0 (2026-12-05)

- **Real Game World Reconstruction (`#/world`)**: Added Silver Palace `1.0.63.6` `USPFastGeoContainer` deserializer (`SilverPalaceFastGeoReader`), World Partition spatial grid + cell/sublevel overview & progressive streaming (`WorldSceneReader`, `WorldSceneStreamer`), `OverrideMaterials` batch resolution, and redesigned 3-pane World Editor (`Scene Explorer`, `3D Viewport`, `Details Inspector`, `Bottom Status Bar`). Tested on `SP_OW_Main.umap` (`17,418` WP cells, `33` sublevels), `MindPalace_Int02.umap`, and `_Generated_` FastGeo cells.
- **Timeline Real Game Environment & Niagara VFX (`#/timeline`)**: Added `SequenceEnvironmentResolver` (`GET sequence/environment`) using `BindingReferences`, `SPPlayerLITransitionAssetUserData`, sibling `ANIMap`s, and 3D stage bounds; added non-interruptive `Game Environment` toggle, layer visibility toggles, searchable Manual Map Override, `Game camera` vs `Free camera` toggle, and synchronized `MovieSceneNiagaraSystemTrack` (`"vfx"`) playback + Timeline VFX controls.
- **Modular Character Assembly (`#/models`)**: Added `CharacterAssemblyResolver` (`GET model/character/diagnostics`) for complete Hero, Boss, Blueprint, and modular NPC loading across subfolders with helper mesh filtering (`_Physics_Rendering`/`_Skeleton`) and Component Diagnostics UI (`PartsPanel`).
- **Shaders, Materials & Niagara VFX**: Fixed `BLEND_Modulate` eye/lash shadows (no white opaque overlay), added `MIT_NewHair_FrontHair` Bayer-dithered eyebrow translucency, improved `hair` `alphaToCoverage`, added animated `emissiveFire` / UV pan / SubUV flipbook / Fresnel shaders + `Shader Property Classification` UI in `MaterialPreview3D`, and implemented deterministic `NiagaraVfxReader` + `NiagaraVfxGroup` (`sprite`/`mesh`/`ribbon`/`light`) + `VfxDebugPanel`.
- **UI, Cache & Diagnostics**: Standardized desktop UI with `lucide-react` icons (zero emojis across `src/` and `web/src/`), hardened `DiskCache` directory naming on Windows, and preserved honest `KEY_MISSING` provenance for the 1 remaining extra-patch AES GUID (`28907E43-4A58B6EC-9317099A-62B673EB`, `414/415` containers unlocked).

## 0.6.1 (2026-12-05)

- Export video stops with the reason, instead of saving a silent video, when none of the sound can be decoded (usually because no vgmstream is set in `audio_decoder`).
- The Timeline list no longer flashes every 3 seconds while each scene's sound is still being counted; it reloads once when the count is done.

## 0.6.0 (2026-12-04)

- Timeline: Export video saves the whole timeline as MP4 (H.264 and AAC) into `output/videos`, at 720p to 4K and 24, 30 or 60 fps, through the camera in use and with the sound that is switched on. Frames are drawn one by one rather than captured while playing, so none are dropped; a 22-second scene at 720p takes about 5 seconds. Encoding runs inside WebView2 (WebCodecs, with mediabunny writing the MP4), so no ffmpeg is needed.
- Body proportions: a Butt slider for characters that have buttock bones (Munin, Ashley, Cynthia, Lisa, Alf).
- Body proportions: a Crotch slider. No skeleton in the game has a bone there, so the viewer makes its own shape key: it swells the skin at the front of the crotch that the pelvis and thighs move, and fades out over about half the hip width. Poses save it.
- Sliders for bones that move no skin are no longer shown (Firtho has buttock bones with nothing on them).
- The logo is the standard Windows Forms window icon again, on the exe, shortcuts, installer, window tab and sidebar.

## 0.5.0 (2026-12-04)

- The MSI now shows install screens: the licence, Install, and a last page that can open DEDUCER. It adds a desktop shortcut as well as the Start menu one.
- The program has its own icon (window, taskbar, shortcuts, Apps list) and a logo in the sidebar.
- First start: when the game folder or the key is missing, a setup screen asks for them (game folder, AES key or a JSON file holding it, and vgmstream if wanted) instead of showing an error. It checks the folder, saves `config/settings.json` and opens the game without a restart. The key is never sent back to the screen.
- The packaging workflow installs the MSI on a clean Windows machine, starts the installed program, checks that the setup screen and logo appear and that the key stays hidden, then uninstalls it. A package that fails this is not released.

## 0.4.0 (2026-12-04)

- Automatic pipeline (`PipelineOrchestrator`) starting on launch: auto-detects the game folder (saved setting, registry/launcher config, standard paths) with a native Folder Picker fallback, scans `.pak`/`.utoc/.ucas` containers, auto-loads `locked_known_names.tsv`, discovers and validates multi-GUID keys, extracts and verifies outputs under `output/Library/SilverPalace/<Build>/Extracted/`, and supports incremental fingerprints, checkpoints, low-disk preflight, and Pause/Resume/Cancel/Retry.
- New beginner-friendly **Home** (`#/home`) and **Library** (`#/library`) pages, plus **Advanced Diagnostics** (`#/diagnostics`) for container inspection, Key GUID mapping, run history, redacted logs, and diagnostic report export.
- Upgraded **Needs attention / Locked** (`#/locked`): full paginated/virtualized Known Asset Browser (`57,568` rows) with Container/Category/Status filters, copy actions, atomic TSV importer with build-mismatch detection, and secure key import.
- Multi-GUID key discovery and local per-user Windows DPAPI keystore (`crypt32.dll`, zero new NuGet packages) validated with `IAesVfsReader.TestAesKey` and redacted from logs and reports.
- Timeline, Audio, and MCP (`status`, `find kind="locked"`, `info`) now distinguish `KNOWN_PATH_ONLY`, `KEY_MISSING`, `INDEX_LOCKED`, and `FILE_MISSING` without crashing or showing fake previews.
- Expanded Asset Inspector & 3D Viewers (Rounds 3–4): full-asset inspection (`GET asset/inspect`), read-only Lua 5.4 bytecode disassembler, interactive 3D Material previewer with real character/model target selection, 3D PhysicsAsset collision shape viewer, full-screen **World Scene** (`#/world`) `.umap` explorer, Animation resolver (`#/models` + skeleton-only rig fallback), Texture2DArray slice viewer, and Wwise SoundBank (`audio/bank-wem`) / Niagara / binary asset inspection.
- The Timeline list shows the scenes the game plays (from its sequence table) by default, grouped by folder: story chapter, character show, ultimate, character creation, team. Shots and layers inside a scene, and other working files, are a choice away.
- Each scene shows which sound it has (voice, music, effects, and how many are locked), and the list can be filtered by it. The hero version of a scene is marked H. Scenes the game plays but whose files are locked are counted.
- On the Models page, a clip used in a scene is marked, and a button opens that scene on the Timeline at the moment the clip starts.
- The first time on a new game version, sorting the timelines takes a few minutes in the background; the list works meanwhile.
- A GitHub Actions workflow (`.github/workflows/package.yml`) builds Windows packages that need no .NET or Node.js: a zip (one `Deducer.exe` with `web/` and `config/`) and a per-user MSI (`installer/`, WiX 5) that installs into `%LocalAppData%\Programs\DEDUCER` without administrator rights. It runs by hand or on a `v*` tag, and a tag also makes a release with both files. On first start the program makes `config/settings.json` from the example.
- Hair no longer cuts off at the brows. Its colour texture keeps a shading mask in alpha, not opacity, so hair ignores that alpha; bangs that fall over the eyes now show.

## 0.3.0 (2026-12-04)

- Sound. Sequences hold no sound tracks; their sound comes from the dialogue graph that the sequence's own event keys drive. Timelines now play its voices, music state and sound effects in step with the clock, with a lane per kind, mute per lane, and a voice language (Chinese, English, Japanese, Korean).
- Videos play the voices of the dialogue graph that names them.
- A Sound page lists Wwise events with their files and voice lines in every language, each playable.
- `.wem` is decoded by vgmstream (`audio_decoder`) and cached in `cache/audio`.
- Sound in locked packs shows as dashed bars and is counted, not hidden.
- Cutscene music: a music state event plays the matching `Mus_` track of the music player (or its intro, then its loop). The state's own file is the sound bed and counts as an effect.
- Tick boxes for voice, effects and music on the Timeline and Videos pages; the choice is kept between runs.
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
