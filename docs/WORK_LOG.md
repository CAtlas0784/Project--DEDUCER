# DEDUCER Work Log (2026-12-08)

> บันทึกความคืบหน้าแบบต่อเนื่อง กันงานหายหากชน token limit (Branch: `feat/world-streaming-and-vfx-0.7`, ห้ามสร้าง tag, 1 commit ต่อ 1 หมวด, push หลังจบ)

## สถานะรวม

- [x] **หมวด 1 — Screenshot & Blob Download** (`e74faf6`)
  - แก้ `MainForm.cs` (`&& !`), `web/src/lib/util.ts` (รองรับทั้ง `data:` -> Blob URL และ URL ปกติ), `web/src/viewer/viewport.ts` (`screenshot()` เรียก `this.render()`).
  - Verify: `dotnet build src/Deducer.App/Deducer.App.csproj -v minimal` (0 errors), `cd web && npm run build` (ผ่าน).
- [x] **หมวด 2 — Niagara GPU Shader Runner (DXIL → JS)** *(เสร็จสิ้น พร้อม commit)*
  - [x] แก้บั๊ก RNG / `UniqueID` seed ใน `web/src/viewer/gpuShader.ts` (เติม `ci[3]` ต่อ particle ทั้ง spawn/update, คง `%21 = 0`). ทดสอบด้วย `npx tsx E:\DeducerOutput\gpu-shader-work\val.mjs`: `born 3000`, `life 2.0003..3.9959`, `wind 800.15..1199.96`, `grav -50..-50`, `all dead after ticks 118` และยืนยันว่า `spawn()` รัน 1 step `dt` แล้ว (ห้ามเรียก `update()` ซ้ำใน tick เดียวกัน).
  - [x] ขยาย `src/Deducer.Media/DxilToJs.cs` (`atomicBinOp` 1..8, `textureLoad`, `textureGather`, `rawBufferLoad`, `rawBufferStore`, `dot2`, `isSpecialFloat`) และ `web/src/viewer/gpuShader.ts` (`rt.atomic`, `rt.texLoad`, `rt.rawLoad`, extra srv/uav allocation). ทดสอบผ่าน `NiagaraVmProbe` `dxiljs:`: **50 / 50 shaders แปลงผ่าน (0 failures)**.
  - [x] สร้าง `src/Deducer.Media/NiagaraGpuShaderExtractor.cs` (index SM6 `.ushaderbytecode`, Oodle decompress, `dxc.exe -dumpbin`, `DxilToJs.Translate`, cache ใน `DiskCache`).
  - [x] ต่อ `NiagaraVfxReader.cs`, `NiagaraVfxReader.Vm.cs` (`FieldOrProp` สำหรับ `ShaderScriptParametersMetadata`), `MediaService.cs`, `Backend.cs` (`GET vfx/gpu-shader`), `web/src/viewer/niagaraVm.ts`, `web/src/viewer/niagaraVmHost.ts`, `web/src/viewer/vfx.ts`.
  - [x] เพิ่ม `tests/Deducer.App.Tests/NiagaraGpuShaderTests.cs` (`2/2 passed`), `cd web && npm run build && npx tsx mock/check-vm.ts && npx tsx mock/check-vfx.ts` (ผ่าน), อัปเดต `docs/NIAGARA_VFX_STEP_BY_STEP.md` และ `docs/CHANGELOG.md`.
- [x] **หมวด 3 — VectorVM + `M_FX_Ash` + `Cut014 Shot019a` Eye** *(อัปเดต 2026-12-09 โดย Claude & Gemini)*
  - [x] VectorVM (`niagaraVmHost.ts`: Array stride, Int32 Get, `sysRng`, `PREV_*`, `MAX_CHECKPOINTS = 48`) commit แล้ว `8f10aa3`
  - [x] `M_FX_Ash` (`AirborneDust` `Empty001`/`Empty004`): ถอดจาก SM6 DXIL (`shader_6019` / `shader_6020`) และแก้ใน `MeshData.cs`, `Materials.cs`, `binary.ts`, `material.ts` แล้ว (0.7.13)
  - [~] `Cut014 Shot019a` eye (3 Niagara systems ที่ spawn แต่ไม่ attach ช่วง t=25s): วินิจฉัยหลักฐานแล้ว (`eyeGlow_plane`, `EyeGlance`, `FluidDrop` โหลด renderer/material ครบใน `NiagaraVfxReader`; ปัญหาการ attach อยู่ใน `FXSEQ`/`sequence.ts`/`SequenceReader.cs`) **คงไว้ให้ Claude แก้ต่อตามข้อตกลง (ไม่ได้แก้ `SequenceReader.cs`, `sequence.ts`, `world.ts`)**
- [x] **หมวด 4 — Mind Palace White Materials** (`MI_Scene_MindGhost*`, `MI_RMFMP_CombineTex*`): แก้ไขแล้ว (`Materials.cs`, `MediaService.cs`, `0.7.13`; รอเช็กภาพเทียบในเกม)
- [x] **หมวด 5 — Test failures + regression + push** *(Claude 2026-12-09)*: `Phase10UnrealReadinessTests` และ `MultiEngineAndPocTests` แก้แล้ว (`b67d69a`), resolver test ผ่านแล้ว (`ff83a07`), เทสต์ 73 ตัวผ่าน, push แล้ว

## 2026-12-16 — Claude (Sonnet 5.5), work order and open step

- **Asked by**: user rule: main roadmap first, bugs queued, one step at a time (now in `AGENTS.md` "Work order"); then "start WebGPU".
- **Done and checked**: 0.8.4.4 (golden independent shots, Mind Palace shot) and 0.8.4.5 (cull after a jump, grade leak, hidden lamps while streaming) merged locally (`e83e648`); golden 11/11 twice. **Not pushed**: git asked for a login (5 commits: `543636b` .. `e83e648`).
- **Open step**: WebGPU renderer foundation (plan row 0.8.4, changelog heading `0.8.5`), first as a spike: inventory of WebGL-only code, a switchable `WebGPURenderer` prototype (WebGL stays default), frame-time numbers, `docs/WEBGPU_PORT_PLAN.md`. Branch/worktree of the agent: see the commit "wip: webgpu spike" when it lands.
- **Still running when written**: grass colour agent (Q20, worktree agent-ad4a78d94b970ae92): finish it, do not start more bug agents.
- **Queue, not started**: Q1/Q15 eye look, Q2, Q3 spline fluid (branch `wip/q3-spline-fluid`), Q4, Q5, Q7-Q9, Q18.

- **Wrap-up 04:31 (weekly limit 97 % used, user asked to commit, push and shut down)**: merged and committed since the entry above: 0.8.5 (WebGPU spike + `docs/WEBGPU_PORT_PLAN.md`, `319f466`), 0.8.5.1 (grass uses the foliage LUT, `c03139e`; colour rule unverified against the game), Q24 note (`1c406cd`). Nothing uncommitted except the untracked `config/settings.json.bak-before-desktop-copy` (left). No agents or app running.
- **Next open step**: WebGPU port, first step Q22 (only 174 of 1216 geometries reach `renderer.info` under WebGPURenderer, find why) and, if the user agrees, an evaluation step for translating the game's DXIL shaders to WGSL (DXIL -> SPIR-V -> Tint/Naga) on 2-3 materials before writing TSL by hand. Tell the user before starting (model switch).
- **Open questions to the user**: API choice Auto / WebGPU / WebGL (proposal: Auto may pick WebGPU only after golden passes); compare grass colour with the game.
- **Queue (not started)**: Q1/Q15 eye look, Q2, Q3, Q4, Q5, Q7-Q9, Q18, Q21-Q24.
## 2026-12-15 — Claude (Sonnet 5.5 lead, Sonnet agents), 0.8.4.1-0.8.4.3 and bug queue

- **Asked by**: user "continue today's work", easy before hard, one category at a time; eye effect Q1 first, then others; user asked to shut the PC down after the eye work (done after push).
- **Done and checked**: 0.8.4.1 warm-up restart on a second cutscene (Cut020_H then Cut014_H) and Mind Palace `Sq_Abyss_ToBatte` opens (tsc clean, selftests); 0.8.4.2 eye FX with a self-attach track are now in the scene (they were never added); 0.8.4.3 particle alpha above 1 brightens (golden `cut020h_40s` mean 0). All pushed (`96d6a54`, docs `543636b` local).
- **Not done**: the eye still looks nothing like the game (dark disc; Q15: HDR dissolve edge colours, disc mesh, refraction). Q14 golden `cut020h_19s9` is load-history dependence (Q13), baseline kept. Lamps reported buggy again by the user (Cut014 at 0:00): agent diagnosing (not finished when this was written). Spline fluid Q3 stays on branch `wip/q3-spline-fluid`.
- **Evidence**: eye screenshots in the scratchpad `eye4/final/`; game reference frame `ref/eye_game_frame.webp`.

## 2026-12-14 (evening) — Claude (Sonnet 5.5 / Opus 5.5 lead, Sonnet agents), 0.8 first categories

- **Asked by**: user goal "work through 0.8.m.k, queue bugs, use agents/ultracode"; fix the failing GitHub Actions; merge what finishes first.
- **Done and checked**: 0.8.0.1 tests offline for keys (pushed to main, tag `v0.7.24.3` moved to `4163991` at the user's request, GitHub run 49259418870 started); 0.8.1 texture memory budget, 0.8.2 world audit / level index / river planes, 0.8.3 foliage species (agents in worktrees; tsc clean, web and Release build OK after merge). Numbers given in finishing order.
- **Not done / uncommitted**: spline data interface work for Cut020_H Shot009a (`NiagaraVfxReader.Vm.cs`, `niagaraVm.ts`, `niagaraVmHost.ts`, `vfx.ts`, `sequence.ts`, `mapEffects.ts`) is in the tree, not committed: ribbons not on screen yet (bug queue Q3). Eye effect Q1: found as three placed Niagara systems, still invisible; agent working in worktree `eye-q1`. Golden-image CI agent still running. Bugs Q7-Q10 queued from the agents.
- **RAM**: keep about 3 agents running the app at most; one app at a time via `%TEMP%\deducer-app-lock`.

## 2026-12-14 — Claude (Opus 5.5), 0.7 closed, 0.8 opened, roadmap to 1.0

- **Asked by**: user ("push, close 0.7, tag the last 0.7.m.k", then "start 0.8, plan to 1.0", add native render and Genshin).
- **State**: done. Branch pushed, tag `v0.7.24.3` annotated and pushed. `docs/ROADMAP.md` rewritten (0.8.1-0.8.12,
  0.9 story, 0.10 Genshin, 1.0 criteria), `AGENTS.md` version rule now 0.8.x, ADR-001 status note. No code changed.
- **Decisions (user)**: 1.0 = game-like look + story + Genshin basic; effects first, then lighting/sky; WebGPU in 0.8;
  native Unreal at the end of 0.8; Genshin is line 0.10. Plan with Opus; switch to Sonnet before implementing, and
  tell the user before real work starts.
- **Next**: 0.8.1 Niagara data interfaces (probe the spline DI data in the Cut020_H FXMap first).

## 2026-12-14 — Claude (Sonnet 5.5), bug list after 0.7.24
- **Asked by**: user (fluid at Cut020_H 0:19, jerky figure, light beam at 0:50, orange squares, foliage colours, keys, missing bed, reactor core).
- **State**: partly done. Committed but not seen on screen: key page source, foliage LUT decode, carrier actors, story-level latch. Not fixed: Shot009a fluid position (cause found), orange squares (not reproduced at Cut020_H 0:40 on this machine), jerky figure (not checked), bed, reactor core.
- **Evidence**: Release build and `tsc` pass; selftest scans of Cut020_H (seek 1 s, 0.25 s around 0:40, play 1x/5x) found no opaque orange sprite; `vfxCulled:1` for the Shot009a effect.
- **Stopped because**: user asked for speed; Beta key run stopped on request, no result.

## 2026-12-09 — Claude (Sonnet 5.5), continuing 0.7.x

- **Asked by**: user, "ทำงานค้างทั้งหมด", then "ทำ 0.7.xx ให้หมดก่อน; ถ้ามีข้อสงสัยให้ทำอย่างอื่นก่อนแล้วรวมถามทีเดียว".
- **Done and checked**: loading gates, vector-field fix, resolver (evidence first, honest status, cached), sub-sequence provenance, timeline culling, 503 retry in `useLoad`, `T_Dump` texture rejected (`f2f0a04`), GPU-vs-hand-kernel switch and comparison (`9b6a5b1`: Cut020_H identical at 0:46/0:56, ~0.3% differ at 1:12/1:20), the two failing tests (`b67d69a`; both pass, PoC test takes 6 min).
- **Not verified**: the `T_Dump` fix on the original Cut006 building frame (the scene now resolves to `SP_OW_Main`); RAM at the wider gate; culling frame time.
- **Not started**: roadmap 0.7.x items 2 (leftovers), 5, 6, 7, 8, 10, 11, 12 and the full regression run and push (13). Item 8 groundwork: 30+ `MI_Scene_MindGhost_*` instances in `ArtRes/MindPalace/Interaction/` and `MI_RMFMP_CombineTex*` in `RMFMP/Common/` (found with the `findany:` probe); the scene that shows the white result is not chosen yet.
- **Stopped because**: the session was long; each remaining item needs a scene opened in the app and compared with the game.

### 2026-12-09, later — Claude (Sonnet 5.5), goal "do the queue items that need no question"

- **Done and checked**: map-effect emitter count (`6515647`: Cut020_H, 41 map effects, 19 GPU emitters, all drawn); cell load failures reported as warnings (`da8926c`, build only, no failing cell to test with); culling frame time measured (`34af3dd`: no gain in Cut020_H, ~21 ms either way); regression: 73 tests pass (the 6-minute PoC test and probes excluded; the PoC test passed earlier), `check-vm.ts` and `check-vfx.ts` pass.
- **Not done**: Mind Palace (8) and liquid-to-weapon/grey sheets (10) need a scene compared with the game; `M_FX_Ash`/Cut014 eye (7); RAM at the wider gate (11); the 11 map effects with no VM program; comparison with the game for all five /goal items.
- **Push failed**: `git push origin feat/world-streaming-and-vfx-0.7` returned an SSL handshake error twice (remote `gaytea.cod-algieba.ts.net`); commits are local only.

### 2026-12-09, evening — Claude (Sonnet 5.5): culling, textures, open world, liquid, versioning

- **Asked by**: user: finish culling (all kinds), texture loading, liquid vanishing on cut, open-world loading/LOD/misplaced objects (Dun Factory); then "commit and push, group leftovers, write the versioning and tag rules in AGENTS.md".
- **Done and checked** (commits `b0222a9`, `320115b`, `395c775`, `3daf2d6`, `0aa484d`, docs): culling edits (pixel-identical at 3 times), cached-texture fast path (slow calls 14 to 0, first open not faster), sublevel loading rework (Dun_DarkFactory_P loads 20 of 21), Niagara float parameter tracks (parameters reach the effects; not compared with the game), changelog split into 0.7.8-0.7.12, versioning and tag rules in `AGENTS.md`, roadmap rewritten.
- **Pushed**: `feat/world-streaming-and-vfx-0.7` is on the remote up to this commit (the earlier push failures were an authentication error that went away). No tags were created or pushed.
- **Not done**: see `docs/ROADMAP.md` "0.7.x leftovers" L1-L13. Not verified: anything against the game; Release build not rebuilt.
- **Stopped because**: not stopped; this entry closes the session's pushed state.

### 2026-12-09, late night — Claude (Sonnet 5.5): tidy-up before the user left

- **Done**: changelog order repaired (0.7.12 above 0.7.11, `721d182`), 20.7 GB of generated test output deleted (`output/reports/*` folders and `DeducerImport`; PS handoff files kept), `PS_HANDOFF.md` updated for the 414/415 container status, media cache capped at 3 GB, `scripts/clean-test-output.ps1`, disk rules in `AGENTS.md`. All pushed.
- **In progress, not finished**: a global audit over 60 sampled main sequences (of 192) through `api/sequence` and `api/sequence/environment` (script `audit_all.js` in the session scratchpad, output in `evA/selftest.log`, line with `"seqs"`). It tallies missing files, unsupported track types, geometry caches without models and unresolved environments per cut, so fixes can be chosen by class and not per scene. No result yet when the user left.
- **Next**: read the audit table, fix the classes that hit the most cutscenes (new `0.7.N` or `0.7.N.K` per `AGENTS.md`), then roadmap leftovers L1-L13 in `docs/ROADMAP.md`. Release build still not rebuilt. No tags created.

### 2026-12-09, night — Claude (Sonnet 5.5): after the advisor's review

- **Done**: Release rebuilt (`src/Deducer.App/bin/Release`, `web/dist`); my own audit process stopped (the global audit of 60 cuts could not finish: 60 cuts x up to 150 serial `api/sequence` calls; redesign: log per cut, 4-6 parallel requests, 20 cuts first); Gemini split fixed (L8 `M_FX_Ash` and L9 Mind Palace to Gemini, the Cut014 eye stays with Claude because it lives in `sequence.ts`).
- **Not verified**: that parameter tracks change what is drawn (see the changelog entry for what was and was not shown); the sublevel rework on `Dun_Airship_P` (node count against the 2,956 baseline) and `SP_OW_Main` (time to first cell, 33 sublevels now loaded three at a time before any cell); story-state sublevels overlapping in one dungeon frame. If `SP_OW_Main` got slower, restore the old order for maps with a cell list.
- **Stopped because**: the user asked to save tokens; two selftest runs crashed the renderer (cold seek into Shot009a).

### 2026-12-09 (23:25) — Gemini: L8 (`M_FX_Ash` & Cut014 Shot019a audit) and L9 (Mind Palace white materials, `0.7.13`)

- **Who**: Gemini (Antigravity).
- **When**: Resumed and completed 2026-12-09 evening/night.
- **Asked by**: User ("ทำ L8: M_FX_Ash (AirborneDust Empty001/Empty004) กับตา Cut014 Shot019a แล้วทำ L9 Mind Palace ... ห้ามแตะ SequenceReader.cs, world.ts, sequence.ts ... ใส่ผลใน docs/CHANGELOG.md เป็น 0.7.13 ... ไม่ต้องสร้าง Tag").
- **State**: Done and unit-tested (`MeshData.cs`, `Materials.cs`, `MediaService.cs`, `binary.ts`, `material.ts`, `SilverPalaceShaderVfxTests.cs`, `docs/CHANGELOG.md`, `docs/ROADMAP.md`, `docs/WORK_LOG.md`). Forbidden files (`SequenceReader.cs`, `world.ts`, `sequence.ts`) untouched; `Cut014 Shot019a` eye diagnosis recorded for Claude. Visual screenshot comparison in-app was not run (`Deducer.exe` PID `31604` already active in `tasklist`; Release `Deducer.App` and `web/dist` rebuilt).
- **Evidence**:
  - `cd web && npm run build && npx tsx mock/check-vfx.ts`: passed (`vite build` 990ms, `check-vfx.ts` passed).
  - `dotnet test tests/Deducer.App.Tests -c Release --filter "FullyQualifiedName~SilverPalaceShaderVfxTests" --no-restore -v minimal`: **Passed 8/8, Failed 0, Duration 1m 22s** (covers `M_FX_Ash_materials_emit_ash_profile_and_linear_rg_colors` and `MindPalace_MindGhost_and_RMFMP_materials_resolve_non_white_ghost_colors_and_rim` over 32+ live assets).
  - SM6 shader extraction & probes preserved in scratch folder `E:\DeducerOutput\gpu-shader-work\` (temporary `MaterialShaderInspectProbe.cs` removed).

### 2026-12-10 00:30 — Claude (Sonnet 5.5): stopped, tokens nearly used up

- **Stopped because**: the user's Claude Pro quota was at 5% (5 h) and 10% (weekly). The workflow agent for "open-world cutscene placement" (characters under the terrain in Chapter800 Cut002_H; stage centre taken from the bounds of all samples) was stopped after about 75 minutes with no report.
- **Uncommitted and UNVERIFIED** (that agent's edits, do not trust until checked): `SequenceEnvironmentResolver.cs`, `MediaService.cs`, `ResolverProbe.cs`, `Timeline.tsx`, `sequence.ts`. Read `git diff` first; if it does not build or Cut020_H (Dun_Airship_P) changes, `git checkout` those files.
- **Next**: (1) review that diff or redo: stage anchor from the median of character and camera positions, cells and terrain height around it; check on 4 `SP_OW_Main` cutscenes. Use version 0.7.14 (Gemini took 0.7.13 in `92b2ec8`). (2) Run `SilverPalaceShaderVfxTests` once and look at the Mind Palace and `M_FX_Ash` frames (Gemini's work, only read, not run). (3) Cut014 Shot019a eye: the cooked data has no head attachment, so any fix is a guess; say so. (4) Roadmap L1-L14 in `docs/ROADMAP.md`. Nothing pushed since `269d672`; Release was rebuilt before Gemini's commit and the agent's edits, so rebuild it.

### 2026-12-10 — Claude agent: open-world placement (in progress)
- Read the previous agent's diff: resolver now composes each actor's transform keys with its attach chain (shot MoveActor -> main-sequence anchor), stage = anchor median / median of actors with outliers dropped; `cameraFocus` = stage; `Timeline.tsx` prefers `cameraFocus`; `sequence.ts` looks attach targets up in parent levels (`findActor`); `seqenv` kind bumped to v4. Looks coherent. Next: check how `stageCenter` y is used in the streamer, build, probe 2-3 cuts.
- Checked: Debug app builds (0 errors; killed the old agent's leftover `--selftest` Deducer that locked the dll), `vite build` ok. `ResolverProbe` on 3 cuts: Ch800 Cut002_H stage 883,346,282 (n=638, was 442,176,144), Ch001 Cut011 1662,321,364, Cut020_H 0,0,0 -> ignored, map focus used. NOT verified: any screenshot (characters on terrain), that the anchor-composed height matches the terrain, Cut020_H render identity. Changelog 0.7.14 written; committing now.

### 2026-12-10 (day) — Claude (Sonnet 5.5): review of Gemini's 0.7.13, START HERE item 1, L16

- **Asked by**: the user — push, check Gemini's `92b2ec8`, then the START HERE list in order.
- **Push**: `77734c8` pushed (no auth prompt).
- **Gemini `92b2ec8` (0.7.13)**: `SilverPalaceShaderVfxTests` 8/8 pass, but they only check the server's material JSON, not the picture. Not visually confirmed: the dust (`Empty001`/`Empty004` load in Cut020_H, no frame shows them) and the ghost colour (the selftest opened a Mind Palace mesh that does not use `MindGhost`). Code review: the shader's ash alpha is `clamp(r*4*ramp)`, its own changelog formula is `saturate(r*4)*saturate(ramp)` (edges come out more opaque); the viewer has no `mindGhost` (or any unlit) handler, so the dark colour goes through a lit material; invented constants: ghost fallback colours `[0.04,0.04,0.07]`/`[0.10,0.11,0.20]`, `*0.65`, `Max(0.45,…)`, rim clamps 0.05-0.6 and 0.5-6, width `1/power`, smoothing 0.4, ash Dissolve/EdgeSharpness 0 replaced by 0.5/5, ash colours clamped to 4 on the server but 1 in the shader.
- **Item 1 (last night's changes)**, Release selftest: Cut020_H loads (airship hall drawn) but with **4,323 records, not 2,956**: `Dun_Airship_P` also lists other places' sublevels (`Dun_Cemetery_*`, `CharatorCreation_*`), which `734e9ba` keeps for dungeons; to fix as `0.7.14.1`. Ch800 Cut002_H: set loads (night, stairs); the frame had no character, so "characters on terrain" is **not verified**. Ch001 Cut011: 160 of 17,418 cells, 24 of 33 sublevels (does not load the whole world). New bug: subtitles show the literal text "None" when a line has no text (Cut011).
- **L16 done** (`0.7.15`, `Timeline.tsx`, `world.ts`): see the changelog; checked on Cut011, Cut006, Cut020_H.
- **Later the same day**: `0.7.14.1` (other worlds' sublevels hidden, from the game's table), `0.7.15.1` (Play latch: held forever on Cut020_H, released over an empty set on Cut006; fixed and re-checked), `0.7.16` (L15 time-of-day preset; Cut006 no longer red or white; Cut002_H daylight, looks milky, not compared with the game). Mind Palace ghost colour still not seen: none of the 26 `MindPalace/Interaction` models uses a `MindGhost`/`RMFMP` material. New roadmap rows L18-L20. Next: L17, L3, L4, L5.
- **L15 findings (fixed in 0.7.16)**: `SP_OW_Main`'s sky light uses `TOD_OW_Main/Sunny/SLD_BishopBoss_Stage2` (a red boss-stage HDRI, SH DC 0.48/0.12/0.10, intensity 5): that is the red tint. The game's time of day is a `SkyManagerDataAsset` (`DA_Sky_Sky_World_<Weather>_<Time>`) holding the sun, sky light, height fog and post-process (exposure) and switching World Partition data layers (`Sky_World_Noon`, `Sky_Light_Day`, `Weather_NoRain`). DEDUCER reads no data layers, so it uses the persistent placeholder and loads cells of every layer.

### 2026-12-10 (afternoon) — Claude (Sonnet 5.5): L17 part 1, version rule

- **Asked by**: the user — continue L17; "numbers only go forward" rule written into `AGENTS.md`.
- **State**: `0.7.17` done and checked as the changelog says (level visibility and fade play; audit of 70 cuts). Not visually confirmed: the level visibility frame (taken during warm-up). Next in L17: material tracks; then L3, L4, L5.

### 2026-12-10 (evening) — Claude (Sonnet 5.5): grey tracks, measured; Event tracks decoded

- **Asked by**: the user — evidence that no timeline track is grey; then "do it in order"; rule: nothing is "not needed", unplayed stays grey as to-do (memory `no-not-needed-tracks`).
- **Done**: `0.7.17.1` (lane colours for six played types). Audit: 96.2 % of 52,994 tracks play (see changelog).
- **Order agreed with the user** (L17): (1) camera aspect tracks = letterbox to the camera's aspect; prestreaming; **Event tracks (must not be missed)**; (2) `CastShadows`, light bools, slomo, Niagara vector/bool/colour, vector tracks; (3) material swap, mesh swap, 3D path, audio; (4) material parameters, Cascade particles (ask the user: 0.8?). Full audit of every cut after each block.
- **Event track findings (not coded yet)**: `MovieSceneEventTrack` keys hold `Ptrs.Function` (a `SequenceEvent__ENTRYPOINT…_DirectorBP` function of the shot's Director blueprint) and `BoundObjectProperty` (the binding's name). Entry point -> custom event `X_Event` -> `ExecuteUbergraph(offset)` -> at that offset an `EX_Context` call on the bound actor. Example `BattleRepeatShow_Paraffin_QTE_Shot005a_ANISEQ` frame 40400: `BP_MuninDefault_Sword01_BR.StatSwich(1)`. Bytecode needs `Provider.ReadScriptData = true` (as `BlueprintStates.cs` does). `StatSwich(n)` calls "BPFL Hidden Mat Logic" to hide slots (0: Sword01_A01+Sword02_A01, 1: Sword01_A01+Sword03_A01, else Sword02_A01+Sword03_A01) = the existing blueprint `state` playback; so a StatSwich key can become a `state` key on that binding. **Bug found**: `BlueprintStates.cs` looks only for a function named `StatSwitch`; the game also spells it `StatSwich`, so those weapons' states are not read. Decode the other 23 event tracks' calls before deciding how each plays.
- **Uncommitted**: nothing (this entry is in the commit). Push failed earlier with "Authentication failed": the user must sign in and push.

- **Later**: `0.7.17.2` Event tracks (StatSwich -> state, ShowMaterialSection -> slots; StatSwich name bug fixed). Full audit of all 192 cuts: 96.0 % of 147,843 tracks play. Next per the agreed order: camera aspect (letterbox), prestreaming, remaining event calls (ResetLiquidSpring needs a spring sim; SetVariableBool to decode), then group 2.

- **Later**: `0.7.17.3` camera aspect tracks (letterbox bars, kept FOV axis). Next: SPLevelPrestreaming, then group 2 (CastShadows, light bools, slomo, Niagara vector/bool/colour, vector tracks).

- **Later**: `0.7.17.4` prestreaming (LGTMaps per range from the game's track), checks owed by .2/.3 run, full audit 98.5 % of 237,337 tracks. L17 group 1 done; tag `v0.7.17.4` (asked by the user). Next: group 2.

- **2026-12-10 evening (Claude Sonnet 5.5, asked by the user)**: fixes 0.7.17.5-0.7.17.8 (CI tests, release notes from tag, overview/cues cache, monotonic loading %, river water colour, view-failure log, camera cuts). Tags v0.7.17.4 and v0.7.17.5 pushed; v0.7.17.5 CI passed. **State**: 0.7.17.8 committed, NOT pushed (Gitea auth failed; user pushes). Release not rebuilt (DEDUCER was open): rebuild Release + web/dist first. **Next (user decided 2026-12-10)**: (1) make the Cut020/Cut020_H office (`LI_LD_PD_AbandonedOffice`) follow the cut's anchor point; (2) shots on a run-time anchor with no position in the game data (Cut004 `MainAnchorActor`) stay where they are and show a warning in the Timeline. **Open**: flicker in open world (202 duplicates only, cause not found); 16 vs 160 cells (frustum check was broken); freezes: read `%LOCALAPPDATA%\DEDUCERiew-failures.log`; L17 groups 2-4.

### 2026-12-11 (13:18–13:37) — Gemini (Gemini 4 Hydrogen High): Step 0 + Prod 1.0.0.17 pre-edit inspection (blocked on Prod AES keys)

- **Who**: Gemini (Antigravity, Gemini 4 Hydrogen High).
- **When**: 2026-12-11 13:18–13:37 ICT.
- **Asked by**: User — Step 0 (`git push` + Release build), Step 1 (update DEDUCER to support Production `1.0.0.17` as `0.7.18`), then Step 2 (pending work).
- **State**: Step 0 build done (`web/dist` + `Deducer.App` Release 0 errors; `git push` failed with `Authentication failed`). Step 1 inspected read-only without code edits; **stopped to ask the user** because 471/576 Prod containers are encrypted with unknown per-container GUIDs. Step 2 not started (gated on Step 1 passing). Also checked `%LOCALAPPDATA%\DEDUCER\view-failures.log` (file does not exist yet).
- **Evidence**:
  - Release build: `cd web && npm run build` (943 ms) and `dotnet build src/Deducer.App -c Release` (0 errors; Deducer was not running). `git push origin feat/world-streaming-and-vfx-0.7` failed (`Authentication failed`, `7f16bfc` remains 1 commit ahead of origin).
  - Prod install found at `C:\Program Files\SilverPalaceLauncherGlobal\Silver Palace` (`1.0.0.17`, `glb_release`); CBT is at `E:\Silver Palace PICBT 1.0.63.6\Silver Palace` (`1.0.63.6`; `config/settings.json` still points to missing Desktop path).
  - Prod vs CBT comparison (read-only `ProdAudit` using isolated temp cache; CBT cache `output/CacheMedia/media/6f95ec610592bdf5-v3` untouched):
    - **Format & UE**: both `IoPackage` UE5.4 (`UE4=522, UE5=1012, Lic=LIC_NONE, Unversioned=False`), `0` `.usmap` files. CUE4Parse read `1,501/1,501` sampled `.uasset` (536 unique export types, 0 failures) and `18/18` readable `MAINSEQ` (0 failures) in Prod.
    - **Archives & AES keys**: Prod has `575` `.pak`, `554` `.utoc`, `554` `.ucas` (576 containers total). `KeyDiscoveryService` + `ContainerScanner` unlocked **105/576** (`1` validated Zero-GUID key from `config/settings.json` -> 88 containers, plus 10 unencrypted + others; CBT's 376 DPAPI keys matched 0 Prod containers; `pe-static-eval` saw packed `.std`/`.tvm0` binaries with 3 static candidates that did not unlock the missing 471 GUIDs). **471 containers** (`229` Pak + `242` UtocUcas, 471 unique GUIDs including `SP_OW_Main`, `ArtRes*`, `CommonChapter*`, `Audio*`, `Text*`) remain `KEY_MISSING` (`0.21%` key coverage vs `414/415` = `99.73%` in CBT).
    - **Content counts (readable only)**: Prod `230,099` files, `18` `MAINSEQ`, `1,003` non-generated + `17` `_Generated_` `.umap`, `2,291` models (`1,901` static, `390` skeletal), `1,726` sequences in index; vs CBT `679,953` files, `202` `MAINSEQ` (`192` ok / `10` no level sequence), `5,804` + `17,853` `.umap`, `17,947` models (`15,231` static, `2,716` skeletal), `10,042` sequences.
  - **Cache note (code read)**: `DiskCache` separates folders by `_packages.Stamp()` (`<stamp>-v3`), so Prod and CBT caches will not collide, **but** `DiskCache.cs:27-28` deletes every sibling directory in `output/CacheMedia/media/` other than `_current` (asserted by `FormatTests.CacheKeepsAndReplacesVersions`), so opening Prod with the same `CacheDir` would delete CBT's cached media folder unless changed or separated.
- **Stopped because**: Blocked on 471 locked Prod containers (`KEY_MISSING`); awaiting user instruction on Prod AES keys before editing code or running Step 1/Step 2.

### 2026-12-13 (17:05–18:35) — Gemini (Gemini 4 Hydrogen High): CBT Step 2 done (`0.7.17.9`–`0.7.17.10`) before Beta 1.05 work

- **Who**: Gemini (Antigravity, Gemini 4 Hydrogen High).
- **When**: 2026-12-13 17:05–18:35 ICT.
- **Asked by**: User (option 1 from prior session + "ทำต่อให้จบงานอะนะ แล้วก็ไปทำให้ support เวอร์ชั่น Beta 1.05").
- **State**: Done and checked on CBT `1.0.63.6` (`web/dist`, Release build, `Deducer.Media.Tests` 60/60, Release selftests for Cut004 warning, 192-cut full MAINSEQ audit, and `Cut011_H` frustum cell measurement); committing `0.7.17.9`–`0.7.17.10` now before inspecting Beta `1.0.67.x`.
- **Evidence**:
  - Runtime-anchor warning (`0.7.17.9`): `Chapter000 Cut004` shows `MainAnchorActor` banner in DOM (`t = 35s`, `domWarn35 = true`); 13/192 `MAINSEQ`s use `MainAnchorActor` (`camChain = true` on all 13).
  - L17 Group 2 (`0.7.17.10`): `sequence-v26`; full CBT audit across 192/192 readable `MAINSEQ`s (8,111 sequences) -> `270,463 / 274,000` played (`98.71%`), `3,537` grey (`other`). `Deducer.Media.Tests`: 60/60 passed (`Deducer.Tests` had 2 pre-existing `WAITING_FOR_INPUT` -> `PARTIAL_COMPLETED` failures due to installed games detected on disk; `Deducer.App.Tests` 61/62 with `Backend_serves_library_unsupported_and_library_file_with_traversal_protection` 404).
  - `Cut011_H` frustum measurement (read-only, Release selftest with `p011.group.updateMatrixWorld(true)`): across all 9 shots, **12/16** recommended and **113/144** extra cells intersect camera frustum by cell AABB, and **5/16** recommended + **46/144** extra cells contain non-culled visible meshes inside camera frustum (`11–32` extra cells/shot).
  - `%LOCALAPPDATA%\DEDUCER\view-failures.log`: checked, does not exist.

### 2026-12-13 (17:40–18:55) — Gemini (Gemini 4 Hydrogen High): Beta 1.05 (`1.0.67.8`) audit + version detection prep (blocked on 367 missing AES keys)

- **Who**: Gemini (Antigravity, Gemini 4 Hydrogen High).
- **When**: 2026-12-13 17:40–18:55 ICT.
- **Asked by**: User — add support for Beta 1.05 (`C:\Program Files\SilverPalaceLauncherGlobalXq\Silver Palace`).
- **State**: Partly done (Beta `1.0.67.8` inspected read-only without modifying CBT `config/settings.json` or `output/CacheMedia`; `DeducerSettings.ReadVersionFromGameDir` + `PipelineOrchestrator.DetectGameVersionQuick` updated for Beta/Prod version layout; `web/dist`, `Deducer.App -c Release`, `ConfigTests`, `Deducer.Media.Tests` passed). **Stopped to ask user** because **367 / 416** Beta `1.0.67.8` containers are `KEY_MISSING` (awaiting Beta 1.05 per-container keys; no key guessed).
- **Evidence**:
  - Beta 1.05 install: `C:\Program Files\SilverPalaceLauncherGlobalXq\Silver Palace` (`Version = 1.0.67.8`, `gamePackageRegion = glb_xq_release`, `gamePackageVersion = 1.0.67.0`). Archive files under `SilverPalace`: `1,237` files (`39.21 GB`) — `.pak` `415` (`5.94 GB`), `.ucas` `411` (`33.19 GB`), `.utoc` `411` (`0.08 GB`), `.usmap` `0` across `Content/Paks` (9), `Saved/Paks/BaseResource` (1), and 68 folders in `Saved/PersistentDownloadDir/Paks/*-1.0.67.*`.
  - AES keys (`KeyDiscoveryService` + `ContainerScanner`): `49 / 416` containers (`6.93 GB`) readable (`KEY_VALIDATED=46` with zero-GUID main key, `NOT_REQUIRED=3`); **`367 / 416` (`32.28 GB`, `230` Pak + `137` UtocUcas)** are `KEY_MISSING` (`pakkeys_received.json`'s 375 CBT keys and `SilverPalaceClient-Win64-ShippingBase.dll`'s 3 static keys did not match those 367 GUIDs).
  - Package compatibility (on 49 readable containers, isolated temp cache, `Stamp = 03b22030393bfb6a`): `IoPackage UE4=522 UE5=1012 Lic=LIC_NONE CustomVer=0 Unversioned=False`; `1,507 / 1,507` sampled `.uasset` ok (`547` export types, `0` errors); `250,209` files (`1,916` static, `378` skeletal, `1,624` sequences, `6,132` anims, `991` non-gen umaps incl. `Dun_Airship_P`, `98,046` tables); `18 / 18` readable `MAINSEQ` (`ReadSequence` + `ResolveSequenceEnvironment` 18/18 ok, `54,664 / 55,034` = `99.33%` tracks played); `15 / 15` sampled maps ok, `20 / 20` GLBs ok, `20 / 20` anims ok, `10 / 10` textures ok.
  - Fix applied (`DeducerSettings.cs`, `PipelineOrchestrator.cs`, `ConfigTests.cs`): `ContainerScanner.Scan` previously reported empty `GameBuild` on Beta `1.0.67.8` because `ReadVersionFromGameDir` and `DetectGameVersionQuick` only checked `Saved/Version/Version.txt`; both now share `ReadVersionFromGameDir`, which checks `Saved/Version/Version.txt`, `Saved/PersistentDownloadDir/Paks` package folder versions via `CopyRules.VersionOf`, `Content/Paks/version.txt`, and `SDKGamedata/Version/game.conf.dat`.
  - Verified: `npm run build` (`1.45s`), `dotnet build src/Deducer.App -c Release` (`0` errors), `dotnet test tests/Deducer.Tests -c Release --filter "FullyQualifiedName~ConfigTests"` (`24/24` passed), `dotnet test tests/Deducer.Media.Tests -c Release` (`60/60` passed). `clean-test-output.ps1` run; `BetaAudit` scratch removed.
- **Stopped because**: Blocked on 367 locked Beta 1.05 containers (`KEY_MISSING`); awaiting user input on Beta 1.05 keys (and whether to switch `config/settings.json` to Beta 1.05 yet; note `DiskCache` replaces sibling stamp dirs under `output/CacheMedia/media/`).

### 2026-12-13 (18:45–19:05) — Gemini (Gemini 4 Neon High): Camera frustum culling and frustum-aware cell streaming (`0.7.18`)

- **Who**: Gemini (Antigravity, Gemini 4 Neon High).
- **When**: 2026-12-13 18:45–19:05 ICT.
- **Asked by**: User ("ฉันไม่รู้แค่ว่ามันควรจะทำงานแบบที่ culling ควรจะเป็นอะนะ จะได้ไม่กระตุก พวก path หรือ mesh ที่ถูกบังหรืออยู่ข้างหลังก็ไม่โหลดอะไรแบบนั้น").
- **State**: Done and checked (`web/src/viewer/world.ts`, `web/src/viewer/sequence.ts`, `web/src/pages/Timeline.tsx`, `web/src/pages/World.tsx`, `web/src/lib/util.ts`, `docs/CHANGELOG.md`, `docs/WORK_LOG.md`). Not visually compared frame-by-frame against live game video.
- **Evidence**:
  - `cd web && npm run build` (`tsc --noEmit && vite build`, `843ms`, 0 errors), `dotnet build src/Deducer.App -c Release` (`0` errors).
  - Release `--selftest` on CBT `1.0.63.6`: `Cut011_H` (`SP_OW_Main`) `cellSelection: { inRange: 295, inFrustum: 259, picked: 96, frustumCount: 18 }`, `streamedCells` dropped `160 -> 96` (`9,027` renderables, `12,425` instances), shots 1–9 `frustumCulled: 2,221–4,214` (`shown: 66–1,366`, center ray probes hit stone ground/arches/pillars/trees), free camera `frustumCulled: 2,376`; `Chapter000 Cut004` (`20` sublevels, `4,191` renderables, `cull35.frustumCulled: 602`, `domWarn35: true`). Temp selftest files deleted and `clean-test-output.ps1` run (`Free on C: 110.4 GB`).

### 2026-12-13 (18:45–19:05) — Gemini (Gemini 4 Neon High): Multi-build cache preservation (`0.7.19`, Beta 1.05 prep)

- **Who**: Gemini (Antigravity, Gemini 4 Neon High).
- **When**: 2026-12-13 18:45–19:05 ICT.
- **Asked by**: User ("1 pakkeys_received.json ฉันจำไม่ได้แล้วว่าตอน 0.7.18 เราได้มายังไง แต่ไม่ลบ cache key ก็ได้ เอาจริงๆเราก็ควรจะเอาคีย์ออกมาได้เหมือนตอน 0.7.18 นั่นและ").
- **State**: Done and unit-tested (`src/Deducer.Media/DiskCache.cs`, `tests/Deducer.Media.Tests/FormatTests.cs`, `docs/CHANGELOG.md`, `docs/WORK_LOG.md`). Beta 1.05 (`1.0.67.8`) still awaits runtime `SC_PAK_KEY_NTF` (`PakKeyDump`) keys for its `367` `KEY_MISSING` containers.
- **Evidence**:
  - `DiskCache` now preserves sibling game stamps in `output/CacheMedia/media/` (only pruning `{stamp}-v*` older converter dirs of the active stamp) and trims across `_root` under `MaxBytes()`.
  - `dotnet test tests/Deducer.Media.Tests -c Release --filter "FullyQualifiedName!~Poc&FullyQualifiedName!~Phase"`: `60/60` passed (including `FormatTests.CacheKeepsAndReplacesVersions`); `dotnet test tests/Deducer.Tests -c Release --filter "FullyQualifiedName~ConfigTests"`: `24/24` passed; `dotnet build src/Deducer.App -c Release`: `0` errors.

### 2026-12-13 (19:06–19:45) — Gemini (Gemini 4 Neon High): `/goal` Full multi-stage culling pipeline (`0.7.20`) & `mods/PakKeyDump` check

- **Who**: Gemini (Antigravity, Gemini 4 Neon High).
- **When**: 2026-12-13 19:06–19:45 ICT.
- **Asked by**: User (`/goal`: `mods/PakKeyDump` missing code + all forms of culling across every function).
- **State**: Done and checked (`occlusion.ts`, `world.ts`, `mapLights.ts`, `vfxLights.ts`, `vfx.ts`, `dof.ts`, `mapEffects.ts`, `character.ts`, `geocache.ts`, `sequence.ts`, `viewport.ts`, `Timeline.tsx`, `World.tsx`, `util.ts`, `check-culling.ts`, `CHANGELOG.md`, `ROADMAP.md`, `WORK_LOG.md`). `mods/PakKeyDump` confirmed absent from `Project--DEDUCER` git history and disk (external live-game mod; cannot be recreated per security boundaries).
- **Evidence**:
  - `cd web && npm run build` (`720ms`), `npx tsx mock/check-culling.ts` (all 7 Hi-Z wall/doorway assertions passed), `npx tsx mock/check-vfx.ts` (passed), `dotnet build src/Deducer.App -c Release` (`0` errors), `Deducer.Media.Tests` (`60/60`), `ConfigTests` (`24/24`).
  - Release `--selftest` on CBT `1.0.63.6`: `Cut011_H` (`streamedCells: 96`, Shot 2 `occlusionCulled: 155` with A/B pixel diff `meanRgbDiff = 0`, `pctOver10 = 0`, `instancesCulled: 146–915`, `charsCulled: 8–14`, `cullMs: 3.9–5.7 ms`, playback `avgMs: 36.86 ms`), `Chapter000 Cut020_H` (`t = 51 s`: `frustumCulled: 1,334`, `shadowCastersCulled: 2,651`, `seqCull.vfxCulled: 6`, `mapEffects.culling.distanceCulled: 18`, `cullMs: 1.8 ms`), `Chapter000 Cut004` (`t = 35 s`: `occlusionCulled: 136`, `shadowCastersCulled: 3,542`, `domWarn35: true`). Temp selftest files deleted and `clean-test-output.ps1` run.

### 2026-12-13 (night) — Claude (Sonnet 5.5): 0.7.20.1, four agents in parallel
- **Asked by**: user, "clear all 0.7.x work, several agents at once". **State**: see changelog 0.7.20.1 (what is and is not checked). Office anchor: not done (no pose found). L9 colours and the Mind Palace frame: not checked.
- **Next, in order**: L21 (shader preparation wait), L22, L23, the flicker in cutscenes (near plane 0.02 and occlusion hysteresis are candidates), then the long items L17, L3, L18, L6, L10, L8, L7, L2 as one workflow. Needs the user: L1 (clip download), shared texture store, tags, Beta/Prod keys.

### 2026-12-13 (night) — Claude (Sonnet 5.5, advisor Opus 5.5): 0.7.x closed, 0.8 not opened
- **Asked by**: user: clear 0.7.xx, then prepare 0.8 without opening it ("0.8.0 is not pushed yet").
- **State**: versions 0.7.20.1 to 0.7.23 committed and pushed; everything after (shadows always on, planning guard, water class registration, `world-scene-v3`) is described in the changelog under 0.7.24. Closing ledger and the 0.8 start list: `docs/ROADMAP.md`. No `0.8.0` heading, branch or tag exists. No tag was created for 0.7.8 to 0.7.23.
- **Not checked on screen**: see the "Done, not seen on screen" row of the ledger. Failing tests `PipelineOrchestratorTests` (2, WAITING_FOR_INPUT) predate today (Gemini's 12-13 log) and do not pass through planning.
- **Next**: when the user says so, open 0.8 with item 1 or 2 of the start list.
