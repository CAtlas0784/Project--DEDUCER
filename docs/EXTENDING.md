# การเพิ่มระบบใหม่หรือเกมใหม่ใน DEDUCER

เอกสารนี้บอกว่าถ้าจะเพิ่มความสามารถ หรือทำให้ DEDUCER เปิดเกมอื่นได้ ต้องแก้ตรงไหนและทำตามลำดับไหน
รายละเอียดเส้นทาง API และรูปแบบไฟล์อยู่ใน [ARCHITECTURE.md](ARCHITECTURE.md) อ่านคู่กัน

## 1. ภาพรวม: ข้อมูลเดินทางยังไง

```
ไฟล์เกม (อ่านอย่างเดียว)
  → src/Deducer.Core     เปิด pak/utoc, ตาราง, แพตช์, โปรโตคอล, วิดีโอ, เสียง
  → src/Deducer.Media    โมเดล, texture, แอนิเมชัน, timeline, cache
  → src/Shared           GameServices รวมทุกบริการไว้ที่เดียว (ใช้ทั้งแอปและ MCP)
  → src/Deducer.App      Backend.cs แปลง https://deducer.local/api/... เป็นการเรียกบริการ
  → web/src              หน้าจอ React (pages/) และตัวแสดง 3D three.js (viewer/)
```

- หน้าจอคุยกับหลังบ้านผ่าน WebView2 โดยตรง **ไม่เปิดพอร์ต**
- ตัวเลข พิกัด และไฟล์ไบนารีถูกแปลงเป็นแบบของ three.js ตั้งแต่หลังบ้าน (Y ชี้ขึ้น หน่วยเมตร) หน้าจอจึงไม่ต้องรู้เรื่อง Unreal

## 2. กฎที่ห้ามพัง (ทุกงาน)

| กฎ | ทำยังไง |
|---|---|
| โฟลเดอร์เกมอ่านอย่างเดียว | เขียนไฟล์ผ่าน `Exporter.Write` / `Exporter.Append` เท่านั้น ซึ่งใช้ `PathGuard` กันไม่ให้หลุดออกนอก `output_dir` หรือเข้าไปในโฟลเดอร์เกม |
| ไม่มีคีย์หรือข้อมูลเกมใน git | repo เป็นสาธารณะ ห้าม commit ไฟล์เกม ภาพจากเกม คีย์ หรือ `config/settings.json` เทสต์ใช้เกมจำลองใน `tests/*/Support.cs` |
| ไม่แตะเกมที่กำลังรัน และระบบกันโกง | DEDUCER อ่านแค่ไฟล์บนดิสก์ |
| ไลบรารีมาจาก nuget.org และ npm เท่านั้น | แหล่งอื่นต้องถามเจ้าของ repo ก่อน และบันทึกเหตุผลไว้ |
| ไม่มี path ส่วนตัวในไฟล์ที่ commit | ใช้ path สัมพัทธ์หรือ `%LocalAppData%` |

## 3. สูตรเพิ่มระบบใหม่ (ตัวอย่าง: หน้าใหม่ที่ดึงข้อมูลจากเกม)

ทำตามลำดับนี้ แต่ละขั้นเล็กพอจะเทสต์ได้เลย

1. **ตัวอ่าน** อยู่ใน `src/Deducer.Core/<เรื่อง>/` หรือ `src/Deducer.Media/` ถ้าเกี่ยวกับภาพ เสียง หรือ 3D
   - รับ `GameLibrary` เข้ามา แล้วอ่านผ่านมัน ไม่เปิดไฟล์เกมเอง
   - งานหนักให้เก็บผลไว้ใน cache (`DiskCache` ใน Media) และผูก cache กับเวอร์ชันเกม จะได้ล้างเองเมื่อเกมอัปเดต
   - งานที่ใช้เวลานาน (เช่น timeline ที่ใช้ราว 5 นาทีในรอบแรก) ให้ทำเบื้องหลัง แล้วตอบ `ready: false` ไปก่อน ดูตัวอย่างใน `src/Shared/TimelineCatalog.cs`
2. **ลงทะเบียนบริการ** ใน `src/Shared/GameServices.cs`
3. **เส้นทาง API** ใน `src/Deducer.App/Backend.cs` เพิ่มเป็น `case ("GET", "ชื่อ")` ใน `Run`
   - ตอบ JSON ด้วย `Reply.Json` ตอบไบนารีด้วย `Reply.Bytes`
   - ข้อผิดพลาดที่ผู้ใช้แก้ได้ให้โยน `ArgumentException` แอปจะแปลงเป็น 4xx พร้อม `{ error }`
   - เพิ่มบรรทัดในตารางเส้นทางของ `docs/ARCHITECTURE.md` ด้วย
4. **ชนิดข้อมูลฝั่งหน้าจอ** ใน `web/src/lib/api.ts` แล้วเรียกด้วย `get<T>('ชื่อ', {...})` หรือ `send(...)`
5. **ข้อมูลจำลอง** ใน `web/mock/plugin.ts` เพื่อให้ `npm run dev` และ `npm run test:mock` ใช้ได้โดยไม่ต้องมีเกม
6. **หน้าจอ** สร้าง `web/src/pages/ชื่อ.tsx` แล้วเพิ่มในรายการ `pages` ของ `web/src/App.tsx` (id, ชื่อไทย, ชื่ออังกฤษ, ไอคอนจาก lucide-react)
   - ข้อความทุกคำใช้ `t('ไทย', 'English')`
   - ใช้ชิ้นส่วนจาก `@/ui` (Button, Select, PagedList, Panel, toast ...) ให้หน้าตาเหมือนหน้าอื่น
   - รายการยาวใช้ `usePaged` + `PagedList` ซึ่งโหลดทีละหน้า
7. **เทสต์** (ดูข้อ 6)
8. **เอกสาร**: `docs/CHANGELOG.md`, README ทั้ง `README.md` (ไทย) และ `docs/README.en.md` (อังกฤษ)

### ถ้าเป็นงานในตัวแสดง 3D

- `web/src/viewer/` เป็น TypeScript ล้วน ไม่ใช่ React: `viewport.ts` (ฉาก กล้อง ลูปวาด), `character.ts` (โมเดลหลายชิ้นที่ใช้กระดูกชุดเดียว), `pose.ts` (การแก้ท่า), `sequence.ts` (timeline), `audio.ts` (เสียงตามเวลา), `record.ts` (ส่งออกวิดีโอ)
- หน้า React สั่งงานผ่านคลาสพวกนี้ และเปิดให้เทสต์เข้าถึงด้วย `window.deducer`
- การแก้ท่าทุกอย่างเก็บใน `PoseEdits` จึงได้ย้อนกลับ/ทำซ้ำและบันทึกท่าไปด้วยเลย ถ้าเพิ่มค่าใหม่ให้เก็บในนั้น (ตัวอย่าง: สไลเดอร์เป้าเก็บใน `edits.morphs`)
- ถ้าเกมไม่มีกระดูกให้ปรับ ให้สร้าง shape key ตอนสร้าง geometry แบบ `crotchShape` ใน `character.ts` ไม่ต้องไปแก้ skin weight

## 4. สูตรเพิ่มเกมใหม่

ตอนนี้ DEDUCER ผูกกับ Silver Palace ในหลายจุด ก่อนเพิ่มเกมที่สอง ควรรวมค่าเฉพาะเกมไว้ใน "โปรไฟล์เกม" ที่เดียวก่อน (เช่น `record GameProfile` ใน Core) แล้วให้ทุกจุดด้านล่างอ่านจากโปรไฟล์ ไม่อย่างนั้นจะต้องไล่ `if` ทั่วโปรแกรม

### จุดที่ผูกกับ Silver Palace อยู่ตอนนี้

| เรื่อง | ไฟล์ | ค่าที่เป็นของเกมนี้ |
|---|---|---|
| ชื่อโฟลเดอร์โปรเจกต์ Unreal | `GameLibrary.cs`, `AudioService.cs`, `AssetInspector.cs`, `KnownAssetIndex.cs`, `PipelineOrchestrator.cs` | `SilverPalace/Content/...` |
| เวอร์ชัน Unreal | `GameLibrary.cs`, `ContainerDiagnostics.cs` | `EGame.GAME_UE5_4` (`GAME_SilverPalace` ของ CUE4Parse เปิด build นี้ไม่ได้) |
| แก้หัว IoStore เฉพาะเกม | `IoStoreCompatibility.cs` | `PatchSilverPalaceContainerHeaders` |
| หาโฟลเดอร์เกมอัตโนมัติ | `DeducerSettings.cs` (`TryFindGame`, รายการ path ที่มักติดตั้ง) | ชื่อ launcher และโฟลเดอร์ `Silver Palace` |
| ไฟล์เวอร์ชัน | `GameLibrary.cs`, `DeducerSettings.cs` | `Saved/Version/Version.txt` |
| ชื่อคีย์ในไฟล์ JSON | `DeducerSettings.cs`, `KeyStore.cs` | `aes_keys.SilverPalace` |
| ตารางฉากที่เกมเล่น | `AudioService.cs` | `DT_SPSequenceConfig` |
| หมวดของ timeline | `TimelineGroups.cs` | โฟลเดอร์ `SeqRes`, `ArtRes` และ `_H` |
| การต่อชิ้นตัวละคร | `CharacterRules.cs` | ชื่อไฟล์ `_Body`, `_Face`, `_Hair`, `_Hat`, `_State01` |
| โฟลเดอร์ใน output | หลายไฟล์ใน `Pipeline/`, `Diagnostics/` | `Library/SilverPalace/<build>/...` |
| เสียง | `AudioService.cs` | ใช้ Wwise และกราฟบทพูดของเกมนี้ |
| ข้อความในหน้าจอ | `web/src/pages/Setup.tsx` และ README | ชื่อเกม |

### ลำดับงานเมื่อเพิ่มเกม

1. **สำรวจก่อนเขียนโค้ด** ในโฟลเดอร์ชั่วคราว ไม่ใช่ใน repo
   - เวอร์ชัน Unreal และค่า `EGame` ที่ mount ได้จริง
   - จำนวน pak/utoc ที่เปิดได้และที่ล็อก
   - ลองเปิดโมเดล 1 ตัว, texture 1 รูป, แอนิเมชัน 1 ไฟล์, ตาราง 1 ไฟล์
   - ถ้าเปิดไม่ได้ ให้หยุดและสรุปว่าติดตรงไหนก่อน (แบบที่ทำกับ StaticMesh ของเกมนี้ ซึ่งมีช่องข้อมูลเพิ่มเอง ดู ARCHITECTURE.md)
2. **สร้างโปรไฟล์เกม** ที่เก็บทุกค่าในตารางด้านบน แล้วเลือกโปรไฟล์จาก `config/settings.json` (เช่น `"game": "silverpalace"`)
3. **ทำทีละชั้น**: เปิดไฟล์ → รายการไฟล์ → ตาราง → โมเดล → แอนิเมชัน → timeline → เสียง ชั้นที่ยังไม่รองรับให้หน้าจอบอกตรง ๆ ว่ายังไม่รองรับ อย่าแสดงหน้าว่าง
4. **cache และ output แยกตามเกม** เพื่อไม่ให้ไฟล์ของสองเกมปนกัน
5. **เทสต์**: เพิ่มเกมจำลองของเกมใหม่ใน `Support.cs` (โครงโฟลเดอร์ ไม่ใช่ไฟล์จริง) และเทสต์ว่าเลือกโปรไฟล์ถูก
6. แก้ README หัวข้อ "Prototype (only support 1game for now)"

## 5. รายการเช็กก่อนส่งงาน

- [ ] `dotnet test` ผ่านทั้ง 3 ชุด
- [ ] `cd web && npm run build` ผ่าน (มีตรวจชนิดข้อมูลด้วย) และ `npm run test:mock` ผ่าน
- [ ] ลองในแอปจริงด้วย self-test: `Deducer.exe --selftest <โฟลเดอร์ผล> --script <ไฟล์.js>`
  - ในสคริปต์มี `api`, `page`, `shot`, `log`, `until`, `cdp`, `sleep` ถ้าสคริปต์โยน error โปรแกรมจะจบด้วยรหัส 1
  - self-test ใช้โฟลเดอร์ WebView2 ของตัวเอง ถ้าขึ้น "resource in use" แปลว่ามี msedgewebview2 ค้างจากรอบก่อน ให้ปิดเฉพาะตัวที่ command line มี `Deducer\WebView2-selftest` (อย่าปิด Deducer.exe ทุกตัว ผู้ใช้อาจเปิดของตัวเองอยู่)
  - ตั้ง `output_dir` ของเครื่องเทสต์ไปที่โฟลเดอร์ชั่วคราว จะได้ไม่ปนกับไฟล์ของผู้ใช้
- [ ] ดูภาพจาก `shot` ด้วยตา อย่าเชื่อแค่ว่า "ไม่มี error"
- [ ] CHANGELOG และ README ทั้งสองภาษา
- [ ] `git diff` ไม่มีคีย์ path ส่วนตัว หรือไฟล์เกม

## 6. ปล่อยเวอร์ชัน

1. push ขึ้น `main` บน Gitea ซึ่ง mirror ไป GitHub อัตโนมัติ
2. สร้าง tag `vX.Y.Z` แล้ว push tag
3. GitHub Actions (`.github/workflows/package.yml`) จะทำตามลำดับ:
   - เทสต์
   - build exe ไฟล์เดียว (ไม่ต้องลง .NET หรือ Node)
   - ทำ zip และ MSI
   - **ติดตั้ง MSI จริงบนเครื่อง Windows ใหม่ เปิดแอป ตรวจด้วย `installer/smoke.js` แล้วถอนการติดตั้ง**
   - สร้าง Release พร้อมไฟล์ทั้งสอง
4. ถ้าขั้นไหนไม่ผ่าน จะไม่มี Release ออกไป

ถ้าเพิ่มอะไรที่ผู้ใช้ต้องเห็นตั้งแต่เปิดแอปครั้งแรก ให้เพิ่มการตรวจใน `installer/smoke.js` ด้วย

## 7. เรื่องที่เคยพลาด (อย่าพลาดซ้ำ)

| เรื่อง | บทเรียน |
|---|---|
| publish ไฟล์เดียว | อย่าใช้ `IncludeAllContentForSelfExtract` เพราะทำให้หา `web/dist` ไม่เจอ |
| MSI | ติดตั้งแบบรายผู้ใช้ไปที่ `%LocalAppData%\Programs\DEDUCER` เพราะแอปเขียน config และ cache ข้างตัวเอง ซึ่ง Program Files เขียนไม่ได้ |
| YAML ของ workflow | ข้อความที่มี `: ` ต้องอยู่ใน `run: \|` ไม่อย่างนั้น GitHub อ่านไฟล์ไม่ได้ |
| ผมตัวละครขาดที่คิ้ว | alpha ของ texture ผมเป็น mask แสงเงา ไม่ใช่ความโปร่งใส |
| โลโก้ | ใช้ไอคอนหน้าต่างมาตรฐานของ Windows Forms (`src/Deducer.App/deducer.ico`, `web/public/icon.png`) อย่าเปลี่ยนโดยไม่ถามเจ้าของ |
| รายการที่รอข้อมูลเบื้องหลัง | อย่าให้การถามซ้ำล้างรายการทุกครั้ง ไม่อย่างนั้นจะกะพริบ (ยังค้างแก้ในหน้า Timeline) |
| ไฟล์ข้อความ | repo ใช้ CRLF ถ้าแก้ด้วยสคริปต์ ให้รักษาแบบบรรทัดเดิมไว้ |

## 8. งานที่ยังค้าง

- หน้า Timeline: วิดีโอที่ส่งออกไม่มีเสียงในเครื่องของผู้ใช้ (ในเทสต์มีแทร็กเสียง แต่ยังไม่ได้วัดว่ามีเสียงจริง) และรายการทางซ้ายกะพริบทุก 3 วินาทีระหว่างที่นับเสียงของแต่ละฉาก
- glTF ที่ส่งออกยังไม่รวมการแก้ท่าของผู้ใช้
- Ctrl+Z ยังไม่ย้อนการเพิ่มหรือลบชิ้นทั้งชิ้น
