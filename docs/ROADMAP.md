# Roadmap: what stays in 0.7.x and what waits for 0.8.x

Written 2026-12-09 by Claude (Sonnet 5.5) after the user asked to split the pending work. Rule of thumb: **0.7.x** =
fix or finish something DEDUCER already does, small enough to check with a test or a screenshot. **0.8.x** = new
rendering or data architecture, or work too large to land as a fix. 0.8.x does not start until the user says so
(see `AGENTS.md`); this file only sorts the work.

## 0.7.x: do first, in this order (easy to hard)

| # | Work | State on 2026-12-09 |
|---|---|---|
| 1 | Commit Gemini's VectorVM fixes (`niagaraVmHost.ts`, `check-vm.ts`: Array stride, Int32 Get, `sysRng`, `PREV_*`, checkpoint cap) | Edited by Gemini, `check-vm.ts` passes, uncommitted |
| 2 | Resolver follow-ups: drop the 8/6-shot caps, show provenance and warnings in the Game Environment panel, remember a manual map choice per scene, report swallowed failures (empty `catch` around the sequence parse, unreadable or oversize packages) | Evidence-based primary and cache done (`ff83a07`); rest not started |
| 3 | "Actor not in map" (147 for Cut020_H): dump the `*_LGTMap` / `*_FXMap` exports and diff against the requested names to learn whether they are stripped at cook or looked up wrongly | Not started |
| 4 | Purple/black Chinese-text texture: log the texture path requested for an affected surface, then widen `IsPlaceholderTexture` | Cause is a game placeholder asset (inferred); asset name unknown |
| 5 | SP overworld not loading: read the app log for `SP_OW_Main`, check the 512 MB package cap and `ReadOverview` time, surface per-cell errors in the World status bar | Not reproduced |
| 6 | Airship exterior, cheap part: stream `OB_Assets_Outside` and `OB_Assets_Outside_Vision` (dropped by `isPresentationSublevel`), use the decoded sky cube as `scene.background` | Not started |
| 7 | `M_FX_Ash` (two dust emitters), Cut014 Shot019a eye (3 Niagara systems not attached at 25 s) | Gemini's category 3, not started |
| 8 | Mind Palace white materials (`MI_Scene_MindGhost*`, `MI_RMFMP_CombineTex*`) | Gemini's category 4, not started |
| 9 | GPU emitters: compare the generic runner with the hand kernels on Cut020 shots 017a/024a/027a/028a, tests for unique-id randomness and DI binding, then the 6 runtime-data shaders | Runner committed (`f68c27d`); not compared |
| 10 | Liquid-to-weapon (Cut020_H 0:11-0:45) not visible; grey full-screen sheets where liquid moves | Not investigated |
| 11 | Loading: measure RAM at the wider gate, start viewer asset jobs as sequences resolve instead of after all shots | Gates widened (`4538baf`), RAM not measured |
| 12 | Culling polish: split instanced nodes into chunks, hysteresis, pixel-diff check as a script | First pass done (`0054030`), frame time not measured |
| 13 | Failing tests (`Phase10UnrealReadinessTests`, `MultiEngineAndPocTests`), full regression, push | Resolver test fixed; two left |

## 0.8.x: later, after the user opens it

- **Lighting like a real engine**: screen-space GI/AO (GTAO, SSGI), baked light-probe volumes from the level,
  reflection probes, then a Lumen-like path (radiance cascades or WebGPU/TSL); an offline path-traced reference to
  judge looks. Needs the sun, sky-light and fog the map readers already extract.
- **A real sky**: `SkyAtmosphere`, volumetric clouds, the `BP_Sky` sphere material and cloud cards, second fog and
  aerial perspective, so interiors have a believable outside.
- **One-time level index of every map** (streaming lists, bounds, WP flag), a cached per-scene audit table, and
  resolving a scene from the level its bindings live in rather than by name.
- **Parallel load architecture**: Web Workers for JSON and container parsing; per-cell/sublevel visibility groups;
  occlusion or portal culling for the airship rooms.
- **WebGPU renderer migration** (replaces the EffectComposer pipeline and shader patches); only if WebView2 exposes it.
- **GPU data interfaces not yet supported**: Landscape, CollisionQuery, SkeletalMesh, WindField, AsyncGpuTrace, Camera.
- **Golden-image CI**: fixed-frame baselines with a pixel-diff gate (the one idea worth taking from the Nemotron
  document; its monorepo/IR/WebGPU-only plan does not fit this codebase).
