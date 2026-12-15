# Security Policy / นโยบายความปลอดภัย

## ขอบเขต / Scope

DEDUCER เป็นแอป Windows ที่ **อ่านอย่างเดียว** บนไฟล์เกมที่ผู้ใช้ติดตั้งเอง ไม่เปิดพอร์ตเครือข่าย
(หน้าจอแสดงผ่าน WebView2 และ MCP คุยผ่าน stdio) เรื่องที่ถือว่าเป็นช่องโหว่ เช่น

- แอปหรือ MCP server เขียน แก้ หรือลบไฟล์ในโฟลเดอร์เกม
- คีย์ AES หรือข้อมูลลับหลุดออกมาใน log, Diagnostic Report, ไฟล์ที่ส่งออก หรือ cache
- path traversal หรือการอ่านไฟล์นอกโฟลเดอร์ที่กำหนดผ่านหน้าจอหรือ MCP
- การรันโค้ดจากไฟล์ที่เปิด (เช่น ไฟล์ตัวอย่างที่ถูกสร้างมาโจมตีตัวอ่าน)
- สคริปต์ Blender / Unreal ที่เรียกใช้ทำงานเกินที่ระบุ

เรื่องที่ **ไม่ใช่** ช่องโหว่ของโปรเจกต์นี้: ระบบกันโกงหรือความปลอดภัยของตัวเกม, การถอดรหัสไฟล์เกมโดยไม่มีคีย์
(โปรเจกต์ไม่แจกคีย์ และไม่รับรายงานเรื่องการหาคีย์)

DEDUCER is a read-only Windows viewer for game files you installed yourself. It opens no network port.
In scope: any write to the game folder, secrets (AES keys) leaking into logs, reports, exports or cache,
path traversal, and code execution through a crafted input file. Out of scope: the game's own security or
anti-cheat, and requests for keys.

## วิธีรายงาน / How to report

**อย่าเปิด issue สาธารณะสำหรับช่องโหว่ / Do not open a public issue for a vulnerability.**

1. ใช้ปุ่ม **Security → Report a vulnerability** ของรีโปนี้บน GitHub (private advisory)
2. ถ้าปุ่มนั้นไม่มี ให้เปิด issue ที่ **ไม่มีรายละเอียดช่องโหว่** เขียนแค่ว่า "ต้องการรายงานเรื่องความปลอดภัย"
   แล้วรอให้ผู้ดูแลติดต่อกลับช่องทางส่วนตัว

ในรายงานควรมี: เวอร์ชันของ DEDUCER (ดูในแอปหรือ `docs/CHANGELOG.md`), ขั้นตอนทำซ้ำ, ผลที่เกิด และผลที่คาดหวัง
**อย่าแนบคีย์ AES จริง ไฟล์เกม หรือ `config/settings.json`**

## สิ่งที่คาดหวัง / What to expect

โปรเจกต์นี้ดูแลโดยคนเดียว จึงรับปากได้แค่แนวทางตามกำลัง: ตอบรับรายงานภายในราว 7 วัน
และแจ้งว่าจะแก้หรือไม่ ผู้รายงานจะได้รับเครดิตในบันทึกการแก้ไขถ้าต้องการ

## เวอร์ชันที่ดูแล / Supported versions

ดูแลเฉพาะเวอร์ชัน **0.8.x ล่าสุด** (ดู [docs/CHANGELOG.md](docs/CHANGELOG.md)) เวอร์ชันเก่ากว่านี้ไม่ได้รับการแก้ไข

## ช่องโหว่ที่รู้อยู่แล้ว / Known issues

ไลบรารี ImageSharp 3.1.12 มีช่องโหว่ที่รู้กัน แต่ CUE4Parse-Conversion ยังบังคับใช้เวอร์ชันนี้
จึงยังอัปเดตไม่ได้ (ดูหัวข้อ "ข้อจำกัด" ใน [README.md](README.md)) ให้เปิดเฉพาะไฟล์เกมที่ติดตั้งเองเท่านั้น
