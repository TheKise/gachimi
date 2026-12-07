# Gachimi 🐱 — điều khiển máy tính bằng điện thoại

Gồm 2 app:
- **Windows**: `dist/windows/Gachimi.exe` — chạy nền ở khay hệ thống, hiện mã QR để ghép điện thoại.
- **Android**: `dist/windows/Gachimi.apk` — app trên điện thoại.

## Tải về
Bản mới nhất: **[Releases](https://github.com/TheKise/gachimi/releases/latest)**
- Máy tính: [Gachimi.exe](https://github.com/TheKise/gachimi/releases/latest/download/Gachimi.exe)
- Điện thoại: [Gachimi.apk](https://github.com/TheKise/gachimi/releases/latest/download/Gachimi.apk)

## Cài đặt
### Máy tính
1. Chạy `dist/windows/Gachimi.exe` (cần .NET 8 Desktop + ASP.NET Core Runtime — máy này đã có).
2. Windows hỏi tường lửa → **Allow / Cho phép** (mạng Private).
3. Cửa sổ hiện mã QR + mã PIN. Đóng cửa sổ = ẩn xuống khay hệ thống; thoát bằng chuột phải biểu tượng → Thoát.
4. Tích "Khởi động cùng Windows" nếu muốn luôn sẵn sàng.

### Điện thoại (Android 9+)
1. Mở trình duyệt điện thoại → `http://<IP máy tính>:8765/app.apk` (hoặc tab Hệ thống trong trang web Gachimi → "Tải Gachimi.apk").
2. Cho phép "Cài ứng dụng không rõ nguồn gốc" khi được hỏi, cài đặt.
3. Mở Gachimi → chạm tên máy tính (tự tìm trong Wi-Fi) hoặc quét QR → nhập PIN.

## Tính năng
| | Wi-Fi | Bluetooth |
|---|---|---|
| Touchpad, nút chuột, cuộn | ✓ | ✓ |
| Gõ chữ | ✓ có tiếng Việt | ✓ chỉ không dấu |
| Phím tắt, media, trình chiếu | ✓ | ✓ |
| Nhắn tin 2 chiều, clipboard 2 chiều | ✓ | – |
| Gửi file (cả từ nút Chia sẻ của Android) | ✓ | – |
| Mở link, khoá/tắt máy | ✓ | – |
| Cần cài app trên máy tính | Có | Không |

- **Cửa sổ**: tab 🪟 trên điện thoại hiện các cửa sổ đang mở trên máy tính, tự cập nhật theo thời gian thực; chạm để chuyển sang, có nút thu nhỏ / phóng to / đóng.
- **Phím âm lượng chuyển slide**: bật trong Cài đặt của app Android.
- **Cập nhật**: máy tính tự tải và cài bản mới (khi không có điện thoại nào đang dùng), có thể tắt bằng ô "Tự cập nhật". Điện thoại tự tải APK ngầm, chỉ cần bấm "Cập nhật" → "Cài đặt".
- **Thiết bị quen**: điện thoại nhập PIN đúng một lần sẽ được nhớ; các lần sau tự kết nối, kể cả khi đổi PIN hay máy tính đổi IP. Xoá bằng nút "Quên tất cả thiết bị quen".
- **Chế độ Admin** (ô "Điều khiển được game"): cần cho game chạy quyền Admin như Honkai: Star Rail. Windows hỏi UAC một lần, sau đó Gachimi tự chạy quyền Admin qua Task Scheduler.
- **Chia sẻ**: trong Thư viện / Files / trình duyệt → Chia sẻ → Gachimi: gửi file, mở link, chép clipboard, gõ chữ, nhắn tin.
- **Bluetooth**: app Android → Chế độ Bluetooth → "Cho máy tính tìm thấy" → trên máy tính: Cài đặt → Bluetooth → Thêm thiết bị.
- Không có Wi-Fi: bật hotspot trên điện thoại, cho máy tính bắt vào → dùng chế độ Wi-Fi bình thường.

## Mã nguồn
- `desktop/` — app Windows (C# .NET 8, WinForms + Kestrel). Build: `dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o ../dist/windows`
- `android/` — app Android (Kotlin). Build: `gradlew assembleRelease`
- `public/index.html` — giao diện điều khiển (dùng chung cho app Android và trình duyệt)
- `server.js`, `helper.ps1`, `input.cs` — bản Node.js đầu tiên (không cần nữa)

> Tên nội bộ (package `com.phonelink.app`, namespace C#) vẫn giữ `phonelink` để bản cài cũ cập nhật đè được.

## Bảo mật
- Mọi lệnh cần PIN 6 số (đổi trong app Windows). Sai 8 lần → chặn 10 phút.
- Kết nối HTTP trong mạng LAN không mã hoá — chỉ dùng ở mạng tin cậy.
