# Contributing / ร่วมพัฒนา

ขอบคุณที่สนใจช่วย DEDUCER โปรเจกต์นี้เปิดรับ Pull Request ทั้งฟีเจอร์ใหม่ ปรับ UX แปลภาษา เพิ่มเกม และแก้บั๊ก
แผนพัฒนาและจุดเริ่มต้นที่ช่วยง่ายอยู่ในหัวข้อ "Roadmap & ร่วมพัฒนา" ของ [README.md](README.md) และ [docs/ROADMAP.md](docs/ROADMAP.md)

Pull requests are welcome (features, UX, translations, new game profiles, bug fixes). The README has the roadmap and
good first contributions. English overview: [docs/README.en.md](docs/README.en.md).

## กฎที่ห้ามพลาด / Hard rules

1. **ห้าม commit** คีย์ AES, ไฟล์เกม (`.pak` `.ucas` `.utoc` `.uasset` ฯลฯ), ภาพหรือเสียงที่ดึงจากเกม, หรือ `config/settings.json`
   (ถูกใส่ใน `.gitignore` แล้ว ตรวจ `git status` ก่อน push ทุกครั้ง)
2. โฟลเดอร์เกมต้อง **อ่านอย่างเดียว** เขียนไฟล์ออกผ่าน `Exporter` / `output_dir` เท่านั้น
3. ห้ามแตะระบบกันโกงหรือเกมที่กำลังรันอยู่
4. ห้ามแนบคีย์หรือไฟล์เกมใน issue / PR / ภาพหน้าจอ ถ้าต้องแสดงผล ให้ใช้ภาพที่ตัดส่วนที่เป็นเนื้อหาของเกมออก

## เริ่มต้น / Setup

ต้องมี Windows 10/11, .NET 10 SDK, Node.js และ WebView2 Runtime (รายละเอียดใน README หัวข้อ "ติดตั้ง")

```powershell
git clone <url ของรีโปนี้>
cd Project--DEDUCER
copy config\settings.example.json config\settings.json   # แก้ค่าตามเครื่องคุณ ไฟล์นี้ไม่ถูก commit
```

เทสต์ทั้งหมดใช้ไฟล์จำลอง **ไม่ต้องมีเกมในเครื่อง** จึงรันได้เลย

## ก่อนเปิด PR / Before opening a PR

```powershell
dotnet test
cd web; npm run build; npm run test:mock
```

ต้องผ่านทั้งสองชุด เทสต์เขียนไฟล์ลง `output/` จำนวนมาก (หลาย GB) หลังรันให้ล้างด้วย `scripts/clean-test-output.ps1`

## โครงสร้างและแนวทาง / Where things live

- หลังบ้าน C# (.NET 10) ใช้ [CUE4Parse](https://github.com/FabianFG/CUE4Parse) อ่านไฟล์ Unreal: `src/`
- หน้าจอ React + TypeScript + Tailwind + three.js: `web/src/`
- สคริปต์ Blender / Unreal: `scripts/`
- แนวทางเพิ่มฟีเจอร์และกฎสถาปัตยกรรม: [docs/EXTENDING.md](docs/EXTENDING.md), [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md)
- เพิ่มเกมใหม่: ดูสูตรใน [docs/EXTENDING.md](docs/EXTENDING.md#4-สูตรเพิ่มเกมใหม่)

## สไตล์ PR / PR style

- หนึ่ง PR ต่อหนึ่งเรื่อง (หนึ่งหมวดงาน) เขียนว่าแก้อะไร เพราะอะไร และตรวจอย่างไร (เทสต์ ภาพหน้าจอ)
- ถ้าเปลี่ยนพฤติกรรมที่ผู้ใช้เห็น ให้เพิ่มบรรทัดสั้น ๆ ใน [docs/CHANGELOG.md](docs/CHANGELOG.md) ตามรูปแบบเดิมของไฟล์
- อย่าเขียนว่า "เสร็จแล้ว" ถ้ายังไม่ได้รันเทสต์ ถ้าส่วนไหนยังไม่ได้ตรวจ ให้บอกไว้ตรง ๆ
- ภาษาไทยหรืออังกฤษก็ได้ทั้ง issue และ PR

## รายงานบั๊ก / Bug reports

เปิด issue พร้อม: เวอร์ชันของ DEDUCER, ขั้นตอนทำซ้ำ, ผลที่เกิด vs ผลที่คาดหวัง และ log ถ้ามี
(log ของแอปซ่อนคีย์ลับให้แล้ว แต่ตรวจก่อนแปะทุกครั้ง) **ช่องโหว่ความปลอดภัยอย่าเปิด issue สาธารณะ** ดู [SECURITY.md](SECURITY.md)

## สัญญาอนุญาต / License

โค้ดที่ส่งเข้ามาจะอยู่ภายใต้ [AGPL-3.0](LICENSE) เช่นเดียวกับโปรเจกต์ ซึ่งใช้กับโค้ดใน repo นี้เท่านั้น
ไม่รวมไฟล์หรือข้อมูลของเกมซึ่งเป็นของเจ้าของลิขสิทธิ์
