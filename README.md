# Kahoii K Design

Phần mềm điều khiển & giả lập RGB cho bàn phím cơ (viết bằng **Rust HID/WASAPI** + **C# WinForms**), hoạt động **100% trên RAM** — không ghi đè Flash hay can thiệp Firmware.

---

## Tính năng chính

- **Hỗ trợ đa giao thức phần cứng & An toàn tuyệt đối**:
  - Hỗ trợ **AULA S75 PRO** (`VID 0C45:800A` USB-C / `05AC:024F` 2.4GHz — giao thức Sonix 65-byte, tự động trả về đèn mặc định của hãng khi thoát app).
  - Hỗ trợ **BY Tech / SinoWealth** (`VID 258A` chuẩn `5A A5`) và **Compx 2.4GHz** (`3554:FA09` / `FA0A`).
  - Chỉ ghi RAM tạm thời (với hiệu chỉnh Gamma 2.0 cho màu sắc đậm chuẩn màn hình), **không ghi Flash/EEPROM** và không can thiệp Firmware.
  - Tự động chặn ghi phần cứng đối với bàn phím không hỗ trợ / Bluetooth (`UnsupportedMock`) và chặn xung đột khi phần mềm hãng đang chạy nền.
- **25 hiệu ứng động & tương tác thực**:
  - Wave, Breathing, Spectrum Cycle, Diagonal Neon Wave, Center Pulse, Twinkle, Raindrops, Scanner, Fire, Aurora, Police Strobe, Audio Spectrum Equalizer, **Snowfall** (xếp 5 lớp, click xóa từng lớp), **Reactive Ripple / Fade / Laser (Ngang, Dọc, Chữ thập)** theo thao tác gõ phím, Cyber Matrix, Heartbeat ECG, Ocean Tide, Plasma Nebula, Lightning Storm, Candy Carousel, Meteor Shower, Candlelight, DNA Helix.
  - Hiệu ứng mở app **K-A-H-O-I-I** kèm sóng hồng/xanh trước khi vào preset.
- **Audio Sync & YouTube Color Sync**:
  - Bắt âm thanh hệ thống qua **WASAPI Loopback** (Spectrum Equalizer 16 cột, VU Meter, Center Pulse, Beat Wave).
  - Đồng bộ màu theo ảnh bìa nhạc/video đang phát trên Windows (SMTC).
- **Tùy Chỉnh Từng Phím (4 Lớp ưu tiên)**:
  - Hỗ trợ 4 layout (`75% ANSI + Knob`, `65%`, `60%`, `TKL 80%`).
  - Mỗi lớp có màu, hiệu ứng riêng (`Static`, `Fade In/Out`, `Fade In`, `Fade Out`, `Blink`, `Heartbeat`, `Rainbow`, `Sparkle`, `Candle`), chuyển động riêng (`Tĩnh`, `Trái -> Phải`, `Phải -> Trái`, `Trên -> Dưới`, `Dưới -> Trên`, `Scanner`, `Ping-Pong`, `Raindrop`) và tốc độ riêng.
- **Tiện ích sử dụng**:
  - Tự động nhận diện bàn phím khi cắm dây, hoặc chạy **Giả Lập (Mock)** khi chưa có bàn phím.
  - Thu gọn xuống khay hệ thống (System Tray) khi bấm **Minimize (`_`)**; bấm **`X`** để đóng hẳn.
  - Chỉ chạy 1 cửa sổ duy nhất (mở lại sẽ đánh thức cửa sổ đang chạy).
  - Tự động lưu & khôi phục toàn bộ cài đặt tại `%AppData%\KahoiiKDesign\settings.ini`.

---

## Hướng dẫn sử dụng

1. **Tải & chạy**:
   - Tải file `KahoiiKDesign.exe` ở mục **Releases** và chạy trực tiếp (không cần cài đặt thêm).
2. **Kết nối bàn phím**:
   - Cắm dây **USB-C** (hoặc dongle **2.4GHz** `3554:FA09`), app sẽ tự động nhận diện khi mở.
   - Nếu đang dùng thử không cần bàn phím, bấm **Giả Lập (Mock)** và mở tab **Live Preview (Giả Lập)**.
   - Nếu bàn phím chưa nằm trong danh sách giao thức hỗ trợ (`VID 258A` chuẩn `5A A5`), app sẽ thông báo và tự chuyển sang chế độ giả lập an toàn. Bạn có thể bấm **Quét HID** để kiểm tra `VID/PID`.
3. **Tùy chỉnh hiệu ứng**:
   - **Tab Tùy Chỉnh**: Chọn `1 Màu` / `Gradient` / `Colorful` hoặc bật `Color Sync (YouTube)`, chọn hiệu ứng ở cột phải rồi bấm **Áp dụng / Chạy ngay**.
   - **Tab Tùy Chỉnh Từng Phím**: Chọn lớp (`Lớp 1..4`), chọn màu cọ & hiệu ứng cọ rồi click/kéo chuột lên phím để vẽ (chuột phải để xóa màu phím), sau đó bấm **Áp dụng / Chạy**.
   - **Hiệu ứng Snowfall**: Khi tuyết rơi xếp lớp trên phím, bạn có thể click vào từng phím trên Live Preview để gạt bớt từng lớp tuyết.
4. **Chạy nền**:
   - Vì app không ghi vào firmware, hãy bấm **Minimize (`_`)** để thu gọn xuống khay hệ thống (System Tray) khi muốn giữ hiệu ứng LED chạy liên tục. Double-click vào icon dưới khay để mở lại.

---

## Build từ source (Dành cho developer)

Yêu cầu: Rust (`stable-x86_64-pc-windows-gnu` + MinGW64) và MSBuild (.NET Framework 4.7.2).

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

File thực thi sau khi build nằm tại `winforms_ui\bin\Release\KahoiiKDesign.exe`.
