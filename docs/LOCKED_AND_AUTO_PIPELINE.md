# Auto Pipeline, Known Asset Index & Container Diagnostics

เอกสารนี้อธิบายการใช้งานระบบสแกน/ตรวจสอบอัตโนมัติ (Home), คลังไฟล์ที่แตกแล้ว (Library), ตัวค้นหาไฟล์ที่ล็อกและนำเข้า TSV (`locked_known_names.tsv`), การวิเคราะห์เชิงลึก (Diagnostics), และรายงานการตรวจสอบระบบ Key Discovery จากโค้ดจริงของ DEDUCER

---

## 1. วิธีใช้งานสำหรับผู้ใช้ทั่วไป

### หน้าหลัก / อัตโนมัติ (`#/home`)
1. เปิดแอป DEDUCER — ระบบจะเริ่มทำงานอัตโนมัติทันที (`AutoProcessOnLaunch = true`):
   - ตรวจหาโฟลเดอร์เกมจาก `config/settings.json`, Windows Uninstall Registry / config ของ Launcher, และตำแหน่งมาตรฐาน
   - หากยังไม่พบโฟลเดอร์เกม แอปจะหยุดที่สถานะรอรับข้อมูล (`WAITING_FOR_INPUT`) และแสดงปุ่ม **เลือกโฟลเดอร์เกม** (เลือกเพียงครั้งเดียว ระบบจะบันทึกไว้ใช้ครั้งถัดไป)
   - สแกนไฟล์แพ็กเกจ (`.pak` / `.utoc` / `.ucas`) ในเกม, อ่าน Key GUID และ metadata จริง
   - โหลด/นำเข้า `locked_known_names.tsv` อัตโนมัติ (ค้นจาก `output/reports/`, `Data/`, `Imports/`, `Resources/`)
   - ค้นหาและทดสอบคีย์จากแหล่งที่ได้รับอนุญาต
   - แตกไฟล์และตรวจสอบผลลัพธ์เบื้องต้น (ตาราง JSON และไฟล์โปรโตคอล) พร้อมบันทึก checkpoint แบบบีบอัด (`Cache/checkpoint.dat`, รองรับไฟล์ `checkpoint.json` เดิมด้วย)
2. หากต้องการแตกไฟล์ที่รองรับทั้งหมดลงดิสก์ (เช่น `.png`, `.glb`, `.webm`, `.wav`, `.json`, `.proto` และไฟล์ทั่วไป) ให้กดปุ่ม **แตกไฟล์ที่รองรับทั้งหมด** บนหน้า Home (หรือเปิด `Automatically extract all supported assets on launch` ในหน้าตั้งค่า)
3. ระหว่างทำงานสามารถกด **พักชั่วคราว**, **ทำต่อ** หรือ **ยกเลิก** ได้ และเปิดดูผลลัพธ์ได้จากปุ่ม **เปิดโฟลเดอร์ผลลัพธ์**

### คลังไฟล์ที่แตกแล้ว (`#/library`)
- แสดงเฉพาะไฟล์ที่แตกและบันทึกลง `<output_dir>/Library/SilverPalace/<Build>/Extracted/` จริงเท่านั้น (รองรับทั้งโหมด Core และ Full โดยไม่ dump ไฟล์ไบนารีที่ไม่รองรับลงดิสก์)
- แยกสถานะระหว่าง `EXTRACTED_VERIFIED` (ตรวจโครงสร้างไฟล์ผ่าน เช่น `.json`, `.seq.json`, `.png`, `.svg`, `.glb`, `.webm`, `.wav`, `.proto`, UTF-8 text) กับ `EXTRACTED_UNVERIFIED` และแยกแท็บ **Unsupported** (`GET /api/library/unsupported`) สำหรับไฟล์ที่ไม่รองรับหรือตั้งค่าเป็น on-demand (`AnimSequence` โหลดสดใน Models/Timeline, `.ubulk`, `.umap`, `.bnk`, `.luac`, Material/Curve/Physics assets)
- ไม่นำรายชื่อที่รู้จาก TSV (`KNOWN_PATH_ONLY`) มาปะปนกับไฟล์ที่แตกแล้ว

- **การค้นหาไฟล์, ตัวกรอง & On-Demand Asset Inspector:** ค้นหาตามชื่อไฟล์/พาธ/Container/UObject class, กรองตามระดับการรองรับ (`ON_DEMAND_VIEWABLE` vs `NO_PARSER`), คลาส, หมวด และรูปแบบ พร้อมตัวตรวจสอบ on-demand (`GET /api/asset/inspect`, `GET /api/font`, `GET /api/audio/bank-wem`) สำหรับดูกราฟ Curve (`CurveFloat`/`CurveVector`/`CurveLinearColor`), พารามิเตอร์และสีของ Material พร้อมภาพ Texture, แทร็กใน `AnimMontage`/`BlendSpace`, ข้อมูล `PhysicsAsset`/`Skeleton`, ลิงก์เสียงและ `.bnk` SoundBank ใน `AkAudioEvent`, ตัวอย่างฟอนต์จริง (`.ttf`/`.ufont`/`Font`/`FontFace`), `.ubulk` sidecar ที่เชื่อมกลับไฟล์แม่ `.uasset`, `.umap` World summary, และ raw hex สำหรับไบนารีที่ไม่มี parser (`.luac`) อย่างซื่อตรง
- **การกระทบยอดจำนวนไฟล์ (`FileAccountingSummary`, ผลรัน Round 3 บน Silver Palace `1.0.63.6` หลังปลดล็อก `414/415` containers):**
  - Mounted unique virtual paths (`GameLibrary.Open`): `679,953` (จาก `692,855` raw VFS entries หลังหัก `12,902` patch overrides)
  - Mutually Exclusive Partition (`Mounted = MountedExtracted + Unsupported + Failed + Pending`): `272,117 + 407,819 + 17 + 0 = 679,953`
  - Secondary Extracted Totals (`ExtractScope.Full`): `272,117` mounted extracted + `1` derived artifact (`Protocol/cmd_id.json`) = **`272,118` Extracted & Verified** (`124,805,450,022` bytes บน `E:\DeducerOutput`: `Tables=127,883`, `Audio=67,355`, `Textures=48,228`, `Models=17,948`, `Cutscenes=10,042`, `Text=285`, `Video=270`, `Protocol=98`, `Localization=9`)
  - Unsupported / On-demand (`407,819` รายการ): แยกเป็น **เปิดดูได้ On-Demand (`ON_DEMAND_VIEWABLE`): `399,624`** และ **ไบนารีที่ไม่มี Parser (`NO_PARSER`): `8,195`** (เช่น `.luac` `7,247`, `.res` `648`, `.bin` `259` ฯลฯ)
  - Failed (`17` รายการ): กู้คืนได้ครบทั้ง `4` รายการจากข้อจำกัด parser/converter เดิม (`110102_Ani.uasset`, `Alley01.uasset`, `Alley02.uasset`, `AlleyNew.uasset`) คงเหลือเฉพาะ `17` ไฟล์ `ScenarioEditMode/100001001003/*_Partition.json` ที่ JSON ต้นฉบับจากเกมเสียรูปจริง (`CORRUPTED`/syntax error)
  - Known Asset Index (`locked_known_names.tsv`): `57,568` แถว แยกเป็น `57,564` ใน readable containers (`43,107 PAYLOAD_READABLE` + `14,457 EXTRACTED_VERIFIED`) และ `4` ใน locked container (`KNOWN_PATH_ONLY`, `0` fake preview)

### ติดปัญหาและคีย์ / ดัชนีชื่อที่รู้ (`#/locked`) & ไฟล์ทั้งหมด (`#/files`)
- **หน้า Files (`#/files`):** แสดง Key Provenance & Extraction Status ต่อไฟล์ผ่าน `GET /api/asset/provenance` และเปิดไปยังตัวดูเฉพาะทาง (`tables`, `protocol`, `audio`, `videos`, `models`, `timeline`) เฉพาะชนิดที่รองรับ
- **แท็บ Known assets:** ค้นหาและกรองรายชื่อจาก `locked_known_names.tsv` (57,568 แถว) ตามคำค้น, Container, หมวด (อนุมานจาก prefix), และสถานะความพร้อม พร้อมปุ่ม **Copy Package Path** และ **Copy Container Name**
  - รายการที่เปิดเนื้อหาไม่ได้จะแสดงสถานะตามหลักฐานจริง (`KNOWN_PATH_ONLY`, `KEY_MISSING`, `INDEX_LOCKED`, `FILE_MISSING`) และ **ไม่แสดงภาพตัวอย่างปลอม**
- **แท็บ Needs attention:** ดูชุดไฟล์ที่ติดคีย์/สารบัญล็อก/ไฟล์หาย และนำเข้าคีย์ที่ได้รับอนุญาต (กรอก Key, วาง Key list/CSV/JSON หรือเลือกไฟล์คีย์) โดยสามารถกด **Preview Key Bundle** (`POST /api/pipeline/keys/preview`) เพื่อตรวจจำนวน GUID ที่ตรงกับชุดไฟล์ที่ขาดก่อนบันทึกจริง ระบบจะเข้ารหัสคีย์ด้วย Windows DPAPI (`%LOCALAPPDATA%\Deducer\keystore.dpapi`) และไม่เขียนลง log หรือ settings
- **แท็บ Import TSV:** เลือกไฟล์ `.tsv` ผ่าน File Picker -> กด **Analyze TSV** เพื่อตรวจจำนวนแถว, duplicate, malformed rows และคำเตือน Version Mismatch ก่อนยืนยันแทนที่ดัชนีแบบ atomic

### วิเคราะห์เชิงลึก (`#/diagnostics`)
- **Summary & Key Coverage:** แสดงตัวเลขแบบแยกชั้นที่ไม่นับซ้ำ (**Physical files vs VFS readers vs Logical containers**, duplicate archive detection), แถบ **Key Coverage Gate** (`NOT_COMPLETE` / `COMPLETE`) และสถานะของ **Authorized Key Providers** แต่ละตัว
- **Containers:** ตรวจดูชนิดไฟล์ (`.pak` / `.utoc/.ucas`), companion files, ขนาดจริง, Key GUID, แหล่งที่มาของคีย์ (ไม่แสดงค่าคีย์), `KeyStatus`, `IndexStatus`, `PayloadStatus`, `PackageCount` (เฉพาะที่อ่านได้จริง เช่น header ของ `.utoc` หรือไฟล์ที่ mount แล้ว) และหลักฐานการตรวจ
- **Key GUID Mapping:** ดู mapping ระหว่าง GUID กับแหล่งคีย์และสถานะการทดสอบ (ไม่แสดงค่าคีย์) และลบคีย์ที่ผู้ใช้เพิ่มไว้ใน Keystore ได้
- **History & Logs / Export Report:** ดูประวัติการทำงาน, log ที่ซ่อนความลับแล้ว (`[REDACTED_KEY]`) และส่งออก Diagnostic Report (`.md` และ `.json`)

---

## 2. Key Discovery Investigation Report (จากโค้ดจริง)

รายงานจากการตรวจโค้ดจริงของโปรเจกต์ `DEDUCER` และ `CUE4Parse 1.2.2.202612`:

1. **Key GUID ถูกอ่านจากโครงสร้างใด:**
   - สำหรับ `.pak`: อ่านจาก `FPakInfo.EncryptionKeyGuid` ใน `CUE4Parse.UE4.Pak.PakFileReader` (ผ่าน `IAesVfsReader.EncryptionKeyGuid` และ `IAesVfsReader.IsEncrypted`)
   - สำหรับ `.utoc/.ucas`: อ่านจาก `FIoStoreTocResource.Header.EncryptionKeyGuid` ใน `CUE4Parse.UE4.IO.IoStoreReader` (ผ่าน `IAesVfsReader.EncryptionKeyGuid`)
   - ใน DEDUCER: ตรวจผ่าน `Deducer.Core.Diagnostics.ContainerScanner.Scan` และ `Deducer.Core.Archives.GameLibrary`
2. **Parser คาดหวัง Key แบบใด:**
   - `FAesKey` ขนาด 32 bytes (รองรับทั้ง 64 hex digits ที่มีหรือไม่มี `0x` และ Base64 ขนาด 32-byte ยาว 44 ตัวอักษร เช่น key bundle จาก FModel/UE key list) ตรวจสอบและ redact ทั้งรูป Hex และ Base64 ผ่าน `KeyDiscoveryService.TryParseKeyMaterial` และ `SecretRedactor`
   - `FGuid` ใน CUE4Parse คาดหวัง hex string 32 หลักต่อเนื่อง (`KeyGuidHelper.Normalize` รองรับขีดกลางและ prefix `0x`) ก่อนสร้าง `new FGuid(hex)` และส่งเข้า `AbstractVfsFileProvider.SubmitKey(FGuid, FAesKey)`
   - **Silver Palace IoStore Compatibility (`IoStoreCompatibility`):** แพ็กเกจ IoStore `Version == 4` ของ Silver Palace (`375` containers) มี `int32` ต่อท้ายใน `ContainerHeader` ซึ่งทำให้ `FIoContainerHeaderSoftPackageReferences` อ่านเป็น bool เกิน 1 และ throw จึงแก้ in-memory ระหว่าง `GameLibrary.Open` (ไม่แตะต้องไฟล์เกมต้นฉบับ)
3. **มี Key Store / Key Provider ใดบ้าง:**
   - เดิม: `DeducerSettings.Load` (`src/Deducer.Core/Config/DeducerSettings.cs`) รองรับเฉพาะคีย์หลัก GUID ศูนย์จาก env `DEDUCER_AES_KEY`, `config/settings.json` (`aes_key`), และ `key_from` JSON (`aes_keys.SilverPalace`)
   - เพิ่มเติม: `Deducer.Core.Security.KeyDiscoveryService` + `KeyProviderRegistry` (`IKeyProvider`) + `SecureKeyStore` (รองรับ batch write `AddOrUpdateRange`) รองรับทั้ง 3 แหล่งเดิม, `DEDUCER_KEYS_FILE`, `aes_keys_by_guid` ใน `key_from`, ไฟล์ `config/keys.json` และ `config/keys/` (optional) รวมถึงการนำเข้าไฟล์คีย์ JSON/CSV รูปแบบ FModel/Tethys (`{ mainKey, dynamicKeys: [{ guid, key }] }`, `keys: [{ guid, key }]`, JSON array หรือ map `<GUID>: <hex|base64>`), ตัวเลือก `config/providers.json` สำหรับ API/OAuth2 ที่ผู้ใช้ตั้งค่าเอง และ Local Encrypted Keystore (`DpapiKeyProtector` ผ่าน `crypt32.dll` `CryptProtectData`)
4. **การตรวจสอบความถูกต้องของคีย์:**
   - ทดสอบผ่าน `IAesVfsReader.TestAesKey(FAesKey)` ใน `ContainerScanner.ValidateReadersForKey` เฉพาะบน `encryptedReaders` ของแต่ละ GUID ก่อนนำไป mount จริง (ป้องกันผลบวกเท็จจาก `.utoc` ที่ไม่ได้เข้ารหัสบน stem แบบผสม); `GameLibrary.Open` ส่งคีย์ก่อนเรียก `Mount()` เพื่อให้ `.pak` ที่มี encrypted entry (`Base-Ini`) ใช้งานได้ และแยกผลชัดเจนเป็น `KEY_VALIDATED`, `KEY_INVALID`, `KEY_MISSING`, `KEY_FOUND_UNVALIDATED`, `KEY_SOURCE_UNAVAILABLE`, `KEY_VALIDATION_UNKNOWN`
- **แยก Key Origin & Validation State ชัดเจน:**
  - `KeyOriginKind`: แยกระหว่างคีย์ที่นำเข้า/ตั้งค่าเอง (`MANUALLY_PROVIDED`, `CONFIG_IMPORTED`) กับคีย์ที่ค้นพบอัตโนมัติ (`EXECUTABLE_STATIC_ANALYSIS`, `AUTHORIZED_PROVIDER`) เพื่อไม่ให้คีย์จากผู้ใช้ถูกนับเป็น "ค้นพบอัตโนมัติ"
  - `ValidationState`: แยก `UNVALIDATED_CANDIDATE`, `VALIDATION_FAILED`, `VALIDATED_KEY`, `MANUALLY_PROVIDED`, `CONFIG_IMPORTED`, `KEY_MISSING`, `SOURCE_UNAVAILABLE`
- **Executable Static PE Analysis (`ExecutableStaticKeyProvider`) & การประเมิน `yuhkix/aesdumpster-rs`:**
  - ไม่ได้คัดลอกโค้ดจาก `yuhkix/aesdumpster-rs` (พบป้าย MIT badge ใน `README.md` แต่ไม่มีไฟล์ `LICENSE` และไม่มี `license` field ใน `Cargo.toml`) แต่สร้าง `ExecutableStaticKeyProvider` แบบ clean-room ด้วย `System.Reflection.PortableExecutable.PEReader` เพื่อตรวจ entropy และ x86-64 `MOV C7` imm32 patterns แบบ read-only โดยเก็บ candidate ทั้งหมดพร้อม provenance และไม่ใช้ค่า Shannon entropy เป็นเครื่องยืนยันความถูกต้อง (ต้องผ่าน `TestAesKey` เท่านั้น)
- **รายงาน Missing GUID Traceability:** `DiagnosticReportWriter.WriteRedacted` ส่งออก `Reports/missing_guids.json` เชื่อมโยงทุก GUID ที่ยังขาดคีย์ไปยังชื่อ `.pak`/`.utoc/.ucas`, ขนาด, และจำนวน path ที่รู้
5. **ข้อจำกัดและผลสำรวจจริง (Silver Palace 1.0.63.6):**
   - จากการสแกนไฟล์จริงพบ Physical archives `1,222` ไฟล์ (`39,434,745,459` bytes), `818` VFS readers (`414 .pak`, `404 .utoc`), และ `415` logical container stems (`411` ชื่อไม่ซ้ำ + `4` duplicate copies):
     - **Round 1 (1/377 GUIDs จาก config):** อ่านได้ `39` ชุด, ขาดคีย์ `376` GUIDs (`32,316,852,904` bytes locked)
     - **Round 2 (หลัง batch-import key bundle `pakkeys_received.json` ลง `%LOCALAPPDATA%\Deducer\keystore.dpapi`):** ตรวจผ่านด้วย `TestAesKey` **376 / 377 GUIDs (`99.73%`)** (แยกเป็น `Auto = 0`, `Manual = 376`, `Config = 0`) → ปลดล็อกได้ **`414 / 415` containers** (`39,434,346,856` bytes readable)
     - **Blocker ที่เหลือ (1 GUID):** เหลือเพียง **`1` container** ที่ยังขาดคีย์คือ `pakchunk51-Extra-WindowsClient_4_P` (`Normal-1.0.63.5-001`, `.utoc/.ucas` ขนาด `398,603` bytes, GUID `28907E43-4A58B6EC-9317099A-62B673EB`, Gate = `NOT_COMPLETE`) เนื่องจากไม่พบในแหล่งคีย์ที่ได้รับอนุญาต
       - **หมายเหตุ (สาเหตุที่ไม่พบคีย์):** คีย์ของเกมนี้ถูกส่งมาจากเซิร์ฟเวอร์ตอนเข้าเกมผ่าน `SC_PAK_KEY_NTF` (`cmd 10032`, `EnterGameStep_PakKey:OnNtf`) ไม่ได้ฝังไว้ในไฟล์เกม โดยชุด key bundle ที่ได้มา (`393` รายการ / `376` GUIDs ไม่ซ้ำ) ครอบคลุม `376 / 377` GUIDs ในไคลเอนต์ทั้งหมดแล้ว แต่ไม่ได้รับคีย์ของ `pakchunk51-Extra-WindowsClient_4_P` (แพตช์เสริม `1.0.63.5` ที่เป็น `.utoc/.ucas` เดี่ยว ไม่มี `.pak` คู่กัน) มาด้วย จึงยังไม่สามารถเปิดอ่านชุดนี้ได้
   - ผลการสแกนไบนารีแบบ read-only (`pe-static-eval`): `SilverPalaceClient-Win64-Shipping.exe` (`.std`, code entropy `8.000`, `0` pattern hits) และ `SilverPalaceClient-Win64-ShippingBase.dll` (`.tvm0` 28 MB VM-protected, max entropy `7.598`, `4` raw pattern hits → `3` unique candidates → `TestAesKey` ไม่ผ่านทั้ง `3/3` บนทุก 377 GUIDs, `StaticRejected = 3`) จึงยืนยันว่าการกู้คีย์อัตโนมัติแบบ static สำหรับ GUID ที่เหลือไม่สามารถทำได้จากไฟล์ติดตั้งโดยไม่ใช้เทคนิคต้องห้าม และคงสถานะ `KEY_MISSING` อย่างซื่อตรงโดยไม่เดาคีย์ ไม่ brute-force และไม่ยุ่งกับ runtime/memory ของเกม

---

## 3. Round 4 Interactive Asset Viewers & Format Support (`Silver Palace 1.0.63.6`)

- **การจำแนก `PreviewCapability` บน `407,819` รายการ Unsupported / On-Demand (`library/unsupported`):**
  - `ON_DEMAND_VIEWABLE`: **`407,546`** (แยกตามความสามารถพรีวิว: `Visual3D = 198,110`, `CurvePlot = 112,281`, `StructuredMetadata = 53,991`, `InteractiveAudio = 35,021`, `Disassembly = 7,247`, `VisualImage = 896`)
  - `NO_PARSER` / `RawHex`: **`273`** (`.bin` `259`, `.ushaderbytecode` `6`, `.upipelinecache` `2`, ไฟล์ 0-byte และไฟล์ config/misc `6`)
- **ตัวอ่านและตัวแสดงผลที่เพิ่มใน Round 4:**
  1. **Lua 5.4 Bytecode Disassembler (`LuaBytecodeReader` & `LuaDisassemblyViewer`):** อ่าน `.luac` แบบ read-only โดยไม่ execute และไม่อ้างการ decompile ซอร์สโค้ด ตรวจ header (`0x1B 'Lua' 0x54` format `0`), Prototype Tree, Instructions 32-bit + resolved constants/upvalues, Constants, Upvalues, Locals, LineInfo — ทดสอบกับ `.luac` ทั้งหมด **`7,247 / 7,247`** ไฟล์ (`99,881` prototypes, `3,548,453` VM instructions, `0` parse errors)
  2. **3D Material Preview (`MaterialPreviewReader` & `MaterialPreview3D`):** รองรับสืบทอด `Parent`, parameters/textures, รูปทรงพื้นฐาน (`Sphere` / `Cube` / `Plane` / `Torus`) และเลือกโมเดลจริงจากเกม (`Game Model`) เป็นเป้าหมาย พร้อมแสดง **Unsupported shader properties** (เช่น `ShadingModel` เฉพาะทาง, custom HLSL / WPO, static switches, parameters ที่ไม่ตรงกับ Three.js `MeshStandardMaterial`) อย่างซื่อตรง
  3. **Interactive Animation Player (`#/models` + `AnimSceneReader` + `ResolvedAnimPanel`):** เปิดตรงจาก Library/Files ด้วย `?anim=`, `?montage=`, `?blendspace=`, `?skeleton=` รองรับ `AnimSequence`, `AnimMontage` (`CompositeSections` + `SlotAnimTracks`), `BlendSpace` / `BlendSpace1D` / `AimOffsetBlendSpace` (XY Pad / Slider เลือก sample สด) และ `Skeleton` พร้อมจับคู่ `SkeletalMesh` หรือสร้าง **Skeleton-only Rig** (`skelrig:`) จาก `USkeleton.ReferenceSkeleton` จริง
  4. **World Scene Viewer (`#/world` & `WorldSceneReader`):** แสดงฉาก `.umap` เต็มจอด้วย `OrbitControls` + `Navigator` (WASD Fly), Scene Hierarchy, Actor Inspector, Paged/Lazy Loading 250 nodes/หน้า, `StaticMeshComponent` + `InstancedStaticMeshComponent` + Template resolution โดยแสดงกรอบอ้างอิงเฉพาะกรณีที่ Mesh ต้นทางหายหรือถูกล็อก และไม่สร้างเรขาคณิตปลอม
  5. **Format อื่น ๆ:** `PhysicsPreview3D` (`PhysicsSceneReader` อ่าน `AggGeom` เป็น Sphere/Box/Capsule/Convex 3D พร้อมสลับ `Mesh Overlay`), `Texture2DArray` (`TextureArrayConverter` ถอดภาพราย slice ผ่าน `?slice=`), `NiagaraSystem`/`NiagaraEmitter` (`NiagaraInspector`), Wwise `.bnk` `HIRC` hierarchy breakdown, ICU (`.res`/`.brk`/`.icu`/`.nrm`/`.cfu` 665 ไฟล์), `.locmeta` (9 ไฟล์) และ `.bgiddata` (1 ไฟล์)
  6. **Missing Key GUID Status (`2026-12-05` Unified Audit):**
     - **Missing GUID:** `28907E43-4A58B6EC-9317099A-62B673EB` (`pakchunk51-Extra-WindowsClient_4_P`, `Normal-1.0.63.5-001`, 398,603 bytes).
     - **Authorized Source Check:** Audited all local keystores (`keystore.dpapi`), `config/settings.json`, `pakkeys_received.json` (393 entries / 376 distinct GUIDs from builds `1.0.63.1` and `1.0.63.2`), and unencrypted `.utoc` `ExportBundleData` (contains 1 package ID `0x5B7331DD4A4EF4DF`).
     - **Outcome:** No authorized key exists for this `1.0.63.5-001` extra patch container; status remains honestly `KEY_MISSING` (`376/377` validated GUIDs, `414/415` unlocked containers, `679,953` mounted unique virtual paths, `272,118` verified extracted files). Zero raw key material is written to logs, docs, or diagnostic reports.
