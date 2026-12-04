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
   - แตกไฟล์และตรวจสอบผลลัพธ์เบื้องต้น (ตาราง JSON และไฟล์โปรโตคอล) พร้อมบันทึก checkpoint
2. หากต้องการแตกไฟล์ที่รองรับทั้งหมดลงดิสก์ (เช่น `.png`, `.glb`, `.webm`, `.wav`, `.json`, `.proto` และไฟล์ทั่วไป) ให้กดปุ่ม **แตกไฟล์ที่รองรับทั้งหมด** บนหน้า Home (หรือเปิด `Automatically extract all supported assets on launch` ในหน้าตั้งค่า)
3. ระหว่างทำงานสามารถกด **พักชั่วคราว**, **ทำต่อ** หรือ **ยกเลิก** ได้ และเปิดดูผลลัพธ์ได้จากปุ่ม **เปิดโฟลเดอร์ผลลัพธ์**

### คลังไฟล์ที่แตกแล้ว (`#/library`)
- แสดงเฉพาะไฟล์ที่แตกและบันทึกลง `<output_dir>/Library/SilverPalace/<Build>/Extracted/` จริงเท่านั้น
- แยกสถานะระหว่าง `EXTRACTED_VERIFIED` (ตรวจโครงสร้างไฟล์ผ่าน เช่น JSON, PNG, GLB, WebM, WAV, UTF-8) กับ `EXTRACTED_UNVERIFIED` (ไฟล์ไบนารีทั่วไปที่ตรวจขนาดตรงกับต้นฉบับ แต่ยังไม่มี parser ตรวจเนื้อหา)
- ไม่นำรายชื่อที่รู้จาก TSV (`KNOWN_PATH_ONLY`) มาปะปนกับไฟล์ที่แตกแล้ว

### ติดปัญหาและคีย์ / ดัชนีชื่อที่รู้ (`#/locked`)
- **แท็บ Known assets:** ค้นหาและกรองรายชื่อจาก `locked_known_names.tsv` (57,568 แถว) ตามคำค้น, Container, หมวด (อนุมานจาก prefix), และสถานะความพร้อม พร้อมปุ่ม **Copy Package Path** และ **Copy Container Name**
  - รายการที่เปิดเนื้อหาไม่ได้จะแสดงสถานะตามหลักฐานจริง (`KNOWN_PATH_ONLY`, `KEY_MISSING`, `INDEX_LOCKED`, `FILE_MISSING`) และ **ไม่แสดงภาพตัวอย่างปลอม**
- **แท็บ Needs attention:** ดูชุดไฟล์ที่ติดคีย์/สารบัญล็อก/ไฟล์หาย และนำเข้าคีย์ที่ได้รับอนุญาต (กรอก Key หรือเลือกไฟล์คีย์) โดยระบบจะเข้ารหัสคีย์ด้วย Windows DPAPI (`%LOCALAPPDATA%\Deducer\keystore.dpapi`) และไม่เขียนลง log หรือ settings
- **แท็บ Import TSV:** เลือกไฟล์ `.tsv` ผ่าน File Picker -> กด **Analyze TSV** เพื่อตรวจจำนวนแถว, duplicate, malformed rows และคำเตือน Version Mismatch ก่อนยืนยันแทนที่ดัชนีแบบ atomic

### วิเคราะห์เชิงลึก (`#/diagnostics`)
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
   - `FAesKey` ขนาด 32 bytes (64 hex digits, รองรับ prefix `0x`) ตรวจสอบรูปแบบผ่าน `Deducer.Core.Config.ArchiveKey.TryParse`
   - `FGuid` ใน CUE4Parse คาดหวัง hex string 32 หลักต่อเนื่อง (`KeyGuidHelper.Normalize`) ก่อนสร้าง `new FGuid(hex)` และส่งเข้า `AbstractVfsFileProvider.SubmitKey(FGuid, FAesKey)`
3. **มี Key Store / Key Provider ใดบ้าง:**
   - เดิม: `DeducerSettings.Load` (`src/Deducer.Core/Config/DeducerSettings.cs`) รองรับเฉพาะคีย์หลัก GUID ศูนย์จาก env `DEDUCER_AES_KEY`, `config/settings.json` (`aes_key`), และ `key_from` JSON (`aes_keys.SilverPalace`)
   - เพิ่มเติม: `Deducer.Core.Security.KeyDiscoveryService` + `SecureKeyStore` รองรับทั้ง 3 แหล่งเดิม, `aes_keys_by_guid` ใน `key_from`, ไฟล์ `config/keys.json` (optional) และ Local Encrypted Keystore (`DpapiKeyProtector` ผ่าน `crypt32.dll` `CryptProtectData`)
4. **การตรวจสอบความถูกต้องของคีย์:**
   - ทดสอบผ่าน `IAesVfsReader.TestAesKey(FAesKey)` ใน `ContainerScanner.ValidateReaderKey` ก่อนนำไป mount จริง; แยกผลชัดเจนเป็น `KEY_VALIDATED`, `KEY_INVALID`, `KEY_MISSING`, `KEY_FOUND_UNVALIDATED`, `KEY_SOURCE_UNAVAILABLE`, `KEY_VALIDATION_UNKNOWN`
5. **ข้อจำกัดและสิ่งที่ยังไม่ทราบ:**
   - จากไฟล์รายงาน `output/reports/LOCKED_DATA_REPORT.md` (เกม 1.0.63.6) พบ Container ที่ล็อก `376` ชุด (`223` `.pak` + `153` `.utoc/.ucas`) โดยแต่ละชุดมี Key GUID แยกกัน
   - ใน repository และไฟล์ติดตั้งเกมที่ตรวจไม่พบแหล่งคีย์หรือเอกสารทางการสำหรับคีย์ของ 376 ชุดนี้ และยังไม่ทราบว่าตัวเกมรับคีย์ดังกล่าวจากช่องทางใด
   - ดังนั้น Container ที่ยังไม่มีคีย์ที่ได้รับอนุญาตจะถูกแสดงสถานะ `KEY_MISSING` อย่างตรงไปตรงมาโดยไม่เดาคีย์, ไม่ brute-force และไม่เข้าถึง process memory ของเกม
