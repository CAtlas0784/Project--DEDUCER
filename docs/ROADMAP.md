# Roadmap: what is done, what is left in 0.7.x, what waits for 0.8.x

Rewritten 2026-12-09 by Claude (Sonnet 5.5) at the user's request. Version numbering is in `AGENTS.md` (`0.N.M` = one
category, `0.N.M.K` = a fix or small change inside it). **0.7.x** = fix or finish something DEDUCER already does,
small enough to check with a test or a screenshot. **0.8.x** = new rendering or data architecture, or work too large to
land as a fix. 0.8.x does not start until the user says so.

## Done in 0.7.x (see `docs/CHANGELOG.md`)

| Version | Category | Main results |
|---|---|---|
| 0.7.8 | Scene loading and environment | Conversion gates 4-8, vector fields of any size, resolver by evidence with honest status and a disk cache, retry on 503, deprecated-asset texture skipped, LODs like Unreal, Niagara answers cached, cell failures reported |
| 0.7.9 | Lighting, materials, the look | Per-shot lights, exposure, grading, fog, reflections from the game's cubemaps, hair, skin, white surfaces, depth of field |
| 0.7.10 | Effects, GPU emitters, liquid silver | VectorVM fixes, DXIL-to-JS GPU runner (19 of 19 GPU emitters of Cut020_H drawn), geometry caches, placed effects, weapon states |
| 0.7.11 | Playback speed and fixes | Shader warm-up, culling (distance, size, lens, hysteresis, right camera, empty emitters, behind-camera effects), catch-up budget, NaN normals of the liquid fixed, two failing tests fixed |
| 0.7.12 | Open-world loading and sequence data | Sublevels first and in parallel, none dropped by name, Niagara float parameter tracks, texture fast path, findings on the liquid caches |
| 0.7.13 | Particle ash and Mind Palace ghost shaders (Gemini) | `M_FX_Ash` smoke formula, `M_Scene_MindGhost` colour and rim; reviewed 2026-12-10, see the work log |
| 0.7.14 | Open-world cutscene placement | Stage from attach-composed actor positions; open-world maps load only their own sublevels |
| 0.7.15 | Play waits for the map | Play held until the first streaming pass and the warm-up are done, then starts; loading % counts only what loads (L16) |
| 0.7.16 | Time of day of open-world maps | The level's `SkyManager` preset gives the sky light, exposure and sun (red tint and white ground of `SP_OW_Main` fixed) (L15) |
| 0.7.17 | Timeline tracks that did not play | Audit of 70 cuts; level visibility and fade play; the rest classified (L17, partly) |
| 0.7.18 | Camera frustum culling and cell streaming | Frustum-filtered open-world cell streaming (`160 -> 96` on `Cut011_H`) and runtime camera frustum culling |
| 0.7.19 | Multi-build cache preservation | `DiskCache` keeps sibling game-stamp caches side-by-side (`CBT` + `Beta 1.05`) under 3 GB trim |
| 0.7.20 | Full multi-stage culling pipeline | Software Hi-Z occlusion, per-instance culling + LOD, shadow/light culling, VFX/DoF/character/geocache culling, animation LOD (L5) |

## 0.7.x leftovers ("เก็บตก"): finish these before opening 0.8

Each row says what is not done. A leftover that fits an existing version becomes its `0.7.N.K`; a new category gets the next `0.7.N`.

| # | Work | State |
|---|---|---|
| L1 | **Compare with the game.** Fog and dust, reflections, pearl and crystal, geometry caches, GPU emitters were checked only against earlier builds. The user's four game frames and an app sweep are in `docs/proof/cut020-vs-game/`: the game has gold light with volumetric shafts, sparks and brighter fires where the app is cool and dark. Needs matching times in the CBT2 clip (download needs the user's OK) | Not done |
| L2 | **Liquid silver.** Left: the tracks the viewer still ignores (Niagara vector parameter 1, custom primitive data 11, bool 76, byte 34, material parameter collection 4, component and primitive material 6), what the liquid looks like across cuts against the game, liquid-to-weapon at Cut020_H 0:11-0:45 | Partly (NaN fix, parameter tracks) |
| L3 | **Open world.** Done: sublevel order and parallelism. Left: stream by distance and size to the camera, the 4-package scene cache (6 cells at once, no single-flight), disk cache for `world/overview` and `world/scene`, components skipped by a class whitelist, ISMs with no instances drawn as one mesh, instance cap 20,000, `SP_OW_Main` shows 40 of 17,418 cells after 2 minutes, and **an audit probe over every map** (skipped component classes, unresolved parents, sublevels listed against `c_dungeonsublevelsdata`) so maps are not checked one by one | Partly |
| L4 | **Textures.** | Done (0.7.20.1, 0.7.22). Shared texture store is 0.8 (quality choice) |
| L5 | **Culling leftovers.** | Done in 0.7.20 (`DofPass` empty-VFX skip, `MapEffects` & sequence VFX frustum culling, shadow-caster & light culling, `Character` frustum culling + animation LOD, `GeometryCacheMesh` frustum culling, plus software Hi-Z occlusion and per-instance culling/LOD) |
| L6 | **Resolver panel** | Reason, remembered manual choice and grouped missing actors in 0.7.21 (not checked on screen) |
| L7 | **Airship exterior** | Sky cube as background in 0.7.21; streaming `OB_Assets_Outside` is already in the story levels |
| L8 | **Cut014 eye** | No data: no attachment in the cooked files (0.7.22) |
| L9 | **Mind Palace white materials** (`M_Scene_MindGhost` / `MI_RMFMP_CombineTex*` fixed in `0.7.13` via `Diffuse BaseColorA/B`, `BaseColorA/B`, `ColorFresnel` rim, `mindGhost` profile; tested across 32+ assets) | Fixed (visual check pending) |
| L10 | **Other users of the `T_Dump` placeholder**, and "what other placeholder textures does the game keep" | Not started |
| L11 | **Memory.** | Measured 2026-12-13: peak 5.9 GB (app and WebView2, Cut020_H). Nothing older to compare |
| L12 | **Release build.** | Rebuilt 2026-12-13 (0.7.20.1) |
| L13 | **Tags.** `v0.7.17.4` and `v0.7.17.5` exist; later versions have none. Only when the user asks | Waiting |
| L14 | **Audit of 20 sampled cutscenes** (417 sequences, 31 s; rerun with `Deducer.exe --selftest <dir> --script scripts/selftest/audit_sequences.js`, raise `N` for more cuts). Results of 2026-12-09: *harmless*: the bool and byte tracks (`bConstrainAspectRatio`, `bOverrideAspectRatioAxisConstraint`, `AspectRatioAxisConstraint`, 88 of 183 and 88 of 88 in 12 cuts are camera aspect settings, the viewer uses its own), `SPLevelPrestreamingTrack` (13 cuts). *Real gaps*: `ComponentMaterialTrack` and `PrimitiveMaterialTrack` (material swaps over time: 7 and 5 cuts, 60 and 41 tracks), `MovieSceneParticleTrack` (legacy Cascade particles, 5 cuts), `MovieSceneLevelVisibilityTrack` (14 cuts, check it against the story-level states), 349 actor bindings with a missing file in 14 cuts and 931 actor bindings with no model and no parent in all 20 (probably placed level actors; not checked). The script's environment status column read the wrong field (`env.?`) | Found, not fixed |
| L17 | **Grey timeline tracks** | Material curves and swaps, mesh swap play (0.7.22). Left: `CustomPrimitiveDataTrack`, `MaterialParameterCollectionTrack`, custom shader parameters (need the shaders), Cascade `ParticleTrack`, `3DPathTrack` |
| L15 | **Lighting of open-world cutscenes** | Done in 0.7.16 (default preset only; switching by weather/time and data layers is L18) |
| L16 | **Play waits for the environment** | Done in 0.7.15 |
| L18 | **Data layers and time of day** | Layers and default state read (0.7.22). Left: each cell\'s layer, so inactive layers are not loaded |
| L19 | **Subtitles show the literal "None"** | Done in 0.7.20.1 (not checked on screen) |
| L20 | **Other worlds' sublevels** | Skipped instead of hidden (0.7.20.1). Cut020_H still loads 4,323 records: its extra levels are the same world in the game's table; skipping them would need the story state at load time |
| L21 | **Shader preparation wait** | Done in 0.7.20.2 |
| L24 | **Cut011_H blown out** | Not seen on 2026-12-13 (normal exposure at 6 s) |
| L22 | **`SP_OW_Main` sublevels** | Done in 0.7.21 (by distance) |
| L23 | **Cut020 office follows the anchor** | Done (0.7.21, checked on screen 0.7.22) |
| L25 | **Start-up planning** | Skipped when nothing changed (0.7.22) |
| L26 | **Open world around a placed level instance** (Chapter800 Cut020 from 20 s looks out of the office: black) | Not started |
| L27 | **Skeletal meshes placed in maps** (NPCs, creatures, props with bones): the all-maps audit (`WorldAuditProbe.cs`, 2026-12-13) found 21,433 `SkeletalMeshComponent`s in 1,573 maps that the World page and the cutscene sets do not draw. Draw them in their reference pose (or the animation their actor names), with their materials | Not started |
| L28 | **Child actors**: 2,635 `ChildActorComponent`s in 120 maps are not expanded; load the child actor class's components at the parent's transform | Not started |
| L29 | **Mesh components under unlisted class names**: `PCGWaterISMComponent` (90), `PCGWaterSMComponent` (53), `SPInteriorProxyMeshComponent` (8), `PCGRoadSnapshotStaticMeshComponent` (3) carry a static mesh but are skipped (water, roads, interior proxies) | Not started |

## 0.8.x: later, after the user opens it

### 0.8 lines of work (new category per 0.8.N)

- **Lighting like a real engine**: screen-space GI/AO (GTAO, SSGI), baked light-probe volumes from the level,
  reflection probes, then a Lumen-like path (radiance cascades or WebGPU/TSL); volumetric light shafts and the warm key
  light seen in the game frames; an offline path-traced reference to judge looks.
- **A real sky**: `SkyAtmosphere`, volumetric clouds, the `BP_Sky` sphere material and cloud cards, second fog and
  aerial perspective, so interiors have a believable outside.
- **Level index of every map** (streaming lists, bounds, WP flag), a cached per-scene audit table, and resolving a scene
  from the level its bindings live in rather than by name.
- **Performance the way game engines do it** (the techniques AAA games use):
  - *Visibility*: hierarchical-Z or software occlusion culling, portals or cells for interiors (the airship rooms),
    per-cluster frustum culling for instanced meshes, GPU-driven culling and indirect draws (needs WebGPU).
  - *Level of detail*: HLOD proxies per cell, impostors and billboards for far foliage and props, LOD for instanced
    meshes, animation LOD (update skinned characters at a lower rate with distance), mesh LOD streaming.
  - *Texture streaming*: mip streaming by screen size, a texture memory budget with eviction, compressed GPU formats
    (BC/KTX2) kept compressed, a shared texture store.
  - *Effects scalability*: per-effect budgets by distance and screen size (like Niagara scalability), fewer emitters or
    particles far away, GPU simulation for the heavy ones once WebGPU is there.
  - *Shadows*: cascaded shadow maps with caster culling, cached static shadows, distance-faded contact shadows.
  - *Lights*: clustered or tiled light culling instead of per-object light lists.
  - *Frame pacing*: dynamic resolution, temporal upsampling (TAA or an FSR-like pass), frame-time budgets per system.
  - *Loading*: a shader and pipeline cache across launches, asset prefetch by shot order, Web Workers (or a job system)
    for JSON, container and mesh parsing, memory pools to avoid garbage-collector stalls, streaming priority by camera
    distance and size.
- **WebGPU renderer migration** (replaces the EffectComposer pipeline and shader patches); only if WebView2 exposes it. The app stays on WebView2 (user, 2026-12-13); memory work is texture streaming and a shared store, not a new engine.
- **GPU data interfaces not yet supported**: Landscape, CollisionQuery, SkeletalMesh, WindField, AsyncGpuTrace, Camera
  (they hold back `NS_FallingLeaves` x9, `NS_BurstLeavesArray` and `NS_FX_CrowFeathers_002` in Cut020_H).
- **Story mode: play the story as in the game** (new category, asked by the user 2026-12-13): pick a chapter and act and
  watch it in order: the cutscenes, and between them the dialogue scenes where characters talk (the story graph's
  dialogue nodes with speaker, portrait or the characters standing in the set, voice and subtitles, player choices
  shown as branches), with the level states, music and fades the story graph sets. Builds on the story graph and
  dialogue data the Timeline already reads (`AudioService`, `story/levels`, Event tracks). Needs: the story order of
  chapters/acts/sections, the dialogue node types and their staging (camera, who stands where), and a player that
  chains cutscenes and dialogue.
- **Golden-image CI**: fixed-frame baselines with a pixel-diff gate (the one idea worth taking from the Nemotron
  document; its monorepo/IR/WebGPU-only plan does not fit this codebase).

### 0.8.N.K (bug fixes and small changes inside a 0.8 version)

Empty until 0.8 opens. Anything small that turns up while a 0.8.N category is being built goes here as `0.8.N.K`, not
into the category's own entry.
