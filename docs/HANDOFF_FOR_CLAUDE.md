# Handoff & Code Review — Map / UE 5.4 Pipeline & Niagara VectorVM

Generated: `2026-12-07 00:50 (+07:00)`

---

## 1. Current Working Tree (Uncommitted UE 5.4 / Map Fixes)

Modified tracked files from the UE 5.4 Cut014 FHD60 rendering & map-loading session:

| File | Summary of Changes |
| --- | --- |
| `src/Deducer.Media/WorldSceneReader.cs` | Fixed `ReadVector` / `ReadRotator` to unwrap `FScriptStruct { StructType: FVector / FRotator }` (previously all non-FastGeo `StaticMeshActor`s in `Dun_Airship` collapsed to `[0, 0, 0]`). Extended `IsNonVisualMesh` to filter `/BlockMeshes/`, `/OpenWorld_Test/`, and `SM_Ring01`. |
| `src/Deducer.Media/Engine/UnrealAssetAdapter.cs` | Fixed `EvalTrackTransformMatrix` channel normalization & raw Unreal Euler rotation; fixed `ExportMeshGlb` filename collision (`<sha8>_<meshStem>_<animStem>.glb`); excluded `/Prop/` and `/Weapon/` from `isCharacterSkel`; added architectural priority ranking (`Wall`/`Ceiling`/`Balcony`/`BanquetHall` over small clutter `Food_`/`Plate`/`BrokenDishes`) and proxy material filtering (`BasicShapeMaterial`, `MI_Decal_`, `WorldGridMaterial`); raised sequence world node budget to `700` (`ReadPage(map, 0, 3000)`); implemented multi-shot `CollectSeqContent` + global `actorFrames` with `frameCount` clamp `18000` (for full 66.63s @ 60fps). |
| `src/Deducer.Media/Engine/UnrealRendererBackend.cs` | Switched to `-ExecCmds` with `DEDUCER_UE54_DEFER_CAPTURE=1` and `DEDUCER_UE54_IMPORT_BATCH_LIMIT=55` batch loop; added `frame_*.png` + `frame_*.jpg` sorting in `encode_mp4.py`; raised UE timeout clamp to `3600s` and mux timeout to `600s`. |
| `scripts/ue54_scene_importer.py` | Fixed coordinate & `FQuat::Rotator()` transforms; hashed texture/mesh asset names; added `override_animation_data` + `ALWAYS_TICK_POSE_AND_REFRESH_BONES` + `bounds_scale=500`; upgraded to 10 `MASTER_MATERIALS` (`v7`); looped `delete_all_material_expressions` until 0 (UE 5.4 deletes every other expression on a single call); set `used_with_skeletal_mesh`, `used_with_instanced_static_meshes`, `used_with_morph_targets`; added Slate-tick shader-ready gate (`register_slate_post_tick_callback` + `ShaderCompileWorker.exe` check) and batched GLB import with `collect_garbage()`. |
| `tests/Deducer.App.Tests/Phase5UnrealBackendPocTests.cs` | Added `[Trait("Category", "FullRender")] Cut014_full_timeline_fhd60_ue54_mp4` (`1920x1080`, `60 fps`, `0s–66.633s`, copies to `output/videos/Cut014_UE54_FHD60_FullTimeline.mp4`). |
| `unreal_poc/DeducerUe54Poc/Config/DefaultEngine.ini` | Enabled `bDeveloperMode=True` for PythonScriptPlugin. |
| `docs/CHANGELOG.md` | Updated changelog entry. |

### Verified Outputs & Builds
- **Final FHD60 Video**: `output/videos/Cut014_UE54_FHD60_FullTimeline.mp4` (`1920x1080`, `60.00 fps`, `3,998` frames, `66.63s`, `570.59 MB`). Six frames (`t = 3s, 15s, 28s, 30s, 45s, 60s`) extracted directly from the `.mp4` and visually verified full color (no `WorldGridMaterial` checkerboard, no black silhouettes).
- **UE 5.4 PoC Tests**:
  - `Phase5UnrealBackendPocTests&Category!=FullRender`: `3/3` passed.
  - `Cut014_full_timeline_fhd60_ue54_mp4`: `1/1` passed.
- **Release Build**: `dotnet build src/Deducer.App/Deducer.App.csproj -c Release --no-restore -v minimal` -> `0 Error(s)`.
- **Non-UE5.4 Test Suite**: `75 passed, 3 failed, 78 total` (`11m 19s`). The 3 pre-existing/harness failures are:
  1. `Phase10UnrealReadinessTests.Unreal_importer_passes_offline_mock_verification_for_master_materials_slots_sockets_and_capture` — `scripts/test_ue54_importer_offline.py` mock `unreal` module lacks `unreal.Paths.project_content_dir()` added in `ue54_scene_importer.py` (`AttributeError: module 'unreal' has no attribute 'Paths'`).
  2. `MultiEngineAndPocTests.NativeRenderingPoc_renders_all_8_real_silver_palace_assets` (line 230).
  3. `SilverPalaceTimelineTests.SequenceEnvironmentResolver_resolves_SP_OW_Main_and_shot_ANIMap` (line 66, resolved `PeerageDistr...` instead of `SP_OW_Main`).

---

## 2. UE 5.4 Pipeline Root Causes Fixed

1. **Repeat-run `WorldGridMaterial` checkerboard**: `-ExecutePythonScript` ran the entire script in a single Engine tick (`Frame 2`), exiting before async DDC shader maps bound via `ProcessAsyncResults()`. Fixed by deferring `capture_shots()` inside `register_slate_post_tick_callback` after a `128x128` warmup capture + `ShaderCompileWorker.exe` idle check + 30 Slate ticks, and persisting `used_with_skeletal_mesh`, `used_with_instanced_static_meshes`, `used_with_morph_targets`.
2. **Black silhouette after material rebuild (`v6` -> `v7`)**: `unreal.MaterialEditingLibrary.delete_all_material_expressions(mat)` in UE 5.4 only removes alternating expressions per call, leaving orphan nodes while `get_num_material_expressions(mat) == 0` skipped rebuilding `BaseColor`. Fixed by looping `delete_all_material_expressions` until `0` and verifying `BaseColor` exists before saving.
3. **Multi-shot GLB import OOM**: Importing 232+ skeletal+anim GLBs in one UE Editor process hit `62.74 GiB` virtual memory. Fixed by batching `55` uncached GLBs per UE process with `collect_garbage()` every 15 imports.

---

## 3. Open Map & Material Bugs (Shared: DEDUCER WebGL & UE 5.4)

> **Important confirmation**: Claude's commit `b4bcdb3` (`isPresentationSublevel` in `web/src/viewer/world.ts`) did **NOT** break map loading or textures — it properly filters `/LD/`, `_Gameplay`, `_Proxy`, `_Sound`, `_ProbeGI`, `_OB_` blockout sublevels in DEDUCER WebGL.

Remaining map fidelity gaps observed in `Cut014` (`Dun_Airship`):

1. **Bug A — `UTexture2DArray` single-slice fallback (orange/black striped walls, balconies, stairs)**:
   - Architectural materials like `MI_Dungeon_Airship_In_BanquetHall_01_TexArray`, `02_TexArray`, `Boss_01_TexArray` export `BaseMap_Slice0..5` in `extraTextures`, but `Materials.cs` (`ToPbr`), `web/src/viewer/material.ts`, and `M_Deducer_WorldEnv` (`ue54_scene_importer.py`) only bind `BaseMap_Slice0`.
   - **Next step**: Support multi-slice `Texture2DArray` sampling / vertex-color or UV-tile slice selection in both `material.ts` and `M_Deducer_WorldEnv`.
2. **Bug B — `*_Mask` architectural materials have `baseColorTexture = null` (flat white/grey floors & columns)**:
   - Materials such as `MI_Dungeon_Airship_In_BanquetHall_B_Ornate_04_Mask`, `_07_Mask`, `_08_Mask`, `_09_Mask`, `_16_Mask`, `_23_Mask`, `_31_Mask` carry only `extraTextures: ['Mask', 'DetailNormalMap']`. Because cooked UE 5.4 master materials have stripped HLSL node graphs, `BaseColor` falls back to `WhiteSquareTexture` / solid white.
   - **Next step**: Resolve material layer textures / RGB mask blending rules in `MaterialReader` + `Materials.cs` + `material.ts` / `ue54_scene_importer.py`.
3. **Bug C — Partial map geometry (gaps showing sky)**:
   - `UnrealAssetAdapter.cs` caps `ReadPage(map, 0, 3000)` and `700` nodes around a single `focusCenter` (median camera); `ue54_scene_importer.py` caps `inst_list[:64]`; `WorldSceneReader.cs` does not yet extract `SplineMeshComponent`, `DecalActor`, `Foliage`, or `SkyDome/Vista`; cooked `LevelStreamingDynamic` lacks visibility flags.
   - **Note for DEDUCER WebGL**: The `ReadVector`/`ReadRotator` `FScriptStruct` fix in `WorldSceneReader.cs` already fixes `Dun_Airship` `StaticMeshActor` world placement in DEDUCER's `Timeline` and `World` tabs as well, though `Timeline.tsx` still intentionally caps `rangeScale: 0.5`, `maxSublevels: 24`, and `512px` textures for WebView2 performance.

---

## 4. Code Review of Claude's Recent Work (`6235ead`, `c8349dd`, `b4bcdb3`, `NiagaraVmProbe.cs`)

### Verification Checks Run
- `cd web && npx tsc --noEmit`: **Passed** (`0` TypeScript errors).
- `cd web && npx tsx mock/check-vm.ts`: **Passed** (`unknown params: []`, `unsupported DI: []`, `scrub stable: true` on `shot009a_002.json`).
- `dotnet test` (non-UE5.4 suite): All Niagara / VectorVM / Material / World tests passed (`75/78`; the 3 failures are unrelated to Niagara VM, listed in Section 1).

### Strengths
- `src/Deducer.Media/NiagaraVm.cs`: Clean, minimal, well-documented UE 5.4 legacy `EVectorVMOp` decoder (validated across 93,456/93,456 scripts).
- `src/Deducer.Media/NiagaraVfxReader.Vm.cs`: Clean extraction of `CachedScriptVM`, `ScriptExecutionParamStore`, `ResolvedDataInterfaces` (curves, SubUV, arrays), and `User.*` parameter defaults.
- `web/src/viewer/niagaraVmHost.ts` & `vfx.ts`: Deterministic 60 Hz simulation with checkpoints, clean fallback to closed-form `evaluateEmitterAtTime` on GPU sims or VM errors, and `NiagaraVfxGroup.useVm` toggle.

### Issues & Bugs Found
1. **`[Bug - Medium]` `Array::Length` stride hardcoded to `1` (`web/src/viewer/niagaraVmHost.ts:300-304`)**:
   - `const per = 1` divides `fn.values.length` by `1` regardless of array element type. For `NiagaraDataInterfaceArrayPosition` / `Vector` (`per=3`) or `Color` / `Vector4` (`per=4`), `Length()` returns 3x–4x too many elements.
2. **`[Bug - Medium]` `Array::Get` always writes float32 (`web/src/viewer/niagaraVmHost.ts:292-299`)**:
   - Writes `outs[c].f[i]` even when `fn.dataInterface === 'NiagaraDataInterfaceArrayInt32'` (should write `outs[c].i[i]` for int arrays so downstream int ops don't read IEEE-754 float bits).
3. **`[Bug - Low/Medium]` `ParticleSpawnScriptInterpolated` `PREV_*` parameters (`web/src/viewer/niagaraVmHost.ts:177-185`)**:
   - Both 640-byte engine frames write the same `ctx`, and `PREV_*` parameters strip `PREV_` and read current-frame values instead of `t - dt` values.
4. **`[Perf/Memory - Medium]` Unbounded `checkpoints` map (`web/src/viewer/niagaraVmHost.ts:45, 96`)**:
   - Saves a full `cloneState` every `0.5s` without eviction/cap. On long cutscenes (e.g. 66s `Cut014` with multiple Niagara systems), memory grows continuously until `dispose()`. Consider capping or thinning older checkpoints.
5. **`[Cleanup - Low]` Untracked `tests/Deducer.App.Tests/NiagaraVmProbe.cs`**:
   - Temporary probe file still untracked in `tests/Deducer.App.Tests/`. Recommend removing it or converting key cases (`NiagaraVm.Decode`, `ReadVmProgram`) into standard `[Fact]` unit tests.
6. **`[Minor]` System script RNG (`web/src/viewer/niagaraVmHost.ts:107`)**:
   - System scripts borrow `s.emitters[0]?.rng` rather than a dedicated system `Rng`, coupling emitter 0's random stream to system updates.

---

## 5. File Ownership Boundaries (Avoid Merge Conflicts)
- **UE 5.4 / World / Map Pipeline**: `scripts/ue54_scene_importer.py`, `scripts/test_ue54_importer_offline.py`, `src/Deducer.Media/Engine/UnrealAssetAdapter.cs`, `src/Deducer.Media/Engine/UnrealRendererBackend.cs`, `src/Deducer.Media/WorldSceneReader.cs`, `tests/Deducer.App.Tests/Phase5UnrealBackendPocTests.cs`.
- **Niagara VectorVM Pipeline (Claude)**: `src/Deducer.Media/NiagaraVm.cs`, `src/Deducer.Media/NiagaraVfxReader*.cs`, `src/Deducer.App/Backend.cs`, `src/Deducer.Media/MediaService.cs`, `web/src/viewer/niagaraVm*.ts`, `web/src/viewer/vfx*.ts`, `tests/Deducer.App.Tests/NiagaraVmProbe.cs`.
