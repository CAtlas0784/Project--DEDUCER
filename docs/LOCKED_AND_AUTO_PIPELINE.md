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

- **การค้นหาไฟล์, ตัวกรอง & Preview:** ค้นหาตามชื่อไฟล์/พาธ/Container, กรองตามหมวด, รูปแบบ และสถานะการตรวจสอบ พร้อมแผงรายละเอียดที่เชื่อม `Asset → Container → GUID → KeyOriginKind → ExtractionStatus` (ผ่าน `GET /api/asset/provenance`) และแสดง preview จริง (รูปภาพ `.png`/`.svg`, เสียง `.wav`, วิดีโอ `.webm`, ข้อความ/JSON/Protocol รวมถึงปุ่มเปิด Cutscene Timeline สำหรับ `.seq.json`) ผ่าน `GET /api/library/file` ที่มี `PathGuard` ป้องกัน path traversal
- **การกระทบยอดจำนวนไฟล์ (`FileAccountingSummary`, ผลรัน Round 2 บน Silver Palace `1.0.63.6` หลังปลดล็อก `414/415` containers):**
  - Mounted unique virtual paths (`GameLibrary.Open`): `679,953` (จาก `692,855` raw VFS entries หลังหัก `12,902` patch overrides)
  - Extracted & Verified (`ExtractScope.Full`): `272,114` ไฟล์ (`124,604,203,093 bytes` ≈ `116.05 GiB` บน `E:\DeducerOutput`: `Tables=127,883`, `Audio=67,355`, `Textures=48,228`, `Models=17,945`, `Cutscenes=10,041`, `Text=285`, `Video=270`, `Protocol=98`, `Localization=9`)
  - Unsupported / On-demand (tracked without raw dump): `407,819` ไฟล์ (รวม `AnimSequence` `75,297`, `EngineAsset .uasset` `229,907`, `.ubulk` `48,518`, `.umap` `23,657`, `.bnk` `22,194`, `.luac` `7,247` ฯลฯ)
  - Failed: `21` ไฟล์ (`17` malformed game JSON ใน `ScenarioEditMode/..._Partition.json`, `3` `StaticMeshFormatException` และ `1` `LevelSequence` ที่ไม่มีข้อมูล sequence)
  - Known Asset Index (`locked_known_names.tsv`): `57,568` แถว แยกเป็น `57,564` ใน readable containers และ `4` ใน locked containers (`0` fake preview)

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
   - ผลการสแกนไบนารีแบบ read-only (`pe-static-eval`): `SilverPalaceClient-Win64-Shipping.exe` (`.std`, code entropy `8.000`, `0` pattern hits) และ `SilverPalaceClient-Win64-ShippingBase.dll` (`.tvm0` 28 MB VM-protected, max entropy `7.598`, `4` raw pattern hits → `3` unique candidates → `TestAesKey` ไม่ผ่านทั้ง `3/3` บนทุก 377 GUIDs, `StaticRejected = 3`) จึงยืนยันว่าการกู้คีย์อัตโนมัติแบบ static สำหรับ GUID ที่เหลือไม่สามารถทำได้จากไฟล์ติดตั้งโดยไม่ใช้เทคนิคต้องห้าม และคงสถานะ `KEY_MISSING` อย่างซื่อตรงโดยไม่เดาคีย์ ไม่ brute-force และไม่ยุ่งกับ runtime/memory ของเกม
