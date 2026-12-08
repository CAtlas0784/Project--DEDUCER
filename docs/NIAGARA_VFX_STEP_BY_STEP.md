# Niagara VFX — คู่มือทำทีละขั้น (สำหรับ AI/คนที่จะลงมือแก้)

> อ่าน [NIAGARA_VFX_FIDELITY.md](NIAGARA_VFX_FIDELITY.md) ก่อน เพื่อเข้าใจว่าทำไมต้องแก้
> เอกสารนี้บอก **ลำดับ วิธีดู และเกณฑ์ว่าเสร็จ** แต่ **ไม่ได้บอกโค้ดสำเร็จรูป** ให้เปิดไฟล์จริงแล้วตัดสินใจตามสิ่งที่เห็น เพราะโค้ดอาจเปลี่ยนไปจากตอนที่เขียนเอกสารนี้แล้ว

---

## กฎเหล็ก (ต้องทำตามทุกขั้น)

1. **ดูก่อนแก้**: ก่อนแก้ไฟล์ไหน ให้อ่านไฟล์นั้นทั้งไฟล์ และค้นหาว่ามีใครเรียกใช้ฟังก์ชันนั้นบ้าง (`grep`) ถ้าสิ่งที่เห็นไม่ตรงกับเอกสาร ให้ **เชื่อโค้ด** แล้วจดความต่างลงในส่วน "บันทึกหน้างาน" ท้ายไฟล์นี้
2. **ทำทีละขั้น**: ทำเสร็จหนึ่งขั้นแล้วต้อง build ผ่าน ทดสอบผ่าน และให้คนดูภาพก่อน จึงไปขั้นถัดไป ห้ามรวมหลายขั้นใน commit เดียว
3. **ห้ามเดาค่า**: ถ้าอ่านค่าจาก asset ไม่ได้ ห้ามใส่ตัวเลข "ที่ดูสวย" แทน ให้ส่งค่าว่าง/`null` พร้อมคำเตือนใน `Warnings` และให้ฝั่ง renderer ใช้ fallback ที่ **มองออกว่าเป็น fallback** (เช่นสีชมพู debug) ไม่ใช่สีส้มที่ดูเหมือนของจริง
4. **แก้ให้น้อยที่สุด**: แก้เฉพาะที่ขั้นนั้นต้องใช้ ห้าม refactor, เปลี่ยนชื่อ หรือจัด format ไฟล์ที่ไม่เกี่ยว ถ้าเห็นปัญหาอื่น ให้จดลง "บันทึกหน้างาน" แทนการแก้ไปด้วย
5. **อย่าบอกว่าเสร็จถ้ายังไม่ได้ดูภาพ**: เกณฑ์ผ่านส่วนใหญ่เป็นเรื่องของภาพ ต้องให้คนเปิดหน้า VFX หรือ Timeline ดูจริง
6. **ติดเมื่อไหร่ให้หยุดแล้วรายงาน** อย่าวนแก้เกิน 2 รอบด้วยวิธีเดิม

### คำสั่งที่ใช้บ่อย (ให้ตรวจก่อนว่าใช้ได้จริงใน repo นี้)
- Backend build: `dotnet build` ที่ root (ดู `.sln` ที่มีอยู่)
- Backend tests: `dotnet test tests/Deducer.App.Tests`
- Frontend: ใน `web/` ดู `package.json` ว่าคำสั่ง `typecheck`/`build`/`dev` ชื่ออะไร
- ดูข้อมูล VFX ที่ backend ส่งมา: `GET vfx?path=<NS path>`
- ดู raw properties ของ asset: `GET asset/inspect?path=<path>`

---

## ขั้น 0 — เตรียมชุดอ้างอิง (ห้ามข้าม)

**เป้าหมาย**: มีของจริงไว้เทียบ ไม่อย่างนั้นจะไม่รู้ว่าแก้แล้วดีขึ้นหรือไม่

1. เปิด `GET vfx/catalog` แล้วเลือก NS 5–8 ตัวที่หน้าตาต่างกัน เช่น
   - ประกายไฟ/spark (คาดว่าเป็น velocity-aligned)
   - ควัน/ฝุ่น (translucent)
   - aura ที่ติดตัวละคร (มี attach socket)
   - slash/trail (ribbon)
   - ระเบิดหรือ hit (one-shot)
   - effect ที่ใช้ใน sequence หน้า Timeline
2. เก็บภาพหรือคลิปจากในเกมของแต่ละตัว (ผู้ใช้เป็นคนเตรียม)
3. เก็บภาพจาก DEDUCER ตอนนี้ไว้เป็น "ก่อนแก้"
4. เขียนรายชื่อ path ทั้งหมดลงใน "บันทึกหน้างาน"

**เสร็จเมื่อ**: มีรายชื่อ path และภาพก่อนแก้ครบ

---

## ขั้น 1 — สำรวจข้อมูลจริงใน asset (Verify)

**เป้าหมาย**: รู้ว่าไฟล์ cooked ของเกมนี้มีข้อมูลอะไรให้อ่านได้บ้าง ทุกขั้นหลังจากนี้ขึ้นกับผลของขั้นนี้

1. เรียก `GET asset/inspect?path=<NS>` กับ NS จากขั้น 0 อย่างน้อย 3 ตัว
2. ไล่หาแล้วจดคำตอบของแต่ละคำถามลง "บันทึกหน้างาน"
   - export ชนิด `NiagaraScript` มี property `RapidIterationParameters` หรือไม่ และข้างในมีชื่อแบบ `Constants.<Emitter>.<Module>.<Input>` หรือไม่ (ยกตัวอย่างชื่อจริงมา 5–10 ชื่อ)
   - มี export ชนิด `NiagaraDataInterfaceCurve` / `ColorCurve` / `VectorCurve` หรือไม่ และข้างในมี keys หรือ `ShaderLUT` หรือไม่
   - `NiagaraEmitter` เก็บข้อมูลไว้ตรงไหน: ตรง property ของ emitter เอง หรือใน `VersionData[]`
   - มี `SimTarget` หรือไม่ (CPU หรือ GPU)
   - มี `bLocalSpace` หรือไม่
   - renderer properties มีชื่อ binding อะไรบ้าง (เช่น `ColorBinding`, `SubImageIndexBinding`)
3. ถ้า inspect ตัดข้อมูลจนดูไม่ครบ ให้เพิ่ม `maxChars` หรือเขียน test ชั่วคราวที่ dump property ออกมา (ไม่ต้อง commit)

**เสร็จเมื่อ**: ตอบได้ครบทุกข้อพร้อมตัวอย่างจริง
**ถ้าไม่พบ `Constants.*`**: หยุด แล้วรายงานผู้ใช้ก่อนทำขั้น 5 (ขั้น 2–4 ยังทำต่อได้ เพราะเป็นงานฝั่ง renderer)

---

## ขั้น 2 — Particle material แยกจาก mesh material

**ไฟล์ที่ต้องดู**: `web/src/viewer/material.ts`, `web/src/viewer/vfx.ts` (ช่วงที่เรียก `buildMaterial`) และ `web/src/lib/api.ts` (type `MaterialInfo`)

**ดูหน้างานก่อน**
- `buildMaterial` คืน material ชนิดไหนในแต่ละ profile/blend ตอนนี้
- material ของ NS ในชุดอ้างอิงมีค่า `blend`, `profile`, `emissive`, `opacity`, `flipbook` เป็นอะไร (ดูจาก `GET vfx`)
- `instanceColor` ของ `InstancedMesh` มีผลกับ material นั้นจริงหรือไม่

**สิ่งที่ต้องได้**
- particle ใช้ material แบบ **unlit** ที่สี = texture × สีของ particle × emissive และ alpha = alpha ของ texture × alpha ของ particle
- blend เป็นไปตาม `info.blend` (additive / translucent / masked / modulate)
- เลิก clamp ค่า emissive ที่ 2.5 **เฉพาะของ particle** (อย่าไปแตะ mesh เพราะอาจทำให้ตัวละครสว่างเกิน)
- จะทำเป็นฟังก์ชันใหม่หรือเพิ่ม option ให้ `buildMaterial` ก็ได้ ให้เลือกตามโครงโค้ดจริง

**ระวัง**: อย่าทำให้ material ของ mesh/ตัวละครเปลี่ยน ต้องเปิดหน้า Models หรือ Character ดูว่ายังเหมือนเดิม

**เสร็จเมื่อ**: build ผ่าน, effect ในชุดอ้างอิงไม่โดนแสงแล้วหม่นลงอีก, หน้าอื่นไม่เปลี่ยน

---

## ขั้น 3 — เอา radial-falloff hack ออก (แบบมีเงื่อนไข)

**ไฟล์**: `web/src/viewer/vfx.ts` (บล็อก `onBeforeCompile` ที่ทำ `smoothstep` วงกลม)

**ดูหน้างานก่อน**: นับว่าใน NS ชุดอ้างอิง มีกี่ renderer ที่เข้าเงื่อนไข hack นี้ และ material ของตัวพวกนั้นมี texture หรือไม่

**สิ่งที่ต้องได้**: ใช้ hack เฉพาะเมื่อ **ไม่มี texture เลยจริงๆ** และเมื่อใช้ ให้ขึ้นคำเตือนใน `VfxDebugPanel` ว่าเป็น fallback

**เสร็จเมื่อ**: sprite ที่มี texture แสดง texture จริง ไม่ใช่จุดกลมเบลอ

---

## ขั้น 4 — Bloom

**ไฟล์**: `web/src/viewer/viewport.ts`

**ดูหน้างานก่อน**
- loop การ render อยู่ตรงไหน (ค้นหา `renderer.render(`) มีที่เดียวหรือหลายที่
- มี post-processing อยู่แล้วหรือไม่
- หน้าไหนใช้ viewport นี้บ้าง (Models, World, Timeline, …)

**สิ่งที่ต้องได้**
- เพิ่ม bloom (เช่น `EffectComposer` + `UnrealBloomPass` จาก `three/examples/jsm`) ให้ค่า HDR ที่สูงเกิน threshold เรืองแสง
- ต้องมีปุ่มหรือ setting เปิดปิด bloom และให้ค่า default ไม่ทำให้ฉากปกติสว่างเกิน
- เปลี่ยนขนาดหน้าต่าง (resize) แล้ว composer ต้องเปลี่ยนตาม

**ระวัง**: ถ้าทำแล้วฉาก World หรือตัวละครเรืองแสงผิด ให้ทำเป็น selective bloom (เฉพาะ layer VFX) หรือปรับ threshold อย่าไปลดค่า emissive ของ VFX

**เสร็จเมื่อ**: effect ในชุดอ้างอิงมี glow, ฉากทั่วไปยังดูเหมือนเดิมเมื่อเทียบกับภาพก่อนแก้, FPS ไม่ตกจนใช้งานไม่ได้

---

## ขั้น 5 — Reader: อ่านข้อมูลแยกต่อ emitter

> ทำขั้นนี้ได้ก็ต่อเมื่อขั้น 1 พบข้อมูลจริง วิธีอ่านให้ยึดตามโครงสร้างที่ขั้น 1 เจอ ไม่ใช่ตามเอกสารนี้

**ไฟล์**: `src/Deducer.Media/NiagaraVfxReader.cs`, record ใน `api.ts` ที่ต้องตรงกัน

**ดูหน้างานก่อน**
- `ExtractParameterHints` ถูกเรียกจากที่ไหน มีใครพึ่งค่าที่มันคืนบ้าง (`UnrealAssetAdapter` ด้วย)
- renderer แต่ละตัวผูกกับ emitter ไหน (`r.Outer`) ถูกจริงหรือไม่ ให้เช็คกับ NS ที่มีหลาย emitter

**ทำเป็นขั้นย่อย (commit แยกกัน)**
1. **5a**: ผูก renderer เข้ากับ emitter ที่ถูกต้อง แล้วอ่าน parameter ของ emitter นั้นเท่านั้น (ไม่ใช่ของทั้ง system)
2. **5b**: เพิ่มฟิลด์ `modules` (ชื่อ module, stage spawn/update, inputs) ส่งออกไปแบบดิบก่อน ยังไม่ต้องให้ renderer ใช้
3. **5c**: map ค่าที่รู้จักแน่นอนเข้าฟิลด์เดิม (`spawnRate`, `lifetimeMin/Max`, `initialSize`, `velocity`, `color`, `burstCount`, `isLooping`) ถ้าไม่รู้จักให้เป็น `null` แทน default
4. **5d**: แปลงหน่วยและแกน **ที่เดียว**: cm→m และ UE Z-up → Y-up ให้ตรวจก่อนว่าที่อื่นของโปรเจกต์ (เช่น mesh/world reader) แปลงแกนแบบไหน แล้วทำให้ตรงกัน
5. **5e**: ตั้ง `SimulationStatus` ตามจริง (`moduleResolved` / `partial` / `approximated`)

**Test ที่ต้องเพิ่ม** (ใน `tests/Deducer.App.Tests/` ดูไฟล์ `SilverPalaceShaderVfxTests.cs` เป็นแบบ)
- NS ที่มีหลาย emitter ต้องได้ค่า spawn/lifetime ที่ต่างกันตามจริง
- NS ที่เป็น one-shot ต้องได้ `isLooping = false`
- ค่าที่อ่านไม่ได้ต้องเป็น `null` ไม่ใช่ default

**เสร็จเมื่อ**: test ผ่าน และ `GET vfx` ของชุดอ้างอิงแสดงค่าที่ต่างกันต่อ emitter และตรงกับ inspect

---

## ขั้น 6 — Coverage report ใน VfxDebugPanel

**ไฟล์**: `web/src/ui/VfxDebugPanel.tsx` (+ endpoint ใหม่ใน `Backend.cs` ถ้าจำเป็น)

**สิ่งที่ต้องได้**
- ต่อ emitter: module ที่รู้จัก / ไม่รู้จัก, curve, SimTarget, loop, SimulationStatus
- (ถ้าทำไหว) สรุปทั้ง catalog ว่า module ไหนถูกใช้บ่อยที่สุด เพื่อใช้จัดลำดับขั้น 8

**เสร็จเมื่อ**: เปิด panel แล้วเห็นได้ทันทีว่า effect ไหนยังเป็นการเดา

---

## ขั้น 7 — Renderer ใช้ข้อมูลจริง (ทีละเรื่อง)

**ไฟล์**: `web/src/viewer/vfx.ts`, `material.ts`

ทำทีละข้อ แล้วดูภาพทุกข้อ:
1. **7a — Loop / one-shot + เวลาเริ่มของ section**: ใน Timeline ให้ดูว่า `sequence.ts` ส่งเวลาอะไรให้ `setTime` อยู่ ต้องเป็นเวลานับจากจุดเริ่ม section และหยุด spawn เมื่อ one-shot จบ
2. **7b — Alignment / Facing**: ใช้ `alignment` / `facingMode` ที่ reader ส่งมา (เช่น `VelocityAligned` ต้องยืดไปตามทิศ velocity)
3. **7c — SubUV ต่อ particle**: ย้ายการเลือก frame จาก `uTime` global ไปเป็นค่าต่อ instance ตามอายุของ particle (ดู mode/play rate จาก module ถ้าขั้น 5 อ่านได้)
4. **7d — Size/Color over life**: ใช้ curve จริงถ้ามี ถ้าไม่มีให้ใช้แบบคงที่ อย่าใช้ `sin(u·π)` และให้ลด **alpha** ไม่ใช่ทำให้สีมืดลง
5. **7e — Spawn/Burst/จำนวน**: ขนาด pool คำนวณจาก spawn × lifetime + burst เลิก clamp 48/36 แต่ตั้งเพดานกันเครื่องค้าง (เช่น 2,000) และขึ้นคำเตือนเมื่อชนเพดาน
6. **7f — Motion**: แทนสูตร wobble ด้วย velocity + gravity + drag ที่อ่านได้ **ต้อง scrub Timeline ไป-กลับได้** (ดูหัวข้อ 4 ใน FIDELITY.md) ถ้า module ไหนต้องใช้ simulation จริง ให้จดไว้ก่อน ยังไม่ต้องทำ

**เสร็จเมื่อ**: แต่ละข้อเทียบกับภาพในเกมแล้วใกล้ขึ้น และ scrub แล้ว particle กลับมาที่เดิม

---

## ขั้น 8 — Module library เพิ่มเติม (ทำตาม coverage)

เลือก module ที่ถูกใช้บ่อยที่สุดจากขั้น 6 มาทำทีละตัว แต่ละตัวต้องมี
- ฟังก์ชัน spawn/update ที่แยกชัดเจน
- test หรือ fixture เล็กๆ
- ภาพเทียบกับเกม 1 ตัวอย่าง

**ห้าม** ทำ module ที่ไม่พบใน coverage report และ **ห้าม** เริ่ม VectorVM interpreter (P3) โดยไม่ถามผู้ใช้ก่อน

---

## Checklist ก่อนส่งงานแต่ละขั้น

- [ ] อ่านไฟล์จริงแล้ว และจดความต่างจากเอกสารลงในบันทึกหน้างานแล้ว
- [ ] backend build + test ผ่าน
- [ ] frontend typecheck/build ผ่าน
- [ ] เปิดหน้า VFX และ Timeline ดูภาพจริงแล้ว (แนบภาพก่อน/หลัง)
- [ ] หน้า Models / Character / World ไม่เปลี่ยนจากเดิม
- [ ] ไม่มีค่า hard-code ใหม่ที่แต่งขึ้นเอง
- [ ] commit แยกตามขั้น และข้อความ commit บอกว่าเป็นขั้นไหน

---

## บันทึกหน้างาน (ให้ผู้ลงมือเขียนต่อ)

| วันที่ | ขั้น | สิ่งที่พบ / ต่างจากเอกสาร | ตัดสินใจอย่างไร |
|---|---|---|---|
| 2026-12-06 | ขั้น 0-1 | Survey 199 `NS_*` (`11,936` ทั้งหมด): `RapidIterationParameters` ว่าง 100% (`bBakeOutRapidIteration=true`), แต่พบ `NiagaraStatelessEmitter` (23.2%) ที่มี property/module ครบถ้วน, `StatScopes` + `ShaderLUT` curves ใน classic CPU/GPU emitters, `SubImageSize` ถูกห่อใน `FScriptStruct`, และ `NiagaraMeshRendererProperties` ใช้ `OverrideMaterials` 323/326 ตัว | ใช้โครงสร้างจริง: อ่าน `NiagaraStatelessEmitter` + `StatelessModule_*` เต็มรูปแบบ, อ่าน `StatScopes` + `ShaderLUT` + `SystemCompiledData` + `OverrideMaterials` + `SubImageSize` ใน classic emitters และคืน `null` เมื่อค่า numeric ถูก bake ใน VM/GPU |
| 2026-12-06 | ขั้น 2-4 | แยก `buildParticleMaterial` (unlit HDR + per-instance `aParticleColor`/`aSubImage`), เพิ่ม `basecolortexturesubuv`/`masktexture`/`T_BaseMap_White_Linear`, เอา radial hack ออกเมื่อมี texture จริง, และเพิ่ม `EffectComposer` + `UnrealBloomPass` (`HalfFloatType`, threshold `1.05`) | คง `buildMaterial` เดิมสำหรับ mesh/character/world และให้ `Viewport` ปิด bloom เป็นค่าเริ่มต้น เปิดเฉพาะเมื่อมี VFX หรือกดปุ่ม Bloom |
| 2026-12-06 | ขั้น 5-6 | แก้ `NiagaraSystem` priority ใน `GetExports()`, รองรับ `TIntVector3<float>`/`TIntVector2<float>` และ `Values[]` ใน `FNiagaraDistribution`, อ่าน `OverrideMaterials` (98.8% mesh), เพิ่ม `GET vfx/coverage` และขยาย `VfxDebugPanel` | ใช้ค่าจริงจาก `StatelessEmitter` + `ShaderLUT` + `StatScopes` และคืน `null (baked)` เมื่อค่าถูก bake ใน CPU VM / GPU HLSL |
| 2026-12-06 | ขั้น 7-9 | สร้าง `vfxSim.ts` (closed-form + hybrid 0.5s checkpoint สำหรับ `CurlNoiseForce`), รองรับ `Once`/loop/burst/rate, `ShapeLocation`, `AddVelocity`, `VelocityAligned`, per-particle SubUV, ribbon & light จริง, และเพิ่ม unit tests (`check-vfx.ts` + `SilverPalaceShaderVfxTests`) | ทดสอบ determinism การ scrub ไป-กลับ, build + tests ผ่าน, และเก็บภาพเปรียบเทียบก่อน/หลังด้วย `Deducer.exe --selftest` |
| 2026-12-06 | รีวิวขั้น 7 (Claude) | `vfxSim.ts` มีบั๊ก 2 จุดที่ test เดิมไม่จับ: (1) hybrid checkpoint ที่ถูกเขียนระหว่างกระโดดไกล (เช่น 4s) เก็บเฉพาะ particle ที่ยังมีชีวิต ณ เวลาปลายทาง พอ scrub ถอยกลับ (2.6s) particle หาย (2) `spawnIndex` ของ source ที่ตามหลัง rate source ขึ้นกับเวลาที่ query ทำให้ seed เปลี่ยนแล้ว particle กระโดดระหว่างเล่น | แยก `collectSpawnEvents(plan, windowMin, t)` ให้ index = loop×perLoop + base ของ source + k (ไม่ขึ้นกับเวลา), ให้ hybrid เก็บ event ตั้งแต่ `cp.time` แล้ว sort และเดิน pointer (กระโดด 120s ใช้ ~21ms), เพิ่ม test 2b/2c ใน `web/mock/check-vfx.ts` |
| 2026-12-06 | รีวิว Reader (Claude) | หน่วย/แกน `(X,Z,Y)/100` ตรงกับ `SequenceJson` ✓, โครง per-emitter ผ่าน `EmitterHandles` ✓, ไม่มี global scan แบบเดิม ✓ **บั๊ก**: classic emitter เอา sample แรกของ color curve ที่ hint = `ScaleColor` มาเป็น `Color` แล้ว client คูณ curve ซ้ำ ทำให้สีเริ่มต้นกลายเป็น `curve[0]²` (เจอจริงใน `NS_BossAshley_ATK01_Dash`) | seed `Color` เฉพาะจาก curve ที่ไม่มี binding hint, เพิ่ม test `NiagaraVfxReader_does_not_double_apply_scale_color_curve` (สแกน 150 NS จริง) |
| 2026-12-06 | Probe แบบ 2 กับ NS Dash (Claude) | (1) Dash มี emitter แบบ **Stateless 6 ตัว** + classic 1 ตัว (Empty001, **GPU**) particle script ของ GPU emitter **ไม่มี ByteCode/ScriptLiterals เลย** มีแค่ system script ที่มี (เช่น `0,0,160,64` = 5.0f) ดังนั้นการถอด bytecode ช่วย Dash ไม่ได้ (2) `count: 1` ต่อ renderer เป็น **ข้อมูลจริง** (`Burst Amount 1..1`, `Once`) effect ของบอสคือ mesh ใหญ่ไม่กี่ชิ้นที่ material ขยับเอง (3) **ช่องว่างจริง**: `DynamicMaterialParameters` (×5 ใน Dash) อ่านได้ครบ เช่น `Parameter0.X` = curve 0→0.35→0.7→0.3 ตามอายุ แต่ Reader แค่ใส่ชื่อในรายการ supported ไม่ได้ดึงค่า และ frontend/material ไม่ใช้เลย | งานถัดไปของ Fast preview: ดึงค่า `DynamicMaterialParameters` ส่งเป็น curve → ส่ง per-instance `aDynamicParam` (vec4) เข้า particle material → ผูกกับ dissolve/erode/intensity ของ master material **ต้อง verify ก่อน** ว่าช่อง X/Y/Z/W ของ DynamicParameter ไปขับ parameter ไหนใน material (graph ถูก strip ตอน cook ต้องดูชื่อ param จาก material หรือเทียบกับคลิป CBT2) |
| 2026-12-06 | DynamicMaterialParameters (Claude) | `M_FX_BaseNew` เก็บ `CachedExpressionData.DynamicParameterNames` = `AddColorOffsetU, AddColorOffsetV, PositionUMove, PositionVMove` (Parameter0 X/Y/Z/W) ไว้หลัง cook เพิ่ม: Reader ดึง curve/constant ต่อช่องเป็น `DynamicParam{i}.{X..W}`, `FxBaseNewParams.DynamicParameterNames`, `vfxSim` ส่ง d0..d3 ต่อ particle, `aDynamicParam` → shader บวกเข้า AddColor UV offset ตามชื่อช่อง (ไม่ hard-code index) test `NiagaraVfxReader_extracts_dynamic_material_parameters_and_channel_names` ผ่าน | ภาพ A/B ใน `docs/vfx-proof-dynamic-param-before-after.png`: Dash ต่างกันจริงแต่น้อย (t=0.15s เปลี่ยน 3% ของพิกเซล, หลัง 0.35s effect จางหมดแล้ว) **ยังไม่ทำ**: Z/W `PositionUMove/VMove` ส่งค่าไปแล้วแต่ยังไม่ใช้ เพราะไม่รู้ว่าขยับ texture หรือ vertex ต้องเทียบกับคลิปก่อน, Parameter1..3 ยังไม่ส่งเข้า shader |
| 2026-12-06 | เป้าหมายผู้ใช้ | ต้องการ 2 โหมด: **Fast preview** ใน DEDUCER (เร็ว แต่ภาพใกล้เกม) และ **UE mode** (render ใน UE จริง) การ import เข้า UE Editor ไม่ได้ Niagara จริง (graph ถูก strip) UE mode ที่ถูกต้องคือ cooked runtime UE 5.4 ที่ mount pak ของเกม | Fast preview ทำต่อใน doc นี้ ส่วน UE mode ควรแยกเป็นงานต่างหาก |
| 2026-12-08 | GPU emitter แรก (Claude) | ถอดได้จริง: (1) CUE4Parse ไม่อ่าน Niagara shader map จึงสแกน byte ของ package เทียบกับ `ShaderMapHashes` ของทุก `.ushaderbytecode` (probe `shaderhash:<package>`) ได้ SM6 และ SM5 อย่างละ 1 compute shader ต่อ emitter; (2) แตก group ด้วย Oodle แล้ว `dxc -dumpbin`; ค่า rapid-iteration ฝังเป็น literal (`rand×k+a`, ช่วง = k·2²⁴); (3) ช่อง float ใน output เรียงตาม `Attributes` ของ GPU script (Empty003 = 31 float + UniqueID, ช่อง `Previous.*` ถูกข้ามตอนอ่าน); (4) cbuffer ใหญ่ตาม `NiagaraShader.h` (reg 17 LocalToWorld, 29-31 WorldToLocal transposed, 39 Owner Scale, 40 LWCTile); cbuffer 20 byte = `ScriptExecutionParamStore` ปัจจุบัน/PREV; (5) vector field = voxel half RGBA 32³ ก่อน tag ท้าย package. ทำแล้วเฉพาะ `NS_OPW_AirborneDust_002/Empty003` (`niagaraGpu.ts`). ต่อไป: ถ้าจะทำครบ 317 emitter ควรเขียนตัวรัน DXIL แทนการถอดมือ |
| 2026-12-08 | อัตราการเกิดผิดทั้งระบบ (Claude) | `inputdata_*` มี index ชุดข้อมูล (arg แรก) ที่ VM ของเราไม่เคยดู: ชุด 1 คือ `Spawn/UpdateInstanceParamsDataSetCompiledData` ใน `SystemCompiledData` (SpawnCountScale, NumParticles, User.*) ต้องเติมทุก tick ตัวอย่าง: Empty003 = `300 × User.SpawnRat × SpawnCountScale`; Empty001/004 = `int(rand×16)` สุ่มใหม่ทุก loop ค่า kernel เถ้าที่ถอดไว้ (ยังไม่วาด): life 2–4, size 60–80 × curve × 0.1–0.7, pos (2000±750, ±800±250, -600+0..150), vel (3500–4900, ±140–420, 70–140), gravity (±0–100, 0, -100-0..700), field 10000–25000 @ 187.5–437.5, spin 300–600°/s, color (1, 0.743, 0) × 1–3, alpha × 0.5–1 |
| | อ้างอิงภาพ | คลิป CBT2 ที่ผู้ใช้อัดไว้: https://youtu.be/PaCddpc61io ใช้เทียบ render และการโหลดฉาก | ใช้เป็น ground truth สำหรับขั้น 0 |

---

## สถานะตามรายการของ GPT (วัดจากข้อมูลจริง 2026-12-06)

สุ่ม NS 917 ตัวจากทั้งหมด 12,827 ตัว (ได้ NiagaraSystem 912 ตัว) แล้วนับว่าแต่ละหัวข้อมีผลกับ effect กี่ %:

| หัวข้อ (GPT) | ระบบที่เกี่ยวข้อง | สถานะ | ข้อสรุป |
|---|---|---|---|
| CPUSim VectorVM | **84.1%** (classic CPU emitter 2,477 ตัว และ**ทุกตัวมี ByteCode**) | ยังไม่ execute | **ช่องว่างใหญ่ที่สุด** effect ส่วนใหญ่ของเกมยังเป็นการประมาณ ต้องทำ VectorVM interpreter |
| GPUComputeSim | 22.0% (317 emitter) | ประมาณค่า | ไม่มี bytecode (เป็น HLSL) ใช้ได้แค่ข้อมูลที่อ่านได้ (curve/material) หรือ UE mode |
| Stateless (ข้อมูลครบ) | 27.9% (757 emitter) | รองรับแล้ว | อ่านค่าได้ครบ |
| Niagara Fluids / Grid | **5 จาก 12,827 ระบบ (สแกนครบ ไม่ได้สุ่ม)** ตัวเกมติดตั้ง plugin NiagaraFluids ไว้ | ยังไม่รองรับ | ใช้จริง: `NS_InteractionFog_V002` (Grid3D×10, RasterizationGrid3D×6, simulation stage 15, Volume renderer), `NS_HVOL/FVOL_with_RVTsampler` (Grid2D), `NS_Painter_v2_Dot` → ต้องใช้ UE mode **หมายเหตุ:** `NS_..._C014_Shot019a_FluidDrop` (ของเหลวสีเงินบนหน้าใน Cut014) **ไม่ใช่** grid sim เป็น Stateless mesh 8 ตัว + SubUV + DynamicMaterialParameters → Fast preview ทำได้ (ฉบับก่อนหน้าเขียนว่า 0% เพราะสุ่มแค่ 917 ตัว ซึ่งผิด) |
| Event Receivers | **0.4%** (4 ระบบ / 8 emitter) | ยังไม่รองรับ | ผลกระทบต่ำมาก เลื่อนไปทีหลัง |
| Custom HLSL | วัดตรงไม่ได้ | — | ใน CPU emitter custom HLSL ถูก compile ลง bytecode อยู่แล้ว → แก้พร้อม VectorVM, ส่วน GPU อยู่ในหัวข้อ GPU |
| Collision / Mesh sampling | 2.3% / 3.2% | ยังไม่รองรับ | ผลกระทบต่ำ |
| UE 5.4 Live | — | BLOCKED | เป็นงานแยก (cooked runtime mount pak) |
| In-game Visual Comparison | — | ทำได้แล้ว | ใช้ `Deducer.exe --selftest` + คลิป CBT2 (เช่น Cut012 "Bow." ที่ 4:30–5:58) |

Data interface ที่ใช้มากที่สุด: Curve ×9,063, ColorCurve ×1,648, SpriteRendererInfo ×550, **VectorField ×468**, Vector2DCurve ×301, VectorCurve ×218, Camera ×129

### GPU emitter ใน Cut020_H: เหลืออะไร (2026-12-08)

shader 50 ตัวใน 22 ระบบ มีโครงสร้างต่างกัน 34 แบบ (จัดกลุ่มจากลำดับ opcode ใน DXIL คนละค่าคงที่นับเป็นแบบเดียวกัน)

| สถานะ | กลุ่ม (จำนวน emitter) |
|---|---|
| วาดแล้ว (5) | AirborneDust `Empty003` (1), `Empty005/006` (2), `Empty/Empty002` (2) |
| ติดที่ material (2) | AirborneDust `Empty001/004`: `M_FX_Ash` ใช้ช่องสีของ smoke sheet แบบยังไม่รู้ |
| ติดที่ข้อมูลตอนรัน: การชน/landscape (2) | CrowFeathers_002 `Flower001/002` |
| ติดที่ข้อมูลตอนรัน: ray trace + ลม (2) | FallingLeaves, BurstLeavesArray |
| ต้องสุ่มจากผิว skeletal mesh (3) | InfightArm_Hugin `SilverScale001`, SpawnOnGBuffer9 `UVParticles`, H_Shot034 `UVParticles` (สองตัวหลังใช้การชนด้วย) |
| ยังไม่ทำ: เศษกระจก | Shot024 `Fragment` (2), Shot028 `Fragment` (2), Shot028 `glass001` (2) |
| ยังไม่ทำ: ควัน | `NE_Smoke_Backup001` (3 + อีก 1 แบบใน Shot024_Glass_01) |
| ยังไม่ทำ: สะเก็ดไฟ/ประกาย | Shot028_smoke `Ember*` (3), Shot027 `NE_Sparks_Line001` (2), `Fountain` (2), Shot017 `Fountain*` (2), boss_Spark `NE_Sparks_Line*` (3) |
| ยังไม่ทำ: อื่น ๆ | Shot024_xuli `A_Muzzle*` (4, 3 แบบ), Shot017 `A_par*` (4), `lizi*` (2), `star` (1), MementomonDeath (3) |

ส่วน "ยังไม่ทำ" ถอดมือได้ทีละแบบ แต่มีราว 22 แบบเฉพาะ Cut020 (ทั้งเกมราว 317 emitter) ทางที่คุ้มคือตัวรัน DXIL
ดึง shader: probe `shaderhash:<package>` แล้ว `dxc -dumpbin`

## ตัวแปลง shader อัตโนมัติ (ต่อเข้าตัวเล่นแล้ว 2026-12-08)

`src/Deducer.Media/DxilToJs.cs` แปลง DXIL เป็น JavaScript (`NiagaraGpuShaderExtractor` + `GET vfx/gpu-shader`, cache ใน `DiskCache`) และ `web/src/viewer/gpuShader.ts` + `niagaraVmHost.ts` + `vfx.ts` เป็นตัวรัน
- แปลงผ่าน **50 จาก 50 shader** ของรายการ Cut020 (เพิ่ม `atomicBinOp` 1–8, `textureLoad`, `textureGather`, `rawBufferLoad`, `rawBufferStore`, `dot2`, `isSpecialFloat`)
- **แก้บั๊ก RNG แล้ว:** เติม `ci[3]` (`cb0[0].w`, `EmitterTickCounter`/seed) ต่ออนุภาคทั้งตอน spawn และ update (คง `%21 = 0`) ทดสอบ `NS_OPW_AirborneDust_002/Empty003` ใน node ได้อายุ 2–4 วินาที แรงลม 800–1200 และแรงโน้มถ่วง -50 ตรงตามจริง
- `NS_BurstLeavesArray`, `NS_FallingLeaves`, `NS_FX_CrowFeathers_002`, `NS_SpawnOnGBuffer9`, `NS_C000_A001_S001_C020_H_Shot034_001` และ `NS_InfightArm_Hugin` แปลงผ่านทั้งหมด แต่ข้อมูลตอนรัน (collision / ray trace / ผิวตัวละคร) คืนค่าศูนย์เมื่อไม่มีข้อมูลจริงใน preview
ไฟล์ shader ที่ถอดไว้สำเนาอยู่ที่ `E:\DeducerOutput\gpu-shader-work\`
