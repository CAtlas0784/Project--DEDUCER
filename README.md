# DEDUCER

แอปบน Windows สำหรับเปิดดูไฟล์ของเกม Detective ที่ติดตั้งไว้ในเครื่องตัวเอง
ดูตาราง ข้อความ โมเดล 3D แอนิเมชัน คัตซีน วิดีโอ และเสียง และเทียบว่าแต่ละแพตช์เปลี่ยนอะไร

**[English](docs/README.en.md)** · [สิ่งที่เปลี่ยนในแต่ละเวอร์ชัน](docs/CHANGELOG.md) · [โครงสร้างโค้ด](docs/ARCHITECTURE.md) · [Auto Pipeline & ไฟล์ที่ล็อก](docs/LOCKED_AND_AUTO_PIPELINE.md)
## Prototype (only support 1game for now)
> [!IMPORTANT]
> - โปรเจกต์นี้ทำโดยแฟน ไม่เกี่ยวข้องกับผู้พัฒนาหรือผู้จัดจำหน่ายเกม
> - แอป **อ่านอย่างเดียว** ไม่แก้ไฟล์เกม ไม่ยุ่งกับเกมที่กำลังเล่นอยู่ และไม่แตะระบบกันโกง

## ทำอะไรได้

| หน้า | ใช้ทำอะไร |
|---|---|
| อัตโนมัติ (Home) | หน้าหลักแบบ Beginner-friendly ตรวจหาเกม สแกนแพ็กเกจ ทดสอบคีย์ และแตกไฟล์อัตโนมัติพร้อมปุ่มพัก/ทำต่อ/ยกเลิก |
| คลังไฟล์ (Library) | เรียกดูไฟล์ที่แตกและตรวจสอบความถูกต้องแล้ว (`EXTRACTED_VERIFIED` / `EXTRACTED_UNVERIFIED`) |
| ติดปัญหาและคีย์ | ดูแพ็กที่ล็อก, ค้นหา/กรองดัชนีชื่อไฟล์ที่รู้ (`57,568` รายการ), นำเข้า `locked_known_names.tsv` และเพิ่มคีย์ที่ได้รับอนุญาต |
| ไฟล์ | ค้นหาไฟล์ ดูตัวอย่าง ส่งออก และดูว่าไฟล์มาจากแพตช์ไหน |
| ตารางและข้อความ | อ่านตารางข้อมูลของเกม และข้อความ 13 ภาษารวมไทย |
| เทียบแพตช์ | ดูทีละแถวว่าแพตช์ไหนเพิ่ม ลบ หรือแก้อะไร |
| โปรโตคอล | ค้นหาคำสั่งและโครงสร้างข้อความที่ใช้คุยกับเซิร์ฟเวอร์ |
| โมเดล | ดูตัวละครพร้อมอาวุธและของถือ เล่นท่า ขยับและปรับขนาดกระดูกทุกชิ้นรวมใบหน้า บันทึกท่า ส่งออก glTF |
| ไทม์ไลน์ | เล่นคัตซีนพร้อมเสียงพูด เพลง และเสียงประกอบ ใช้กล้องของเกมหรือกล้องอิสระก็ได้ แยกฉากที่เกมเล่นจริงออกจากชิ้นส่วนย่อย และบอกว่าฉากไหนมีเสียงอะไร ส่งออกเป็นวิดีโอ MP4 พร้อมเสียงได้ |
| วิดีโอ | เล่นวิดีโอคัตซีน พร้อมเสียงพากย์ (ไฟล์วิดีโอของเกมไม่มีเสียงในตัว) |
| เสียง | ฟังเสียงประกอบ เพลง และเสียงพากย์ 4 ภาษา |
| วิเคราะห์เชิงลึก | ตรวจดู Container metadata, Key GUID mapping, ประวัติ Pipeline, log ที่ซ่อนคีย์ลับ และส่งออก Diagnostic Report |

## ความต้องการของเครื่อง

คอลัมน์แนะนำอิงเครื่องที่ใช้พัฒนาและทดสอบ (Windows 11, Ryzen 5 5600, RAM 32 GB, RTX 5060 Ti 16 GB, SSD NVMe, จอ 4K) ส่วนค่าขั้นต่ำเป็นการประเมิน ไม่ได้ทดสอบบนเครื่องที่อ่อนกว่า

| รายการ | ขั้นต่ำ (เปิดหน้าข้อมูล/ไฟล์ได้) | แนะนำ (Timeline และ World Scene) |
|---|---|---|
| ระบบปฏิบัติการ | Windows 10 64 บิต + WebView2 Runtime | Windows 11 64 บิต |
| CPU | 4 แกน (ประเมิน) | 6 แกน 12 เธรดขึ้นไป เช่น Ryzen 5 5600 (เครื่องทดสอบ) |
| RAM | 8 GB (ประเมิน) | 16 GB ขึ้นไป (เครื่องทดสอบ 32 GB; วัดตอนเปิด Timeline Cut020_H: แอปรวม WebView2 สูงสุดราว 6.5 GB) |
| การ์ดจอ | รองรับ WebGL2 (ประเมิน) | การ์ดจอแยก เช่น RTX 5060 Ti VRAM 16 GB (เครื่องทดสอบ; รุ่นที่เล็กกว่ายังไม่ได้ทดสอบ) |
| ดิสก์ | ที่ว่างราว 5 GB ไม่รวมเกม (ประเมิน) | SSD NVMe และที่ว่าง 10 GB ขึ้นไป ไม่รวมเกม: แคชไฟล์ที่แปลงแล้วตัดตัวเองที่ 3 GB (`DEDUCER_CACHE_MAX_MB` ปรับได้) |
| เกม | Silver Palace ติดตั้งแล้ว (แพ็กรวมราว 39 GB) และคีย์ของคุณเอง | เหมือนกัน |
| หน้าจอ | 1280×720 (ประเมิน) | 1920×1080 ขึ้นไป (เครื่องทดสอบ 3840×2160) |

หมายเหตุ: เปิด Timeline ครั้งแรกของแต่ละฉากต้องรอโหลดและเตรียมภาพ (หลายสิบวินาทีถึงราวสองนาทีในเครื่องที่ทดสอบ) ครั้งต่อไปเร็วขึ้นเพราะมีแคช ไม่จำเป็นต้องมี Blender หรือ Unreal (ดูหัวข้อระบบเรนเดอร์)

## ติดตั้ง

### สรุปสั้น: ต้องลงอะไรบ้าง

| โปรแกรม | จำเป็นไหม | ถ้าไม่ลงจะเป็นยังไง | ดาวน์โหลด |
|---|---|---|---|
| Windows 10/11 + WebView2 Runtime | **จำเป็น** | แอปเปิดไม่ได้ (Windows 11 มีมาให้แล้ว) | [WebView2](https://developer.microsoft.com/microsoft-edge/webview2/) |
| เกม Silver Palace | **จำเป็น** | ไม่มีไฟล์ให้เปิด | - |
| คีย์ AES ของเกม | **จำเป็น** | เปิดไฟล์ที่เข้ารหัสไม่ได้ (repo นี้ไม่มีคีย์ให้) | - |
| [vgmstream](https://vgmstream.org) | ไม่บังคับ | ใช้งานได้ปกติ แต่ไม่มีเสียง | vgmstream.org |
| [Blender](https://www.blender.org/download/) 5.3 (แนะนำ) | ไม่บังคับ | ใช้ตัวดูโมเดล 3D ในแอปได้ปกติ แต่สั่ง **เรนเดอร์ภาพคุณภาพสูง** ไม่ได้ | blender.org |
| Unreal Engine 5.4 | ไม่บังคับ (สำหรับผู้ใช้ขั้นสูง) | ระบบส่งออกเป็นชุดไฟล์ bundle ให้แทน แต่ไม่เรนเดอร์ผ่าน UE | Epic Games Launcher |
| .NET 10 SDK + Node.js | เฉพาะคนที่ build เอง | ถ้าใช้ตัวจาก Releases ไม่ต้องลง | [.NET](https://dotnet.microsoft.com/download) · [Node.js](https://nodejs.org) |

> [!TIP]
> ผู้ใช้ทั่วไปลงแค่ **ตัวแอป + เกม + คีย์** ก็ใช้งานได้แล้ว ส่วน vgmstream กับ Blender ค่อยลงทีหลังเมื่ออยากได้เสียงหรือภาพเรนเดอร์

**ต้องมี**
- Windows 10 หรือ 11 และ WebView2 Runtime (Windows 11 มีมาให้แล้ว)
- [.NET 10 SDK](https://dotnet.microsoft.com/download) และ [Node.js](https://nodejs.org) (เฉพาะกรณี build เอง)
- เกม Silver Palace ที่ติดตั้งไว้
- คีย์ AES ของเกม (repo นี้ไม่มีให้)
- ถ้าจะฟังเสียง: [vgmstream](https://vgmstream.org) (`vgmstream-cli.exe`)
- ถ้าจะเรนเดอร์ภาพคุณภาพสูง: Blender (ดูหัวข้อ [ระบบเรนเดอร์](#ระบบเรนเดอร์-blender--unreal-ไม่บังคับ))

**แบบไม่ต้อง build เอง:** โหลดจากหน้า Releases บน GitHub เลือกได้สองแบบ ไม่ต้องลง .NET หรือ Node.js
- `DEDUCER-x.y.z-win-x64.msi` ติดตั้งเฉพาะผู้ใช้คนนี้ ไว้ที่ `%LocalAppData%\Programs\DEDUCER` ไม่ต้องใช้สิทธิ์ admin มีหน้าจอติดตั้ง และมีทางลัดใน Start กับบนหน้าจอ เปิดครั้งแรกแอปจะถามที่อยู่เกมและคีย์เอง
- `DEDUCER-x.y.z-win-x64.zip` แตกไฟล์ไว้ที่ไหนก็ได้ที่เขียนไฟล์ได้

เปิดครั้งแรกแอปจะสร้าง `config/settings.json` ให้ ใส่ค่าตามตารางด้านล่าง แล้วเปิดใหม่ ถอนการติดตั้งแล้ว settings, cache และ output จะยังอยู่

**ขั้นตอน (build เอง)**
1. คัดลอก `config/settings.example.json` เป็น `config/settings.json`
2. แก้ค่าในไฟล์นั้นตามตารางด้านล่าง
3. ดับเบิลคลิก `DEDUCER.bat`

ครั้งแรกจะ build ให้เองก่อน ครั้งต่อไปเปิดได้ทันที ถ้าแก้โค้ดแล้ว ให้สั่ง `DEDUCER.bat build`

| ค่า | ใส่อะไร |
|---|---|
| `game_dir` | โฟลเดอร์เกม (โฟลเดอร์ที่มี `SilverPalace` อยู่ข้างใน) |
| `aes_key` | คีย์ AES แบบ hex 64 ตัว หรือจะใช้ตัวแปรเครื่อง `DEDUCER_AES_KEY` แทนก็ได้ |
| `key_from` | ใช้แทน `aes_key` ได้: ที่อยู่ไฟล์ JSON ที่มี `aes_keys.SilverPalace` |
| `audio_decoder` | ที่อยู่ `vgmstream-cli.exe` ถ้าเว้นว่าง แอปยังเปิดได้ แค่ไม่มีเสียง |
| `output_dir` | โฟลเดอร์สำหรับไฟล์ที่ส่งออก (ค่าเริ่มต้น `output`) |
| `blender_path` | ไม่บังคับ: ที่อยู่ `blender.exe` (ถ้าเว้นว่าง แอปตรวจหาจาก Registry / Program Files / Steam / PATH ให้เอง) |
| `preferred_renderer` | ไม่บังคับ: `blender-native-gpu` หรือ `unreal-native` ถ้าเว้นว่าง แอปเลือก renderer ที่พร้อมใช้งานให้เอง |
| `unreal_engine_path` | ไม่บังคับ: โฟลเดอร์ UE 5.4 เช่น `C:\Program Files\Epic Games\UE_5.4` |
| `unreal_project_path` | ไม่บังคับ: ไฟล์ `.uproject` ที่จะใช้ import ฉาก |
| `default_render_width` / `default_render_height` / `default_render_samples` | ไม่บังคับ: ขนาดและคุณภาพภาพเรนเดอร์ (ค่าเริ่มต้น 1280×720, 24 samples) |
| `render_timeout_seconds` | ไม่บังคับ: เวลาสูงสุดต่อการเรนเดอร์ 1 ครั้ง (30–1800 วินาที ค่าเริ่มต้น 240) |

`config/settings.json`, `output/` และ `cache/` ไม่ถูกเก็บใน git คีย์และไฟล์ที่ได้จากเกมจึงอยู่แค่ในเครื่องคุณ
หากยังไม่ตั้งค่า `game_dir` หรือคีย์ในไฟล์ แอปยังเปิดหน้าหลักได้และสามารถเลือกโฟลเดอร์เกมหรือนำเข้าคีย์ที่ได้รับอนุญาตผ่านหน้าจอได้โดยตรง (เก็บคีย์แยกแบบเข้ารหัสด้วย Windows DPAPI ใน `%LOCALAPPDATA%\Deducer\`)
แอปไม่ยอมให้ตั้ง `output` หรือ `cache` ไว้ในโฟลเดอร์เกม

## ระบบเรนเดอร์ (Blender / Unreal, ไม่บังคับ)

ตัวดูโมเดล 3D ในแอป (three.js) ใช้ได้เลยโดยไม่ต้องลงอะไรเพิ่ม แต่ถ้าต้องการ **ภาพนิ่งคุณภาพสูง** ที่มีแสง เงา และ shader แบบอนิเมะ (toon, face SDF, ผมโปร่งแสง ฯลฯ) DEDUCER จะเรียกโปรแกรมภายนอกที่คุณติดตั้งไว้ขึ้นมาทำงานเบื้องหลัง

**ทำงานยังไง**
1. DEDUCER อ่านไฟล์เกม แล้วแปลงเป็นฉากกลาง (โมเดล `.glb`, texture `.png`, ไฟล์ `scene_*.json`)
2. เปิด Blender หรือ Unreal **แบบไม่มีหน้าต่าง** ส่งไฟล์ฉากให้ แล้วรอรับภาพ PNG กลับมา
3. Blender/Unreal ปิดตัวเองเมื่อเรนเดอร์เสร็จ (เปิดใหม่ทุกครั้งที่สั่งเรนเดอร์ จึงใช้เวลาเปิดโปรแกรมรอบละหลายวินาที)

DEDUCER **ไม่ได้รวม Blender หรือ Unreal มาให้** ต้องติดตั้งเอง

### Blender (แนะนำ)
1. กด **"ติดตั้งให้ (winget)"** ในหน้า **ตั้งค่าครั้งแรก** หรือ **ตั้งค่า → ตรวจความพร้อมเครื่องมือเสริม** (หรือโหลด Blender **5.3** จาก [blender.org](https://www.blender.org/download/) เอง — รองรับขั้นต่ำ **4.2+**)
2. แอปตรวจหา Blender อัตโนมัติตามลำดับ: `blender_path` ใน settings → `DEDUCER_BLENDER_EXE` → Windows Registry → `Program Files\Blender Foundation\Blender *` (เลือกเวอร์ชันสูงสุด) → Steam → `%LocalAppData%\Programs` → `PATH`
3. ถ้าหาไม่เจอ กด **"ฉันติดตั้งแล้ว เลือกไฟล์เอง"** ในหน้า **ตั้งค่า** เพื่อเลือก `blender.exe` ได้เลย ไม่ต้องแก้ env var เอง (หรือใช้ `setx DEDUCER_BLENDER_EXE "D:\Blender\blender.exe"` ก็ยังได้)

> [!TIP]
> สำหรับเสียง (`vgmstream-cli`): ในหน้า **ตั้งค่า → ตรวจความพร้อมเครื่องมือเสริม** สามารถโหลด `.zip` จาก vgmstream.org แล้วกด **"นำเข้าจากไฟล์ .zip"** แอปจะแตกไฟล์ไปที่ `tools/vgmstream/` และตั้งค่า `audio_decoder` ให้อัตโนมัติ

### Unreal Engine 5.4 (ผู้ใช้ขั้นสูง)
- ติดตั้งผ่าน Epic Games Launcher (ใช้พื้นที่ ~40–60 GB) แล้วเปิด plugin **Python Editor Script Plugin**
- แอปหา UE 5.4 จาก `unreal_engine_path` ใน settings, ตัวแปรเครื่อง `DEDUCER_UE54_DIR`, `C:\Program Files\Epic Games\UE_5.4`, `D:\Epic Games\UE_5.4` และ registry ของ Epic
- ถ้าไม่มี UE ระบบจะส่งออกเป็นชุดไฟล์ bundle (`UnrealSceneManifest.json`) ให้นำไปเปิดเองภายหลัง และจะแสดงสถานะ `BLOCKED` แทนการแสร้งว่าเรนเดอร์สำเร็จ

> [!WARNING]
> - การเรนเดอร์ผ่าน **Unreal Engine 5.4 ยังไม่เคยทดสอบบนเครื่องจริง** มีแค่สคริปต์ import และชุดไฟล์ bundle ที่เตรียมไว้
> - ตัวติดตั้งจากหน้า Releases (MSI/ZIP) รุ่นใหม่จะรวมโฟลเดอร์ `scripts/` ไปด้วยแล้ว (ถ้าใช้รุ่นเก่ากว่านั้น ให้คัดลอก `scripts/` จาก repo มาไว้ข้าง `Deducer.exe`)

### เช็กว่าพร้อมหรือยัง / แก้ปัญหา

| อาการ | สาเหตุ | วิธีแก้ |
|---|---|---|
| ขึ้น `Blender 5.3 executable not found.` | หา `blender.exe` ไม่เจอ | ติดตั้ง Blender ที่โฟลเดอร์ปกติ หรือตั้ง `DEDUCER_BLENDER_EXE` |
| ขึ้น `Renderer script missing at ...` | ไม่มีโฟลเดอร์ `scripts/` ข้างตัวโปรแกรม | ใช้เวอร์ชันที่ build จาก repo หรือคัดลอกโฟลเดอร์ `scripts/` ไปไว้ข้าง `Deducer.exe` |
| เรนเดอร์ล้มเหลวเพราะ `timedOut=True` | ฉากใหญ่หรือเครื่องช้า | เพิ่ม `render_timeout_seconds` ใน settings |
| UE ขึ้น `BLOCKED` | ไม่ได้ติดตั้ง UE 5.4 | ปกติสำหรับผู้ใช้ทั่วไป ใช้ Blender แทนได้ |

## ปุ่มลัด

**กล้อง** (หน้าโมเดลและไทม์ไลน์)

| ปุ่ม | ทำอะไร |
|---|---|
| ลากเมาส์ซ้าย / กลาง / ล้อเมาส์ | หมุนรอบ / เลื่อน / ซูม |
| กดเมาส์ขวาค้าง + `W` `A` `S` `D` `Q` `E` | บินไปรอบ ๆ (หมุนล้อเมาส์ระหว่างบินเพื่อปรับความเร็ว) |
| `F` | ซูมไปที่ตัวละคร |
| `L` | ล็อกกล้องให้ตามตัวละคร |
| `Home` | กลับมุมเริ่มต้น |
| `Alt+Z` | กลับมุมกล้องก่อนหน้า |
| `Numpad 1` `3` `7` `9` | มองจากหน้า / ขวา / บน / หลัง |

**หน้าโมเดล:** `W` ย้าย · `E` หมุน · `R` ขยาย · `Esc` เลิกเลือกกระดูก · `Space` เล่น/หยุด · `Ctrl+Z` ย้อนกลับ · `Ctrl+Y` ทำซ้ำ

**หน้าไทม์ไลน์:** `Space` เล่น/หยุด · `X` ขยายภาพ · `Ctrl+Z` / `Ctrl+Y` ย้อนกลับ/ทำซ้ำ การเลื่อนเวลาและการซ่อนแทร็ก

ปุ่มลัดใช้ได้แม้คีย์บอร์ดเป็นภาษาไทย

## ให้ AI อ่านข้อมูลเกม (MCP)

มีเซิร์ฟเวอร์ MCP สำหรับให้ผู้ช่วย AI เช่น Claude Code อ่านข้อมูลเกมในเครื่องได้ ไม่เปิดพอร์ต

```
dotnet build src/Deducer.Mcp -c Release
claude mcp add deducer -- "<โฟลเดอร์โปรเจกต์>\src\Deducer.Mcp\bin\Release\net10.0\Deducer.Mcp.exe"
```

มี 8 คำสั่ง: `status`, `find`, `table`, `text`, `patch`, `proto`, `info`, `export`
คำตอบเป็นข้อความสั้นที่กำหนดความยาวได้ ผลลัพธ์ที่ใหญ่จะเขียนลง `output/` แล้วส่งกลับแค่ที่อยู่ไฟล์

## ข้อจำกัด

- เปิดได้เฉพาะไฟล์ที่ไม่ล็อก ฉาก ตัวละคร และเสียงส่วนใหญ่ของบทหลัง ๆ อยู่ในแพ็กที่ล็อก
- สีและแสงไม่เหมือนในเกมเป๊ะ เพราะ shader ต้นฉบับของเกมใช้นอกเกมไม่ได้ ตัวดูในแอปจึงใช้วัสดุมาตรฐานแทน ชิ้นที่หาสีไม่เจอจะเป็นสีเทา ถ้าเรนเดอร์ผ่าน Blender จะได้ shader ที่สร้างเลียนแบบขึ้นใหม่ (toon, face SDF, ผม) ใกล้ของจริงกว่า แต่บางส่วนยังเป็นแค่การประมาณ
- ผมและผ้าไม่แกว่งเองตามแรง แต่ขยับกระดูกของมันเองได้
- คัตซีนจะไม่มีฉาก แสง หรือเอฟเฟกต์ส่วนที่ล็อกหรือแอปยังไม่รองรับ รายการไฟล์ที่ขาดแสดงอยู่ข้างจอ
- เสียงคัตซีนผูกกับไฟล์หลักของฉาก (ชื่อลงท้าย `MAINSEQ`) ถ้าเปิดไฟล์ช็อตย่อยเดี่ยว ๆ จะไม่มีเสียง เสียงที่อยู่ในแพ็กที่ล็อกจะแสดงเป็นแถบเส้นประ คำบรรยายบทพูดอยู่ในไฟล์ที่ล็อก จึงยังไม่มีซับไตเติล
- เพลงคัตซีนในเกมเปลี่ยนสดตามสถานะของระบบเสียง แอปเล่นเพลง `Mus_` ที่ชื่อตรงกับสถานะนั้น ถ้าเพลงอยู่ในแพ็กที่ล็อกหรือไม่มีไฟล์จะไม่มีเพลง และจังหวะเปลี่ยนเพลงอาจไม่ตรงกับในเกมทุกจุด
- ไลบรารีอ่านรูป ImageSharp 3.1.12 มีช่องโหว่ที่รู้กันแล้ว แต่ CUE4Parse-Conversion ยังบังคับใช้เวอร์ชันนี้ จึงยังอัปเดตไม่ได้ ใช้แอปนี้เปิดเฉพาะไฟล์เกมที่ติดตั้งเองเท่านั้น

## สำหรับคนพัฒนา

```
dotnet test
cd web && npm run build && npm run test:mock
src\Deducer.App\bin\Release\net10.0-windows\Deducer.exe --selftest <โฟลเดอร์เก็บภาพ>
```

- หลังบ้าน: C# (.NET 10) ใช้ [CUE4Parse](https://github.com/FabianFG/CUE4Parse) อ่านไฟล์ Unreal
- หน้าจอ: React + TypeScript + Tailwind + three.js แสดงผ่าน WebView2 โดยไม่เปิดพอร์ต
- Renderer ภายนอก: `BlenderNativeRendererBackend` / `UnrealRendererBackend` (ทั้งคู่ implement `IRendererBackend`) เรียก `blender.exe --background --python scripts/blender_native_renderer.py` หรือ `UnrealEditor-Cmd.exe -ExecutePythonScript=...` เป็นโปรเซสแยก ส่งต่อข้อมูลผ่าน `NormalizedSceneGraph` ที่ไม่ผูกกับ renderer ตัวไหน
- เทสต์ใช้ไฟล์จำลองทั้งหมด ไม่ต้องมีเกมในเครื่อง
- รายละเอียดโครงสร้างและ API อยู่ใน [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md), [docs/EXTENDING.md](docs/EXTENDING.md), [docs/ADR-001-MULTI-ENGINE-RENDERING.md](docs/ADR-001-MULTI-ENGINE-RENDERING.md) และ [docs/LOCKED_AND_AUTO_PIPELINE.md](docs/LOCKED_AND_AUTO_PIPELINE.md)

## Roadmap & ร่วมพัฒนา (เปิดรับ PR)

โปรเจกต์นี้เปิดรับ Pull Request ทั้งเรื่องฟีเจอร์ใหม่, ปรับ UX, เพิ่มเกมใหม่ และแก้บั๊ก ด้านล่างคือแผนพัฒนาที่วางไว้และจุดที่ช่วยได้ทันที:

### แผนพัฒนาระยะใกล้ – ยาว

| ระยะ | หัวข้อ | สถานะ / สิ่งที่ต้องทำต่อ |
|---|---|---|
| **ระยะใกล้** | ประสบการณ์ติดตั้งสำหรับผู้ใช้ทั่วไป (Setup Doctor) | เพิ่มตัวตรวจความพร้อม, winget install, นำเข้า `vgmstream` `.zip`, รวม `scripts/` ใน Release แล้ว — เหลืออัปเดตตัวติดตั้ง MSI bundle (ถ้าต้องการ) และทดสอบ E2E บนเครื่องเปล่า |
| **ระยะใกล้** | เชื่อมปุ่ม Render Offline เข้าหน้า Models / World / Timeline | Backend `POST engine/native-render` พร้อมแล้ว แต่หน้าเว็บยังสั่งเรนเดอร์จาก UI โดยตรงไม่ครบทุกหน้า |
| **ระยะกลาง** | ทดสอบ Unreal Engine 5.4 บนเครื่องจริง | `UnrealRendererBackend` และ `scripts/ue54_scene_importer.py` เตรียมไว้แล้ว แต่ยัง **BLOCKED** เพราะไม่มี UE 5.4 บนเครื่องพัฒนา — ใครมี UE 5.4 ช่วยรันทดสอบ + จับภาพผลลัพธ์จริงได้ |
| **ระยะกลาง** | World Reconstruction & Landscape | `SP_OW_Main` ยังขาด Landscape/พื้นผิวบางส่วน และการขยาย World Partition แบบ Multi-Ring ยังต้องจูนเพิ่มเติม |
| **ระยะกลาง** | ความเหมือนของ Shader & Niagara VFX | `FrontHair OpacityBrow` ยังเป็นการประมาณใน EEVEE Next (UE5 CustomStencil ไม่มีแบบ native) และ Niagara ใช้การจำลองจาก Material+Mesh+SubUV แทน VM จริง |
| **ระยะยาว** | รองรับหลายเกม (`GameProfile`) และ Unity | ย้ายค่าเฉพาะ Silver Palace เข้า `GameProfile` กลาง และพัฒนา `UnityAssetAdapter` / `UnityRendererBackend` จากสถานะ `NotValidated` (ดู [docs/EXTENDING.md](docs/EXTENDING.md) และ [docs/ADR-001-MULTI-ENGINE-RENDERING.md](docs/ADR-001-MULTI-ENGINE-RENDERING.md)) |

### จุดที่เริ่มต้นช่วยได้ง่าย (Good First Contributions)
- **UX & การแปล (ไทย / อังกฤษ)**: ปรับข้อความหน้า Setup, Settings, คำแนะนำเครื่องมือเสริม ใน `web/src/`
- **เพิ่มโปรไฟล์เกมใหม่**: ดูตารางจุดที่ผูกกับ Silver Palace ใน [docs/EXTENDING.md](docs/EXTENDING.md#4-สูตรเพิ่มเกมใหม่)
- **ปรับ Material / Shader Profile ใน Blender**: แก้ไข [scripts/silver_palace_blender_profile.py](scripts/silver_palace_blender_profile.py)
- **ทดสอบและส่งผลรัน UE 5.4 จริง**: ทดสอบ `scripts/ue54_scene_importer.py` กับ UE 5.4 และส่ง log / ภาพตัวอย่างกลับมา

### กติกาการส่ง PR
1. **ห้าม commit คีย์ AES, ไฟล์เกม, ภาพจากเกม หรือ `config/settings.json`**
2. โฟลเดอร์เกมต้องถูกอ่านอย่างเดียวเสมอ (เขียนไฟล์ออกผ่าน `Exporter` / `output_dir` เท่านั้น)
3. รันเช็กให้ผ่านก่อนเปิด PR:
   ```powershell
   dotnet test
   cd web && npm run build && npm run test:mock
   ```
4. อ่านแนวทางเพิ่มฟีเจอร์และกฎสถาปัตยกรรมเพิ่มเติมได้ที่ [docs/EXTENDING.md](docs/EXTENDING.md)

## สัญญาอนุญาต

[AGPL-3.0](LICENSE) ใช้กับโค้ดใน repo นี้เท่านั้น ไม่รวมไฟล์หรือข้อมูลใด ๆ ของเกม ซึ่งเป็นของเจ้าของลิขสิทธิ์
