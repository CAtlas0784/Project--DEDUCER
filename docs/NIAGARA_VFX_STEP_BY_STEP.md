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
| | | | |
