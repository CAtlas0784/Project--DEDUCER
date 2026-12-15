# Roadmap: 0.8 → 0.9 → 0.10 → 1.0

Rewritten 2026-12-14 by Claude (Opus 5.5) when the user opened 0.8. Version numbering is in `AGENTS.md`
(`0.N.M` = one category, `0.N.M.K` = a fix or small change inside the newest). Only the user moves to the next line
(0.9, 0.10, 1.0). Decisions of 2026-12-14: 1.0 = Silver Palace looks like the game **and** plays its story, plus
Genshin Impact at a basic level; effects first, then lighting and sky; WebGPU inside 0.8; native Unreal render at the
end of 0.8; Genshin is line 0.10.

## 0.8: new rendering and data architecture (open)

Versions are given in the order categories finish (numbers only go forward), so the "Plan" label is not the version number. Done so far: 0.8.1 texture memory budget (part of plan 0.8.8), 0.8.2 world audit / level index / river planes (part of plan 0.8.9), 0.8.3 foliage species (part of plan 0.8.2), 0.8.4 golden-image check and WebGPU probe (plan 0.8.3; WebGPU adapter confirmed here).

| Plan | Category | Delivers | Done when |
|---|---|---|---|
| 0.8.0 | Line opening | 0.7 closed (`v0.7.24.3`), this roadmap, version rule | Done 2026-12-14 |
| 0.8.1 | Niagara data interfaces (CPU VM) | `NiagaraDataInterfaceSpline` (from the FXMap `SplineComponent`), Camera, SkeletalMesh, CollisionQuery (depth approx), WindField; where the game places Cut020_H Shot009a/Shot014 FX | Shot009a fluid ribbons have real length in front of the camera; leaves/feathers emitters run |
| 0.8.2 | Grey tracks and legacy particles | `MaterialParameterCollectionTrack`, custom shader parameters (`ClotheEffectChange`, ...), `CustomPrimitiveDataTrack` incl. foliage float 5 species, Cascade `ParticleTrack` (reader + CPU sim) | No grey track in the 70-cut audit except "no data" ones |
| 0.8.3 | Golden-image CI and WebGPU probe | Fixed-frame baselines (10-20 shots: Cut020_H, Cut011_H, airship, Mind Palace), pixel-diff gate in selftest; WebGPU adapter in WebView2 checked. Watch list: orange squares of Cut020_H (~0:40), carrier actors, Play latch, export frames | Baselines in `docs/proof/golden/`; WebGPU adapter confirmed or fallback decided |
| 0.8.4 | WebGPU renderer foundation | `WebGPURenderer` behind a switch (WebGL default until parity); `material.ts` patches as TSL node materials; `dof.ts`, `grade.ts`, `film.ts` as TSL passes | Golden diff within threshold on WebGPU; both renderers selectable |
| 0.8.5 | GPU particles and GPU-driven culling | GPU emitters (now DXIL-to-JS on the CPU) as compute shaders; Hi-Z and frustum culling on the GPU with indirect draws; WebGPU becomes default | Cut020_H fps same or better than WebGL; golden diff passes |
| 0.8.6 | Lighting like the game | Warm key light, volumetric shafts, SSGI/GTAO, reflection and light probes, clustered lights, AmbientLight sublevel lights | Cut020 frames match the four game frames in `docs/proof/cut020-vs-game/` by eye |
| 0.8.7 | Real sky | `SkyAtmosphere`, volumetric clouds, `BP_Sky` sphere and cloud cards, second fog, aerial perspective, run-time data layers and time of day | Open-world cuts and airship windows show a sky |
| 0.8.8 | Memory and loading | Mip streaming by screen size, texture budget with eviction, KTX2/BC kept compressed, shared texture store, Web Workers for parsing, shader cache across launches | Peak memory under 5.9 GB on Cut020_H; start time measured |
| 0.8.9 | World completeness | Level index of every map, cached per-scene audit, HLOD/impostors for far cells, full `SP_OW_Main` streaming, `PCGWaterISMComponent` rivers | Audit shows no unknown component class on any map |
| 0.8.10 | Native Unreal: full scene | Whole cutscene map in UE 5.4 (sublevels, lights, fog, sky), Lumen on, "render in UE" from Timeline | A Cut020_H shot renders in UE with its set and lights |
| 0.8.11 | Native Unreal: materials | Game materials rebuilt from cooked `MaterialInstance` parameters on master materials matched to the shader code; liquid silver, hair, skin | Side-by-side with the game frames |
| 0.8.12 | Native Unreal: effects and animation | Niagara systems re-created from the data read in 0.8.1, cameras, DoF, post volumes, all Sequencer tracks | A whole cutscene renders to MP4 in UE |

Native Unreal builds on what exists (ADR-001): `UnrealRendererBackend`, `ue54_scene_importer.py`,
`unreal_poc/DeducerUe54Poc`, GLB + LevelSequence export, `engine/render-frame` / `engine/render-video`. WebGPU is the
fast interactive view; native Unreal is the exact final render and the reference for the WebGPU look.

## 0.8 bug queue (anything found while building 0.8 goes here with its version; fixes are `0.8.N.K` of the newest version)

| # | Bug | Where it is planned | State |
|---|---|---|---|
| Q1 | **Cut014 Shot019a glowing eye effect.** Cause found 2026-12-15: the three eye FX had an attach track bound to themselves, so they were never in the scene (fixed in 0.8.4.2: they now draw). Still not like the game frame (bright white-blue rippled shell, halo, radial streaks, versus a dark translucent disc): alpha 0 on several Fresnel/PE particles at 26.65 s, no HDR/additive glow, no scene refraction, EyeGlance `niagaraParams` empty (FXSEQ float tracks CloseAlpha/Scale/AlphaFrame maybe unapplied). Game frame: scratchpad `ref/eye_game_frame.webp` | 0.8.4.2 (placement), next: look (appearance) | Placed, look open |
| Q2 | Orange opaque squares in Cut020_H around 0:40 (user), not reproduced | 0.8.3 golden set (watch frames at 0:38-0:43) | Open, needs the user's full screenshot |
| Q3 | Cut020_H Shot009a fluid and Shot014 `pengfa` FX (spline data interface; placement) | plan 0.8.1 | In progress: spline data read, unit distance is input 1, owner matrix fixed; ribbons still not on screen (one-shot burst of 100 particles never killed; renderer keeps 32 sorted by age). Work uncommitted in the tree |
| Q4 | Vertical light beam at Cut020_H 0:50.67 (`Shot017_SkyLight_01`): thin white line, not compared with the game | 0.8.1 / 0.8.6 | Open |
| Q5 | Carrier-actor fix, Play latch, jerky-figure fix and export culling not seen on screen / against an MP4 | 0.8.3 golden set (frames), export compare needs ffmpeg | Open |
| Q6 | Beta 1.05 keys: 1 of 368 containers open with the key page | needs the user (keys) | Open |
| Q7 | Sequence `CustomPrimitiveDataTrack` (20 of 70 cuts), `MaterialParameterCollectionTrack`, Cascade `ParticleTrack` still grey | plan 0.8.2 | Open |
| Q8 | Process memory: C# backend 2-2.9 GB, total not clearly lower after 0.8.1; ~40 PNG-fallback/array textures never resized; texture scan 8-14 ms | plan 0.8.8 | Open |
| Q9 | Map content not drawn: SkeletalMeshComponent with mesh only in the blueprint (20,788), PCGExpandManagedSMComponent (~17.5k), PCGManagedISMComponent (no cooked instances), map NiagaraComponents (~11k), ChildActor/LevelInstance/DynamicMesh/billboards; river planes white (no water material) | plan 0.8.9 | Open |
| Q10 | Shader warm-up starts again on a second time jump and hides the view | 0.8 fix | Open |
| Q11 | Mind Palace `Sq_Abyss_ToBatte`: `api/sequence` answers 500 ("Cannot access child value on JValue"), no golden shot for it | plan 0.8.3 / 0.8 fix | Open |
| Q12 | Airship Cut014_H at 0.4 of its length renders almost fully blurred blue | The blur is expected (user, 2026-12-15): the game draws the eye effect over it. Same shot as Q1; the golden baseline `airship_cut014h` must be re-recorded when Q1 is fixed. Game reference frame: scratchpad `ref/eye_game_frame.webp` (glowing white-blue sphere, dark centre, radial streaks) | Not a bug by itself |
| Q13 | Golden shots depended on load history. Cause: `sequence.ts` `evaluate` culls with the previous game-camera pose after a jump (Q16). Runner now applies the time twice; baselines re-recorded; full run passes | 0.8.4.4 | Runner fixed, viewer cause open (Q16) |
| Q14 | `cut020h_19s9` solo failure: same cause as Q13 (stale cull, the edge character is correct). Baseline re-recorded with it | 0.8.4.4 | Closed |
| Q15 | Eye look (Q1): wire the materials' unused HDR dissolve-edge colours, find the dark disc's mesh (isolation run; app start sometimes hangs), decide on refraction for "Scene" translucent parents | next effects category | Open |
| Q16 | Stale cull after a time jump (`sequence.ts` evaluate) | 0.8.4.5 | Fixed, counts match the true ones |
| Q17 | Grade/fog/exposure of the previous cutscene leaked into the next until its lights loaded | 0.8.4.5 | Fixed (0 of 5 alternations) |
| Q18 | Mind Palace spire looks flat and untextured in the new golden frame (placeholder material?); compare with the game | effects/materials | Open |
| Q19 | Map lamps a shot hides were visible while the map streamed in (user: lamps back) | 0.8.4.5 | Fixed; unconfirmed against the user's own screenshot |
| Q20 | Grass neon purple (Cut012_H, `SP_OW_Main` garden): `M_Grass_Lut` materials were not treated as foliage LUT | 0.8.5.1 | Fixed to teal-green; the colour rule is a guess (compiled shader not read), compare with the game |
| Q23 | Per-instance species: the FastGeo reader keeps the first 16 floats of per-instance custom data (about 14 per instance, species at index 5), so one species per component; an instance attribute through reader, builder, `binary.ts`, `world.ts` is needed if species differ inside a component (unchecked) | next foliage work | Open |
| Q24 | Ground under dense foliage is solid black (Cut012_H / `SP_OW_Main` garden, seen in the user's 0.8.3 grass image and in the 0.8.5.1 one): landscape not drawn there, hard shadow with no ambient light, or a ground material that outputs black. Test: untick Terrain (unchanged = not drawn), shadows off | 0.8.6 lighting or Q9 | Open, not investigated |
| Q21 | `Viewport.show` and the shader warm-up call `compileAsync` with a plain object, not a Scene (throws "reading 'test'" under WebGPURenderer); `renderer.info` resets per composer pass so WebGL draw counts read ~1 unless `autoReset` is off | in the WebGPU port | Open |
| Q22 | Under WebGPURenderer only 174 of 1216 geometries of Cut020_H reach `renderer.info`: find why before the port continues (loader/culling/instancing path) | first step of the WebGPU port | Open |

## 0.9: the story (after the user moves to 0.9)

| Ver | Category |
|---|---|
| 0.9.1 | Story graph: chapter/act/section order, node types, level states per node |
| 0.9.2 | Story player: chains cutscenes with fades, music, level states |
| 0.9.3 | Dialogue scenes: speaker, portrait or staged characters, voice and subtitles, camera |
| 0.9.4 | Choices as branches, saved position |
| 0.9.5 | Whole-game compare with the CBT2 clip; fixes are 0.9.5.K |

## 0.10: Genshin Impact (after the user moves to 0.10)

Groundwork exists in `src/Deducer.Core/Engine` (`GameProfileRegistry`, `IAssetAdapter`, `NormalizedSceneContracts`,
`UnityAssetAdapter`, `UnityInstallationProbe`, `UnityRendererBackend`; all NotValidated). Genshin is a custom Unity
(2017.4 base) with encrypted `.blk` containers.

| Ver | Category |
|---|---|
| 0.10.1 | Engine-agnostic split: Silver Palace code behind `IAssetAdapter`/`IRendererBackend`, game picker in Setup, per-game cache and config; Silver Palace golden set still passes |
| 0.10.2 | Genshin reading: install probe, `.blk` containers (format and keys from the user's own install, none guessed), asset index, Files/Tables pages |
| 0.10.3 | Genshin models and textures: meshes, skinned characters, toon shader inputs, Models page |
| 0.10.4 | Genshin toon look: ramp, outline, face SDF shadow in WebGPU; then a native Unity URP backend |
| 0.10.5 | Genshin cutscenes and world: timeline/animation clips, scenes, world blocks; story player of 0.9 reused |

## 1.0: release

Every Silver Palace chapter plays in story mode start to end; golden set passes; no crash in a full-story run; memory
and fps budgets met; native Unreal renders a cutscene; Genshin models, textures, toon look and cutscenes work; install
and README; known gaps listed. Beta 1.05 and Prod builds as far as the keys allow.

## 0.7 (closed, tag `v0.7.24.3`, 2026-12-14)

Full history: `docs/CHANGELOG.md`. Open items moved into 0.8: Cut020_H Shot009a/Shot014 FX (0.8.1), grey tracks and
Cascade (0.8.2), orange squares, carrier actors, Play latch, export check (0.8.3 watch list), lighting and sky vs the
game (0.8.6, 0.8.7), shared texture store (0.8.8), rivers and night lights (0.8.9, 0.8.7). Cut014 eye is Q1 in the bug queue below (not
solved; 0.7 only found no attachment in the sequence). Beta 1.05 keys (1 of 368 on the key page) need the user.

### Done in 0.7.x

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

### 0.7 closing ledger (2026-12-13): every leftover as done, no data, needs the user, or needs a new renderer (0.8)

| State | Rows |
|---|---|
| **Done** | L3 (cells by distance, scene cache, all-maps audit probe), L4, L5, L6, L7, L10, L11 (peak 4.9-5.9 GB measured), L12, L15, L16, L18 (cells; run-time layers are 0.8), L19, L20, L21, L22, L23, L25, L26, L27, L28 (child actors are light blueprints; the four groups and one blueprint template checked, not all 2,635), L29 |
| **Done, not seen on screen** | L6 panel reload, L7 sky cube, L9 Mind Palace colours, L27 skeletal poses and scale, L29 water/road/proxy meshes, rivers (`PCGWaterISMComponent` registered as an instanced mesh) |
| **No data** | L8 Cut014 eye (no attachment found in the sequence; not proven missing: bug queue Q1), the 24 night light actors in the persistent level (no data-layer property), `CustomPrimitiveDataTrack` effect (viewer materials have no inputs for it) |
| **Open after 0.7.24.3 (2026-12-14)** | Cut020_H FX of Shot009a (`..._H_Shot009a_003`, `Shot009a_Water`) and Shot014 `pengfa` are keyed near the world origin while the game camera is at x -85 to -74 (`MoveActor` and its anchor are at the origin too, the SHOTSEQ has no bindings): where the game puts them is not in the data read so far, so they are culled or off stage; they also use Niagara spline data interfaces. The orange opaque squares of Cut020_H (user, about 0:40) were not reproduced here (seek, 0.25 s steps, play at 1x and 5x); Beta 1.05 keys are not on the key page (1 of 368). Carrier actors and the Play latch were not shown to change anything on screen. |
| **Needs the user** | L1 compare with the game (download of the clip), L13 tags (only when asked), shared texture store (quality choice), Beta 1.05 / Prod keys |
| **Needs a new renderer or shaders (0.8)** | custom shader parameters of tracks (`ClotheEffectChange`, ...), `MaterialParameterCollectionTrack`, Cascade `ParticleTrack`, GPU data interfaces (leaves, feathers), lighting like Lumen, a real sky |
| **Replaced** | L14 by L17; L2 by 0.7.17.10 (vector/bool tracks), 0.7.22 (geometry cache blending) and the grey-track work |
