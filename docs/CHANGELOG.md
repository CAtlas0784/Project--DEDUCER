# Changelog

## 0.7.8 (2026-12-07)

- **Shaders prepared before Play (`warmup.ts`, `Timeline.tsx`, `viewport.ts`)**: Once the map and its lights are final, every shot and camera cut is visited off screen: lazy loads start, then each shot's objects (hidden ones too) are compiled with `compileAsync` and drawn once through the real render path, so the programs match what playing uses (a program's key holds the light counts and the output target). Play waits behind a "Preparing shaders" overlay. Cut014: 25 programs compiled during Play with frames up to 5.3 s before; 0 programs and a worst frame of ~130 ms after.
- **Each shot lit by its own LGTMap (`MapLightReader.cs`, `mapLights.ts`, `sequence.ts`, `Timeline.tsx`)**: Every shot ships a light level beside its sequence (`ShotXXX/LGT/<shot>_LGTMap`; all 34 shots of Cut020_H, 3–31 lights each). Its lights join the pool while the shot plays; lights the shot sequence possesses follow their actor (a face/rim rig carried with a character) and hide when it hides them.
- **Character and set lights kept apart (`MapLightReader.cs`, `mapLights.ts`, `character.ts`)**: Silver Palace's engine lights character ("limited") materials and the set separately: face and rim lights set `bValidForNonLimitedMaterial` false, set lights `bValidForLimitedMaterial` false. Lights now carry `affects`, character materials a `DEDUCER_CHARACTER` define, and the light's decay holds the mask, so no extra uniforms or programs. Blue set spots no longer bleach faces (Cut020_H 0:30).
- **Character main light per shot (`MapLightReader.cs`, `mapLights.ts`)**: Each LGTMap's `BP_CloseDoorTrigger.OverrideMainLightParam` (intensity, temperature, direction; the `bMobileOnly` copy skipped) becomes a characters-only directional light while the shot plays. Its direction is the way the light travels: 57 of 64 shots across Cut004/014/020/022 point it down.
- **Exposure per shot (`MapLightReader.cs`, `mapLights.ts`, `Timeline.tsx`)**: Each LGTMap's post-process volume fixes manual exposure without the physical camera; its bias (Cut020_H: -2.5 to 0, the map's is -1.5) now sets `toneMappingExposure` (2^bias / 1.2) while the shot plays. A uniform, so no shader changes.
- Proof: `docs/proof/shot-lights-cut020/` (before/after at 0:02, 0:30, 1:09; `exposure-1m09.png` at Shot023a's -2.5).

## 0.7.7 (2026-12-07)

- **Map sublevels follow the story (`AudioService.Levels.cs`, `storyLevels.ts`, `world.ts`, `Timeline.tsx`)**: Dungeon sublevels are `LevelStreamingDynamic` with no cooked flags; `c_dungeonsublevelsdata` gives each one's starting state and the `c_b_*` story graphs load and unload them at nodes (`EnableLevelIDs` / `DisableLevelIDs` / `ReleaseLevelIDs`). New `GET story/levels` returns a sequence's start state (dungeon defaults plus earlier cuts in Act/Section/Cut order) and its own toggles, timed like the sound cues; the Timeline applies them per frame to map meshes, lights and possessed actors. A level starts loaded from possession only when the sequence shows one of its actors (shot times mapped to the cut's time) before its graph loads it. Cut020 now clears the banquet hall (`Dun_Airship_Assets04`) at its first frame, as in game.
- **Real map lights (`MapLightReader.cs`, `mapLights.ts`, `viewport.ts`)**: New `GET world/lights` reads a level's point, spot and directional lights, the sky light's irradiance (`SkyLightData` SH) and the exposure of its unbound post-process volume. Exponent-falloff lights keep Unreal's raw brightness and falloff (patched into three.js's attenuation); inverse-squared ones are converted to candelas. A fixed pool of 16 point + 12 spot lights takes the lights that matter most to the view. The airship ships no baked lightmaps (its Assets `_BuiltData` are empty), so these lights are what lights it. Per-shot LGTMap lights are not drawn yet.
- **Doors, lamps and duplicates (`SequenceReader.cs`, `sequence.ts`, `world.ts`)**: Visibility tracks store "shown" (a cooked section only carries `DefaultValue` when it is False); level actors bind only when their level is loaded and the sequence's copy replaces the map's; cinematic prop rigs (pivot actors with attached meshes in an ANIMap) are drawn as their parts, so Cut022's door opens on its hinge; possessed actors the viewer does not draw (blueprint lamps) drive the map copy's visibility.
- **Buildings and decals (`Textures.cs`, `textures.ts`, `material.ts`, `world.ts`)**: Texture2DArray materials (`M_PBR_Building` TexArray) are drawn per slice from the vertex colour alpha byte (read as normalized), with their normal and ORM maps from the same slice; PCG decals get their `T_BaseColor_Mask` colour map instead of white slabs.
- **Sharper textures (`textures.ts`, `Timeline.tsx`)**: 16× anisotropic filtering (the GPU maximum), environment textures up to 2048, sequence textures at full size.
- **No more black window after a WebView2 crash (`MainForm.cs`)**: Crash dumps showed the browser process dying with RivaTuner Statistics Server hooked into dxgi, and the renderer running out of memory. The page reloads when the renderer dies, a new WebView is built when the browser dies, and repeated failures ask the user to exclude DEDUCER from the overlay.
- **Niagara VectorVM (`NiagaraVfxReader.Vm.cs`, `niagaraVm.ts`, `niagaraVmHost.ts`)**: Cooked Niagara VectorVM bytecode (UE 5.4 legacy VM) is decoded and run in the viewer; Fluids/Grid coverage measured from a full scan.
- **Other**: the UE 5.4 renderer is marked Experimental (the built-in preview is the main path); one Timeline list row per sequence; actor-not-in-map bindings are labelled apart from missing files; blockout/proxy/audio/GI-probe sublevels are skipped when streaming maps; `AGENTS.md` rules: stay on 0.7.x, release tags are annotated.

## 0.7.6 (2026-12-06)

- **UE 5.4 Lighting, Rotator, Animation & MP4 Video Export (`ue54_scene_importer.py`, `DefaultEngine.ini`, `UnrealRendererBackend.cs`, `UnrealAssetAdapter.cs`, `SequenceEnvironmentResolver.cs`, `Backend.cs`, `TimelineExport.tsx`)**: Fixed `unreal.Rotator(pitch=..., yaw=..., roll=...)` keyword ordering (eliminating upside-down sun/camera rotations), added `SkyAtmosphere` + single `DirectionalLight` (`atmosphere_sun_light = True`) + `SkyLight` + `r.GenerateMeshDistanceFields=True` + `r.Lumen.HardwareRayTracing=False` + `r.DefaultFeature.AutoExposure=True` (eliminating all red UE viewport warnings and neon blowout), restricted `CharacterAssemblyResolver` to character `SK_` meshes, promoted `_VFX` sublevels to parent/sibling geometry maps, exported skeletal `AnimSequence` tracks into GLB + created real `LevelSequence` assets (`/Game/DeducerImport/Sequences/LS_<id>`), and added multi-frame UE 5.4 MP4 video rendering (`render.mp4` + `GET engine/render-frame` / `GET engine/render-video`) integrated directly into Timeline `Export video` when in `UE 5.4` mode.

## 0.7.5 (2026-12-06)

- **Open World streams like the game (`WorldSceneReader.cs`, `world.ts`, `World.tsx`, `Timeline.tsx`)**: World Partition cells are now picked by Unreal's rule, the source inside each grid's real loading range of the cell square (MainGrid 240 m, Middle 120 m, Near 80 m, FoliageLarge 2.56 km), instead of the 36 nearest cell centres, which only ever loaded tiny 16–32 m prop cells. Grid ranges are read from `StreamingGrids` (UE 5.4 name; the old `RuntimeStreamingData` lookup was always empty) and sent per cell as `loadingRange`. Streaming order is nearest 40 m ring first, biggest cells first inside a ring, quest-conditional `AndLogicOperator` last; ProbeGI/ProjectionMask grids are skipped. HLOD0/HLOD1 draw in nested rings beyond the detail range and hide as detail loads; stray HLOD proxies inside detail cells, trigger volumes, `MeshCollisionComponent` and `/Engine/BasicShapes` meshes are no longer drawn. On `SP_OW_Main`: 879 cells, 31k renderables, ground/roads/buildings present.
- **World performance and camera (`world.ts`, `World.tsx`)**: Meshes keep up to 4 game LODs (`THREE.LOD`, switched at bounding radius × 6/16/40), and objects are culled by distance plus screen size (radius < 0.6 % of distance) using world-space bounding spheres. The World page opens at street level (~65 m) over the focus district instead of fitting a box blown up by km-long vista meshes.

## 0.7.4 (2026-12-06)

- **Fix UE 5.4 Empty World & Missing `render.png` (`ue54_scene_importer.py`, `UnrealRendererBackend.cs`, `Backend.cs`)**: Fixed `ue54_scene_importer.py` to create a real `.umap` level via `LevelEditorSubsystem.new_level(level_pkg)` (deleting any stale asset with the same ID) before spawning actors, verify the `.umap` exists on disk before setting `savedLevelPath`, replace async `MoviePipelinePIEExecutor` headless capture with synchronous `SceneCapture2D` + `ImageWriteBlueprintLibrary.export_to_disk` PNG export, replace invalid `Actor.add_component_by_class` with `StaticMeshActor` instance spawning, preserve Interchange glTF PBR materials, and write `ue54_capture_report.json` to both `bundleDir` and `manifestDir`. Updated `UnrealRendererBackend.cs` and `Backend.cs` to gate concurrent UE 5.4 builds (`_ueRenderGate`), verify both `render.png` and `.umap` exist on disk before reporting success or launching `UnrealEditor.exe`, and serve rendered PNGs via `GET engine/render-image`.
- **Fix Sequence Actors/Cameras/VFX Export & Stage-Local World Selection (`UnrealAssetAdapter.cs`, `MediaService.cs`)**: Switched `CreateMultiEngineRegistry` to the cached `Sequence(p)` reader, updated `BuildSequenceGraph` (`CollectSeqContent`) to evaluate all overlapping shot/subsequence sections up to depth 4 with parent transform composition, visibility filtering, `cameraCut` priority, FOV sampling, and `b.Assemble` character expansion, and updated `BuildMultiCellWorldGraph` to prioritize stage-nearest placed actors and cap sequence background nodes at `300`.
- **Timeline/World UI Error Handling & Lower WebView2 World RAM (`Timeline.tsx`, `World.tsx`, `world.ts`)**: Added inline UE 5.4 render preview overlay + error state in `Timeline.tsx` and busy/error state in `World.tsx`, and filtered `streamingLevels` by map prefix in `world.ts` to skip unrelated sublevels (such as `CharatorCreation` / `Cemetery` inside `Dun_Airship_P`).

## 0.7.3 (2026-12-06)

- **2-Mode Timeline Preview (`Preview (No UE)` vs `Unreal Engine 5.4`) & Direct UE 5.4 Scene Launch (`Timeline.tsx`, `World.tsx`, `Backend.cs`, `ue54_scene_importer.py`)**: Added `[Preview (No UE) | UE 5.4]` mode switcher to Timeline with `Render UE 5.4` (at current scrubbed timestamp `timeSec`) and `Open in UE 5.4` (builds `.umap` with `ExponentialHeightFog` volumetric fog, ACES/Bloom `PostProcessVolume`, active `CineCameraActor`, characters, VFX, and `Dun_Airship_P` / multi-cell world, then launches `UnrealEditor.exe`), plus `Open in UE 5.4` on the World page.
- **Automatic Cutscene Persistent World Map Resolution & StreamingLevels (`SequenceEnvironmentResolver`, `UnrealAssetAdapter`)**: Extended sequence environment resolution to depth 3 (`MAINSEQ -> SHOTSEQ -> ANISEQ/LGTSEQ/FXSEQ`), scanned `Missing` `PersistentLevel` refs, promoted sublevels to their parent `*_P.umap` Persistent World (resolving `Dun_Airship_P.umap` automatically for `Cut014`), auto-enabled `Game Environment` in Timeline when a map resolves, and added `StreamingLevels` + active cutscene actor/camera/VFX export into `BuildSequenceGraph`.
- **Low-RAM Lazy VFX Loading & Black-Box VFX Fix (`sequence.ts`, `material.ts`, `vfxSim.ts`)**: Switched Timeline VFX from eager all-shot preloading (`153–204` systems at startup) to lazy per-active-shot loading + automatic disposal when shots exit (`2` active VFX loaded on `Cut014` `t=28.36s`), added black-background luminance alpha cutoff + material flipbook grid slicing in `buildParticleMaterial`, and set mesh/stationary baked VFX burst fallback to `1` instead of `12`.

## 0.7.2 (2026-12-06)

- **Fix Character Fake Rim Glow (`Materials`, `material.ts`, `MediaService`)**: Removed unconditional HDR `fresnel` emissive boost (`2.0–5.0`) on character materials (restricted HDR fresnel strictly to `emissiveFire`), bumped DMDL disk cache key to `model-v4`, and added `CharacterShaderParams` (`DividingLine` warmth on `characterSkin`/`characterFace` and subtle SDR light-facing rim `<= 0.12` on `characterToon`) so characters match Silver Palace's clean PBR/stylized look without white bloom blowout.
- **VFX Uber-Shader (`M_FX_BaseNew`) & Timeline VFX Fixes (`material.ts`, `sequence.ts`, `vfxSim.ts`, `Timeline.tsx`)**: Extracted `FxBaseNewParams` (`BaseColorCtrl`, `AddColorTexture`, `DistortionTexture`, `MaskTexture`, `DissolveTexture`, `RadialUV`, `FresnelFade`, `DissolveEdgeColor`) into `MeshData.cs`/`binary.ts` and implemented multi-layer distortion, mask channel selection, dissolve edges, and Fresnel fade in `buildParticleMaterial(...)`. Deduplicated child `NiagaraComponent*` bindings in `sequence.ts`, inherited parent actor transforms, set mesh `SpawnBurst_Instantaneous` fallback to `1` (instead of `12`) in `vfxSim.ts`, and defaulted Timeline `bloom` to `false`.
- **Unreal Engine 5.4.4 Live Render Fix (`DeducerUe54Poc.uproject`, `UnrealRendererBackend.cs`, `ue54_scene_importer.py`)**: Replaced removed `GLTFImporter` with `InterchangeEditor` + `Niagara`, fixed `-ExecutePythonScript` path escaping/manifest lookup, added `M_Deducer_Skin` / `M_Deducer_FX_BaseNew` + lighting & `PostProcessVolume`, and verified `Phase5UnrealBackendPocTests` & `Phase9RendererIntegrationTests` passing on live UE 5.4.4.

## 0.7.1 (2026-12-06)

- **Niagara VFX Extraction (`NiagaraVfxReader`, `Materials`, `UnrealAssetAdapter`)**: Replaced global last-write-wins parameter guessing with per-emitter extraction across `EmitterHandles[]`, added `NiagaraStatelessEmitter` + `NiagaraStatelessModule_*` decoding (`EmitterState`, `SpawnInfos`, `InitializeParticle`, `ScaleColor`, `ScaleSpriteSize`, `ScaleMeshSize`, `AddVelocity`, `ShapeLocation`, `GravityForce`, `AccelerationForce`, `Drag`, `SubUVAnimation`, `SpriteRotationRate`, `MeshRotationRate`, `InitialMeshOrientation`, `CameraOffset`, `LightAttributes`), resolved `NiagaraMeshRendererProperties.OverrideMaterials` (`98.8%` mesh material coverage), fixed `FScriptStruct`/`TIntVector2` `SubImageSize` decoding, extracted `StatScopes` module stacks & `ShaderLUT` curves (`ColorCurve`/`Curve`/`Vector2DCurve`/`VectorCurve`), converted `cm -> m` and `Z-up -> Y-up` once in the reader, and surfaced `null` honestly for VM/GPU-baked scalars.
- **Unlit HDR Particle Shader & Configurable Bloom (`material.ts`, `viewport.ts`, `Models.tsx`, `Timeline.tsx`)**: Added dedicated unlit `buildParticleMaterial()` separate from PBR `buildMaterial()`, removed the 2.5 emissive clamp for particles, removed the radial-falloff hack whenever a source texture exists (keeping it only as an explicit fallback), and added configurable HDR `EffectComposer` + `UnrealBloomPass` + `OutputPass` (`HalfFloatType`, threshold `1.05`) with toolbar toggles.
- **Deterministic Particle Simulation & Coverage Diagnostics (`vfxSim.ts`, `vfx.ts`, `VfxDebugPanel.tsx`, `GET vfx/coverage`)**: Replaced hardcoded upward-drifting particle formulas with analytical closed-form + hybrid 0.5s checkpoint simulation (supporting `Once`/`Multiple`/`Infinite`, burst/rate schedules, `ShapeLocation`, `AddVelocity`, `ShaderLUT` curves, per-particle SubUV `aSubImage`, `VelocityAligned`/facing/camera-offset, dynamic 2,000-particle pool cap, and camera-facing ribbons), and added `GET vfx/coverage` + per-emitter fallback/module/curve diagnostics in `VfxDebugPanel`.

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
