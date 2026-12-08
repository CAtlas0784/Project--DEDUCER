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
- [ ] **หมวด 3 — แก้บั๊ก VectorVM + `M_FX_Ash` + `Cut014 Shot019a` Eye** *(กำลังจะเริ่ม)*
  - [ ] `web/src/viewer/niagaraVmHost.ts`: `Array::Length` stride, `Array::Get` int32, แยก `sysRng`, `PREV_*` (`prevCtx`), cap `checkpoints` (`MAX_CHECKPOINTS = 48`) + tests ใน `web/mock/check-vm.ts`.
  - [ ] ตรวจและแก้ `M_FX_Ash` (`AirborneDust` `Empty001`/`Empty004`).
  - [ ] ตรวจและแก้ `Cut014 Shot019a` eye (3 Niagara systems ที่ยังไม่ attach ช่วง t=25s).
- [ ] **หมวด 4 — Mind Palace White Materials** (`MI_Scene_MindGhost*`, `MI_RMFMP_CombineTex*`)
- [ ] **หมวด 5 — แก้ Pre-existing Test Failures 3 ตัว + Regression เต็มชุด + Push**
  - [ ] `Phase10UnrealReadinessTests` (`scripts/test_ue54_importer_offline.py` mock `unreal.Paths.project_content_dir()`)
  - [ ] `SilverPalaceTimelineTests.SequenceEnvironmentResolver_resolves_SP_OW_Main_and_shot_ANIMap`
  - [ ] `MultiEngineAndPocTests.NativeRenderingPoc_renders_all_8_real_silver_palace_assets`
