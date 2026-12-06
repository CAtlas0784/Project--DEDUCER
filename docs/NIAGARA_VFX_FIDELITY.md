# Niagara VFX Fidelity — ทำไม Effect ไม่เหมือนในเกม และควรแก้อย่างไร

> สถานะ: แผนแก้ (proposal) · ขอบเขต: Silver Palace (UE5.4) · เกี่ยวข้อง: `NiagaraVfxReader`, `web/src/viewer/vfx.ts`, `web/src/viewer/material.ts`, `VfxDebugPanel`, `SequenceReader` (`MovieSceneNiagaraSystemTrack`)

## 1. อาการ

Effect ทุกตัวในหน้า VFX / Timeline ออกมาเป็น **"ละอองลอยขึ้น"** แบบ particle emitter ทั่วไป ไม่ว่าจะเป็น NS ของดาบ, เวทย์, ฝุ่น, ประกายไฟ หรือ aura ของตัวละคร ก็เคลื่อนที่, จาง และให้สีแบบเดียวกันหมด ไม่เหมือนในเกม

สาเหตุไม่ใช่บั๊กจุดเดียว ตอนนี้ pipeline ไม่ได้ "เล่น" Niagara จริงเลย มันอ่านแค่ renderer + material แล้วใช้สูตรการเคลื่อนที่สำเร็จรูปสูตรเดียวกับทุก emitter

---

## 2. Root causes (อ้างอิงโค้ดปัจจุบัน)

### 2.1 ฝั่ง Reader — ข้อมูล behavior ของ emitter ไม่ได้ถูกอ่านจริง

| # | ปัญหา | ตำแหน่ง | ผล |
|---|---|---|---|
| R1 | `ExtractParameterHints` วนทุก export ของทั้ง system แล้วจับชื่อ property ที่ **มีคำว่า** `SpawnRate`/`Lifetime`/`SpriteSize`/`Color` ตัวที่เจอทีหลังทับตัวก่อน (last-write-wins) | [NiagaraVfxReader.cs:239](../src/Deducer.Media/NiagaraVfxReader.cs:239) | ทุก renderer ใน system ได้ค่า spawn/life/size/color **ชุดเดียวกัน** emitter แต่ละตัวจึงต่างกันไม่ได้ |
| R2 | ค่า default hard-code: spawn 18, life 1.4s, size 0.35, velocity `[0,0.8,0]` (ลอยขึ้น), สีส้ม `[1,0.65,0.25]` และ velocity **ไม่เคยอ่านจาก asset เลย** | [NiagaraVfxReader.cs:241-243](../src/Deducer.Media/NiagaraVfxReader.cs:241) | อ่านไม่เจอเมื่อไหร่ ทุกอย่างจะกลายเป็น "ไฟส้มลอยขึ้น" |
| R3 | `BurstCount = 8` เมื่อ spawn ≤ 0, `IsLooping = true` เสมอ, `SimulationStatus = "approximated"` เสมอ | [NiagaraVfxReader.cs:215-222](../src/Deducer.Media/NiagaraVfxReader.cs:215) | effect แบบ one-shot (hit, slash, explosion) วนซ้ำตลอด |
| R4 | ไม่อ่าน module stack ของ emitter (Spawn/Update scripts), curve DataInterfaces, `EmitterState` (duration/loop), `SpawnBurst_Instantaneous`, `bLocalSpace`, `SimTarget` (CPU/GPU), User Parameters | — | ไม่มีข้อมูลการเคลื่อนที่, ไม่มี curve over-life, ไม่รู้ว่าเป็น one-shot/loop |
| R5 | ไม่อ่าน renderer bindings (`ColorBinding`, `SpriteSizeBinding`, `SubImageIndexBinding`, `DynamicMaterialBinding`, `VelocityBinding`), ribbon settings (`UV0Settings`, `WidthBinding`, `TessellationMode`), mesh `MeshOrientation`/`FacingMode` | — | ส่ง material ไปได้ แต่ไม่รู้ว่า material ใช้ attribute ใดของ particle |

### 2.2 ฝั่ง Renderer (Three.js) — สูตรการเคลื่อนที่ถูก "แต่งขึ้นมาเอง"

| # | ปัญหา | ตำแหน่ง | ผล |
|---|---|---|---|
| W1 | ตำแหน่ง particle = `spread 0.28` + `sin/cos` wobble + ลอยขึ้นตาม `vy` สูตรเดียวทุก emitter | [vfx.ts:247-252](../web/src/viewer/vfx.ts:247) | ทุก effect ดูเป็นน้ำพุลอยขึ้น |
| W2 | ขนาด/สีใช้ `fade = sin(u·π)` ตายตัว และ **คูณสีให้มืด** แทนการลด alpha | [vfx.ts:248-270](../web/src/viewer/vfx.ts:248) | ไม่มี "size over life" / "color over life" ของจริง, translucent จางผิด |
| W3 | `subImageSize`, `alignment`, `facingMode` ถูกส่งมาแต่ **ไม่ถูกใช้** ใน vfx.ts | [vfx.ts](../web/src/viewer/vfx.ts) | ประกายไฟ (velocity-aligned) กลายเป็น billboard กลมๆ |
| W4 | Flipbook ใช้ `uTime` global ใน material shader ทุก particle จึงอยู่เฟรมเดียวกัน | [material.ts:162-167](../web/src/viewer/material.ts:162) | ใน Niagara, SubUV เดินตาม **normalized age ของแต่ละ particle** (หรือ random start frame) |
| W5 | Hack "radial falloff" ใส่ให้ทุก sprite ที่ไม่มี opacity/baseColor | [vfx.ts:86-105](../web/src/viewer/vfx.ts:86) | texture ของจริงถูกแทนด้วยจุดกลมเบลอ **ต้นเหตุหลักของลุค "generic particle"** |
| W6 | จำนวน particle ถูก clamp (sprite ≤ 48, mesh ≤ 36) และเป็น pool คงที่ ไม่มี spawn accumulator | [vfx.ts:112](../web/src/viewer/vfx.ts:112), [vfx.ts:147](../web/src/viewer/vfx.ts:147) | ความหนาแน่นผิด, burst ไม่มีจริง |
| W7 | Ribbon = คลื่น sin/cos ปลอม, Light = PointLight กะพริบ sin คงที่ | [vfx.ts:208-232](../web/src/viewer/vfx.ts:208) | trail ของดาบ/เวทย์ไม่ตามตำแหน่งจริง |
| W8 | หน่วย/แกนไม่สม่ำเสมอ: size หาร 100 (cm→m) แต่ velocity ไม่แปลง และไม่สลับแกน UE Z-up → three Y-up | [NiagaraVfxReader.cs:254](../src/Deducer.Media/NiagaraVfxReader.cs:254) | สเกล/ทิศผิดเมื่อเริ่มอ่านค่าจริง |
| W9 | ไม่มี local vs world space (particle ของ effect ที่เกาะ socket ไม่ทิ้งหางตามโลก), ไม่มี depth sort สำหรับ translucent | — | trail/smoke ที่ติดตัวละครดูแข็ง |

### 2.3 ฝั่ง "ลุค" (shading / post)

| # | ปัญหา | ผล |
|---|---|---|
| L1 | VFX ใช้ `buildMaterial()` ตัวเดียวกับ mesh (เส้นทาง lit `MeshStandardMaterial`) | Niagara material ส่วนใหญ่เป็น **Unlit + Emissive (HDR)** ×Particle Color เมื่อโดน lighting จึงดูหม่น |
| L2 | `emissiveIntensity` ถูก clamp ไว้ที่ 2.5 ([material.ts:86](../web/src/viewer/material.ts:86)), ACES exposure 0.88 ([viewport.ts:60](../web/src/viewer/viewport.ts:60)), **ไม่มี bloom** | ในเกม effect ใช้ค่า emissive 10–50+ แล้วปล่อยให้ bloom ทำ glow ที่นี่ค่าสูงถูกตัดหมด |
| L3 | ไม่มี soft particle (DepthFade) | sprite ตัดกับพื้น/ตัวละครเป็นเส้นแข็ง |
| L4 | ไม่ส่ง `Particle Color`, `Dynamic Parameter`, `Particle SubUV`, `Particle Relative Time` เข้า shader | material ที่ใช้ dissolve/erode/panner ตาม Dynamic Parameter ไม่ทำงาน |

---

## 3. แผนแก้แบ่งเป็นเฟส (เรียงตาม "ผลลัพธ์ที่เห็น / แรงที่ใช้")

### P0 — แก้ฝั่ง Renderer อย่างเดียว (ยังไม่ต้อง parse เพิ่ม) · เห็นผลเร็วสุด

1. **Particle material แยกจาก mesh material**: สร้าง `buildParticleMaterial(info)` ใน `material.ts`
   - Unlit (`MeshBasicMaterial`/`ShaderMaterial`) สี = `texture × instanceColor × emissive`, alpha = `texture.a × instanceColor.a`
   - Blend ตาม `info.blend`: Additive / Translucent (premultiplied) / Modulate / Masked
   - เอา clamp 2.5 ออก ให้ค่า HDR ผ่านไปได้
2. **Bloom แบบ selective**: เพิ่ม `EffectComposer` + `UnrealBloomPass` ใน `viewport.ts` โดย bloom เฉพาะ layer ของ VFX (หรือใช้ threshold > 1.0 กับ HDR render target)
3. **Per-particle SubUV**: ส่ง `instance attribute aSubImage` (float) ใน vertex shader แทน `uTime` global
   - `frame = floor(normalizedAge × cols × rows × playRate) + startFrame` (โหมด Linear) หรือ random (โหมด Random)
4. **ใช้ `alignment` / `facingMode` จริง**: `VelocityAligned` (ประกายไฟ/ฝน), `FaceCameraPlane`, `FaceCameraPosition`, `CustomFacingVector`
5. **ลบ radial-falloff hack** เมื่อ material มี texture ที่มี alpha (เก็บไว้เป็น fallback เฉพาะกรณีไม่มี texture เลยจริงๆ)
6. **Soft particles**: render depth ก่อน VFX pass แล้วทำ `alpha *= saturate((sceneDepth − particleDepth) / fadeDistance)`
7. **One-shot vs Loop + section-local time**: ใน Timeline ต้องใช้ `t − sectionStart` และหยุด spawn หลัง `duration` แทนการวนตลอด

**เกณฑ์ผ่าน P0**: เทียบ 5 effect อ้างอิง (ดู §5) แล้วสี/ความสว่าง/glow/รูปทรง sprite ใกล้เกม แม้การเคลื่อนที่ยังเป็น approximation

### P1 — Extraction ต่อ emitter (แก้ R1–R5)

1. **อ่านแยกต่อ emitter** ไม่ใช่ต่อ system: แต่ละ `NiagaraEmitter` (UE5: `VersionData[]` → `FVersionedNiagaraEmitterData`) → `SpawnScriptProps`, `UpdateScriptProps`, `EmitterSpawnScriptProps`, `EmitterUpdateScriptProps`, `RendererProperties`, `SimTarget`, `bLocalSpace`, `FixedBounds`
2. **Module recognition จาก parameter store**: อ่าน `UNiagaraScript.RapidIterationParameters` ซึ่งมี key ลักษณะ
   `Constants.<EmitterName>.<ModuleName>.<InputName>` เช่น
   - `Constants.Spark.SpawnRate.SpawnRate`
   - `Constants.Spark.InitializeParticle.Lifetime Min` / `Lifetime Max` / `Sprite Size` / `Color`
   - `Constants.Spark.AddVelocityInCone.Velocity Strength` / `Cone Angle`
   - `Constants.Spark.GravityForce.Gravity`, `Drag.Drag`, `CurlNoiseForce.Noise Strength`
   - `Constants.Spark.SubUVAnimation.Play Rate`, `Start Frame`, `SubUV Animation Mode`
   - `Constants.Spark.SpawnBurst_Instantaneous.Spawn Count` / `Spawn Time`
   - `Constants.Spark.EmitterState.Loop Behavior` / `Loop Duration`
   ส่งออกเป็น `modules: [{ name, stage: spawn|update, inputs: {…} }]` ต่อ emitter
3. **Curve DataInterfaces**: `NiagaraDataInterfaceCurve` / `ColorCurve` / `VectorCurve` / `Vector2DCurve` → ส่ง `FRichCurve` keys หรือ `ShaderLUT` (baked LUT) ไปฝั่ง client เพื่อทำ ScaleColor / ScaleSpriteSize / ScaleMeshSize over life
4. **Renderer bindings + ribbon/mesh settings** (R5)
5. **User Parameters override**: ค่า `User.*` จาก `NiagaraComponent.OverrideParameters` (ทั้ง component ใน world, attached VFX ของตัวละคร และ `MovieSceneNiagaraParameterTrack` ใน sequence)
6. **แปลงหน่วย/แกนที่เดียว**: cm → m และ UE (X fwd, Y right, Z up) → three (Y up) ใน reader และทำทุก vector field
7. ลบ `ExtractParameterHints` แบบ global ทิ้ง เก็บ default ไว้เฉพาะเมื่อ module ไม่ถูกพบ และตั้ง `SimulationStatus` ตามจริง: `moduleResolved` | `partial` | `approximated`

> ⚠️ **Verify on asset ก่อนเริ่ม P1** ใน cooked build, UE อาจ "bake out" rapid-iteration parameters เข้า constant table ของ `VMExecutableData` (`bBakeOutRapidIteration`) ถ้าเป็นแบบนั้น key `Constants.*` จะไม่อยู่ใน `RapidIterationParameters` แต่จะอยู่ใน `ScriptExecutionParamStore` / `VMExecutableData.InternalParameters` หรือเป็น literal ใน bytecode
> วิธีเช็ค: เปิด backend แล้วเรียก `GET asset/inspect?path=<NS_…>` กับ NS 2–3 ตัว (ตัวละคร / environment / sequence) แล้วดูว่า
> - export `NiagaraScript` มี `RapidIterationParameters` ที่มี key `Constants.*` และค่าหรือไม่
> - export `NiagaraDataInterface*Curve` มี keys หรือ `ShaderLUT` หรือไม่
> - CUE4Parse deserialize `VMExecutableData` (ByteCode, Attributes, Parameters) ได้หรือไม่
>
> ผลที่ได้จะเป็นตัวตัดสินว่า P1 ใช้ "module name matching" ได้เลย หรือต้องอ่าน constant table หรือ bytecode

### P2 — Module library ฝั่ง TypeScript (semantic emulator)

เขียน simulation ของ **module มาตรฐานของ Niagara** ที่ Silver Palace ใช้บ่อยจริง (นับจาก coverage report ใน §5) แทนสูตรใน `vfx.ts:247`

- Spawn: `SpawnRate` (accumulator แบบ fractional), `SpawnBurst_Instantaneous`, `SpawnPerUnit`
- Init: `InitializeParticle`, `ShapeLocation` (sphere/box/cylinder/ring/torus), `AddVelocity`, `AddVelocityInCone`, `AddVelocityFromPoint`, `InitialMeshOrientation`
- Update: `GravityForce`, `Drag`, `CurlNoiseForce`, `VortexVelocity`, `PointAttractionForce`, `SolveForcesAndVelocity`, `ScaleColor`, `ScaleSpriteSize`, `ScaleMeshSize`, `SpriteRotationRate`, `SubUVAnimation`, `UpdateMeshOrientation`
- Lifecycle: `EmitterState` (Self/System, Loop Once/Multiple/Infinite, Loop Duration, Loop Delay)
- Ribbon: ตาม `RibbonID` / `RibbonLinkOrder` จาก particle จริง (spawn per unit) ไม่ใช่ wave ปลอม
- Light renderer: ใช้ `Particles.Color` / `LightRadius` ต่อ particle (จำกัดจำนวน light แบบ priority)
- Particle pool ขนาดแปรผัน (`maxParticles` ประเมินจาก `spawnRate × lifetimeMax + burst`) ด้วย `InstancedMesh.count`

Module ที่ไม่รู้จัก → log เข้า coverage report แล้วข้ามไป (ไม่เดา)

### P3 — VectorVM interpreter (เฉพาะเมื่อ P2 ไม่พอ)

เฉพาะ emitter ที่ใช้ **custom module (scratch pad)** ของเกมเอง ซึ่ง P2 จะไม่รู้จัก ทางเลือกคือ interpret `VMExecutableData.ByteCode` (VectorVM เป็น register VM ที่ opcode ค่อนข้างจำกัด) ใน TS/WASM
- ทำได้เฉพาะ **CPU emitter**; **GPU emitter** (`SimTarget = GPUComputeSim`) ถูก compile เป็น HLSL และไม่มี bytecode → ต้องใช้ P2 หรือ fallback
- เริ่มด้วยการเช็คว่า CUE4Parse deserialize bytecode ได้ (ดู Verify ใน P1)
- ทางเลือกที่ fidelity สูงสุด: `UnrealRendererBackend` ตาม [ADR-001](ADR-001-MULTI-ENGINE-RENDERING.md) ให้ Niagara จริงของ UE รัน (ใช้เป็น ground truth สำหรับเทียบผลได้ด้วย)

---

## 4. Design decision ที่ต้องเลือก: Scrubbing ใน Timeline

ตอนนี้ `setTime(t)` เป็น **closed-form แบบ stateless** (ตำแหน่งคำนวณจาก `t` + seed ตรงๆ) จึง scrub ไปข้างหน้า/ถอยหลังได้ทันที เมื่อเพิ่ม module จริงจะต้องเลือกระหว่าง

| แนวทาง | ข้อดี | ข้อเสีย |
|---|---|---|
| **A. Closed-form ต่อ particle** | scrub ได้ O(1), deterministic | ได้เฉพาะ force ที่มีสูตรปิด: velocity คงที่, gravity (`p = p0 + v·t + ½g·t²`), linear drag (`v·(1−e^(−kt))/k`) ส่วน curl noise / collision / attraction ทำไม่ได้ตรงๆ |
| **B. Fixed-step simulation + checkpoint** | รองรับทุก module | ต้อง simulate จาก spawn time เมื่อ scrub ถอยหลัง ต้องเก็บ snapshot ทุก N วินาที และใช้ seeded RNG ต่อ particle |

**แนะนำ: Hybrid** คือใช้ A เป็นค่าเริ่มต้น (ครอบคลุม effect ส่วนใหญ่ของเกมแนว action) และสลับไป B ต่อ emitter เฉพาะเมื่อพบ module ที่ไม่มีสูตรปิด โดยเก็บ checkpoint ทุก 0.5s ของ section-local time ทั้งสองแบบต้องใช้ **seed ต่อ particle จาก (emitterIndex, spawnIndex)** เพื่อให้ scrub กลับมาแล้วได้ภาพเดิม

---

## 5. Validation

1. **Coverage report** ใน `VfxDebugPanel`: ต่อ emitter แสดง module ที่ recognized / unknown, curves ที่โหลดได้, SimTarget, loop mode และ `SimulationStatus` แล้วรวมเป็นสถิติทั้ง catalog (`GET vfx/coverage`) เพื่อจัดลำดับว่า module ไหนควรทำก่อนใน P2
2. **ชุดอ้างอิง 5–8 effect** (อย่างน้อย: ประกายไฟ velocity-aligned, ควัน translucent, aura ติด socket ตัวละคร, slash/trail ribbon, explosion one-shot, effect จาก sequence) แต่ละตัวจับภาพในเกม 3 จังหวะ (t=0.1s, กลาง, ใกล้จบ) แล้วเทียบ side-by-side
3. **Tests**: ต่อยอด `tests/Deducer.App.Tests/SilverPalaceShaderVfxTests.cs` และ `Phase11LightingVfxSceneTests.cs`
   - renderer ต่างกันใน system เดียวกันต้องได้ค่า spawn/lifetime/color ต่างกัน (กันไม่ให้ R1 กลับมา)
   - one-shot emitter ต้องได้ `IsLooping = false` และ duration ถูกต้อง
   - curve ที่อ่านได้ต้องมี key ≥ 2 และอยู่ในช่วง normalized age [0,1]
   - หน่วย: velocity/size อยู่ในหน่วยเมตรและแกน Y-up
4. **Frontend check**: scrub ไป-กลับใน Timeline แล้ว particle ต้องอยู่ที่เดิม (determinism)

---

## 6. ลำดับงานที่แนะนำ

1. รัน Verify (§3 P1) กับ NS 2–3 ตัว แล้วบันทึกผลลงเอกสารนี้
2. P0 ข้อ 1, 2, 5 (particle material + bloom + เอา hack ออก) จะเห็นความต่างมากที่สุดด้วยแรงน้อยที่สุด
3. P0 ข้อ 3, 4, 7 (per-particle SubUV, alignment, one-shot)
4. P1 + coverage report
5. P2 ทำ module ตามลำดับความถี่ใน coverage report
6. P3 / Unreal backend เฉพาะ effect ที่ยังไม่ผ่านหลัง P2
