# HỆ THỐNG QUẢN LÝ THƯ VIỆN ĐIỆN TỬ TÍCH HỢP CHATBOT AI
## Electronic Library Management System with AI Assistant

> **Nền tảng:** ASP.NET Core 10.0 (MVC + Web API SSE) & Entity Framework Core 10.0  
> **Hạ tầng AI:** Google Gemini (Chat, Tool Calling & Speech-to-Text) + Qdrant Cloud (Vector DB) + Ollama Local (`bge-m3` 1024D) + Tesseract OCR 5.2 (`vie+eng`) + Mozilla PDF.js

---

## HƯỚNG DẪN SETUP & CHẠY DỰ ÁN (TỪNG BƯỚC)

### Bước 1: Chuẩn bị môi trường (bắt buộc)
Cài đặt đầy đủ các thành phần sau trên máy:
1. **.NET 10.0 SDK** *(build, chạy web và chạy unit test)*.
2. **SQL Server** *(SQL Server Express `.\SQLEXPRESS` hoặc LocalDB)*.
3. **Ollama + mô hình `bge-m3`** *(sinh vector 1024D cục bộ cho tìm kiếm ngữ nghĩa & Full-text RAG)*:
   - Tải và cài đặt Ollama từ https://ollama.com/download (hoặc chạy `winget install Ollama.Ollama`).
   - Mở PowerShell / Terminal, tải mô hình embedding `bge-m3`:
     ```powershell
     ollama pull bge-m3
     ```
   - Đảm bảo dịch vụ Ollama đang chạy tại `http://127.0.0.1:11434` (kiểm tra nhanh bằng lệnh `ollama list`).
4. **Node.js v18+ (LTS)** *(chạy bộ test client-side `node --test`)*:
   - Tải và cài đặt bản LTS từ https://nodejs.org (hoặc chạy `winget install OpenJS.NodeJS.LTS`).
   - Kiểm tra lại bằng lệnh `node -v`.

---

### Bước 2: Tạo file cấu hình `appsettings.Development.json`
Mã nguồn không lưu mật khẩu hay API key cứng. Hãy tạo file mới tại:
`QuanLyThuVien/appsettings.Development.json` (tham khảo mẫu từ [QuanLyThuVien/appsettings.example.json](QuanLyThuVien/appsettings.example.json)).

Kiểm tra và điền các mục sau:
1. **Chuỗi kết nối SQL Server** (`ConnectionStrings:DefaultConnection`):
   - Mặc định trong [QuanLyThuVien/appsettings.json](QuanLyThuVien/appsettings.json) sử dụng `Server=.\SQLEXPRESS;Database=QuanLyThuVienDb2;...`. Nếu máy dùng instance khác (như `(localdb)\mssqllocaldb` hoặc `localhost`), hãy chỉnh lại cho khớp.
2. **Mật khẩu tài khoản mẫu** *(bắt buộc điền `Password` để hệ thống tự tạo tài khoản khi khởi chạy lần đầu)*:
   - `AdminAccount:Email` (`admin@thuvien.local`) & `AdminAccount:Password` (ví dụ mẫu: `Admin@123456`)
   - `DemoAccount:Email` (`user@thuvien.local`) & `DemoAccount:Password` (ví dụ mẫu: `User@123456`)
3. **Khóa AI** *(cần thiết nếu test Chatbot AI, Speech-to-Text & Qdrant)*:
   - `Gemini:ApiKey`
   - `Qdrant:Endpoint` và `Qdrant:ApiKey`

---

### Bước 3: Khởi chạy ứng dụng
Mở PowerShell / Terminal tại thư mục gốc `QuanLyThuVienAI` và chạy:

```powershell
dotnet run --project QuanLyThuVien
```

- **Ở lần chạy đầu tiên**, `DbInitializer.SeedAsync` sẽ **tự động chạy EF Core Migrations**, tạo database `QuanLyThuVienDb2`, tạo sẵn tài khoản Admin/User đã cấu hình ở Bước 2 và nạp **7 tài liệu PDF mẫu** từ `QuanLyThuVien/Storage/books/`.

---

### Bước 4: Truy cập và kiểm thử trên trình duyệt
Mở trình duyệt tại một trong hai địa chỉ (cấu hình trong [launchSettings.json](QuanLyThuVien/Properties/launchSettings.json)):
- **HTTPS:** `https://localhost:7035`
- **HTTP:** `http://localhost:5083`

Các vai trò có thể đăng nhập để kiểm tra:
- **Admin** (`admin@thuvien.local` / `Admin@123456` — hoặc mật khẩu đã cấu hình ở Bước 2): Quản trị kho sách, biên mục thể loại/tác giả, duyệt đề xuất, kiểm duyệt đánh giá (`/Admin/Books/Edit`), quản lý người dùng, cấu hình/giám sát AI & Vector RAG và bật/tắt `Kill Switch` tại `/Admin/Chatbot`.
- **Bạn đọc** (`user@thuvien.local` / `User@123456` — hoặc mật khẩu đã cấu hình ở Bước 2): Đọc sách trực tuyến (PDF.js), lưu tiến độ đọc, quản lý tủ sách cá nhân (`/Bookshelf`), đánh giá/bình luận, gửi đề xuất sách mới, hỏi đáp AI theo nội dung PDF và nhập giọng nói STT.
- **Khách vãng lai** *(không cần đăng nhập)*: Duyệt danh mục, tìm kiếm/lọc đa tiêu chí, xem chi tiết sách, hỏi đáp AI mức danh mục & thống kê.

---

### Bước 5: Chạy bộ kiểm thử tự động
Tại thư mục gốc `QuanLyThuVienAI`:

```powershell
# Backend (.NET xUnit: 91 tests)
dotnet test

# Client-side (Node.js test runner: 31 tests)
node --test tests/*.test.cjs
```

---

## TÍNH NĂNG CỐT LÕI

- **Danh mục & Đọc trực tuyến PDF.js:** Tìm kiếm đa tiêu chí (thể loại, tác giả, năm xuất bản, nhà xuất bản, ngôn ngữ, sắp xếp), đọc trực tuyến trên trình duyệt bằng Mozilla PDF.js ES6 module kèm chế độ đọc Reflow trên mobile và đồng bộ tiến độ đọc theo thời gian thực.
- **Tủ sách cá nhân thống nhất (`/Bookshelf`):** Gom sách đang đọc dở, sách yêu thích và đề xuất đóng góp vào một không gian thống nhất (`/Reading` và `/Favorites` là route chuyển hướng tương thích).
- **Kiểm soát bản quyền & tải PDF (`DRM` + `AllowDownload`):** Tệp PDF cô lập ngoài `wwwroot` (`Storage/books/`, `Storage/requests/`), kiểm tra chữ ký nhị phân `%PDF-`, áp dụng bình đẳng quy tắc `AllowDownload` cho mọi vai trò trên trang công khai, cấp vé tải/luồng đọc ký số Data Protection (`DownloadToken` & `X-Reader-Stream-Token`) chống IDOR.
- **Biên mục hợp nhất & Quản trị AI:** Chọn nhiều thể loại/tác giả, kiểm duyệt đánh giá tại `/Admin/Books/Edit`, và vận hành tập trung Chatbot/Vector/Kill Switch tại `/Admin/Chatbot`.
- **Trợ lý AI, Speech-to-Text & Full-text RAG + OCR:** Giao tiếp SSE thời gian thực (`/api/chat/stream`), nhập giọng nói tiếng Việt qua Gemini STT (`/api/chat/transcribe`), bảo vệ bằng Rate Limiter phân vùng theo User/IP, tích hợp **12 công cụ tra cứu SQL/Qdrant** (`LibraryAiTools`), trích xuất PDF `PdfPig` kết hợp Tesseract OCR tự động và hàng đợi nền `Channel<int>` đối soát 2 chiều với Qdrant Cloud.

---

## TÀI LIỆU & CẤU TRÚC THƯ MỤC

- Luồng nghiệp vụ cốt lõi (Core Flow): [Docs/CoreFlow/CORE_FLOW.md](Docs/CoreFlow/CORE_FLOW.md)
- Đặc tả Endpoint & Web API chi tiết: [Docs/Api/API_DOCUMENTATION.md](Docs/Api/API_DOCUMENTATION.md)

```text
QuanLyThuVienAI/
├── Docs/
│   ├── Api/
│   │   └── API_DOCUMENTATION.md      # Đặc tả MVC Routes, JSON/SSE API & AI Tools
│   └── CoreFlow/
│       └── CORE_FLOW.md              # Đặc tả luồng nghiệp vụ Frontend -> Backend -> DB
├── QuanLyThuVien/
│   ├── Areas/Admin/                  # Phân hệ quản trị (Controllers & Views Admin)
│   ├── Common/                       # Tiện ích dùng chung (ServiceResult, HttpRequestExtensions)
│   ├── Controllers/                  # Controllers công khai & API Chatbot SSE
│   ├── Data/                         # ApplicationDbContext & DbInitializer
│   ├── Migrations/                   # Lịch sử EF Core Migrations
│   ├── Models/
│   │   ├── Entities/                 # Entity CSDL (Book, Author, Category, BookRequest...)
│   │   ├── Options/                  # Strongly-typed configuration options
│   │   └── ViewModels/               # ViewModels & DTOs cho MVC/Admin
│   ├── Services/
│   │   ├── Ai/                       # Chatbot, Prompt, QuickReplies, AI Tools, Qdrant, OCR, Queue
│   │   ├── Infrastructure/           # FileStorageService, DownloadTokenService
│   │   └── Library/                  # BookAdminService, BookReaderService, BookRequestService
│   ├── Storage/                      # Lưu trữ PDF nguồn mở/luật mẫu, tessdata OCR, runtime state
│   ├── ViewComponents/               # ChatbotWidgetViewComponent
│   ├── Views/                        # Razor Views công khai & thành phần dùng chung
│   └── wwwroot/                      # Static assets (CSS, JS, thư viện vendor)
├── QuanLyThuVien.Tests/              # Bộ kiểm thử Backend C# (xUnit)
├── tests/                            # Bộ kiểm thử Client-side JS (Node.js)
├── QuanLyThuVien.sln
└── README.md
```
