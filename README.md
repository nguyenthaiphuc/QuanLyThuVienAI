# HỆ THỐNG QUẢN LÝ THƯ VIỆN ĐIỆN TỬ TÍCH HỢP CHATBOT AI
## Electronic Library Management System with AI Assistant

> **Nền tảng:** ASP.NET Core 10.0 (MVC + Web API SSE) & Entity Framework Core 10.0  
> **Hạ tầng AI:** Google Gemini (Hội thoại, Tool Calling & Speech-to-Text) + Qdrant Cloud (Vector DB) + Ollama Local (`bge-m3` 1024D) + Tesseract OCR 5.2 (`vie+eng`) + Mozilla PDF.js

---

## 1. YÊU CẦU MÔI TRƯỜNG

| Thành phần | Yêu cầu | Ghi chú |
| :--- | :--- | :--- |
| **.NET SDK** | **.NET 10.0 SDK** | Build và chạy ứng dụng Web + xUnit tests |
| **Cơ sở dữ liệu** | SQL Server / SQLEXPRESS / LocalDB | Tự động tạo schema & dữ liệu mẫu qua EF Core Migrations |
| **Ollama *(Tùy chọn)*** | Model `bge-m3` (`http://127.0.0.1:11434`) | Sinh vector cục bộ phục vụ tìm kiếm ngữ nghĩa & Full-text RAG |
| **Node.js *(Tùy chọn)*** | Node.js v18+ | Chạy bộ test client-side (`node --test`) |

---

## 2. CẤU HÌNH & KHỞI CHẠY

1. Không commit khóa bí mật (`Gemini:ApiKey`, `Qdrant:ApiKey`, mật khẩu) vào kho mã nguồn. Tham khảo [QuanLyThuVien/appsettings.example.json](QuanLyThuVien/appsettings.example.json) để thiết lập `ConnectionStrings`, `AdminAccount`, `DemoAccount`, `Gemini:ApiKey`, `Qdrant:Endpoint` và `Qdrant:ApiKey` qua `QuanLyThuVien/appsettings.Development.json` *(đã đưa vào `.gitignore`)*, `.NET User Secrets` hoặc biến môi trường.
2. Sau khi đăng nhập Admin tại `/Admin/Chatbot`, quản trị viên có thể giám sát sức khỏe dịch vụ AI (Qdrant Cloud, Ollama `bge-m3`, Gemini Chat/STT, Tesseract OCR), kiểm tra độ trễ kết nối thực tế, điều phối hàng đợi lập chỉ mục Vector và bật/tắt công tắc bảo trì Chatbot (`Kill Switch`).
3. Chạy ứng dụng từ thư mục gốc solution — ở lần khởi động đầu tiên, `DbInitializer.SeedAsync` tự động chạy EF Core Migrations, tạo vai trò, tài khoản được cấu hình, danh mục thể loại/tác giả và nạp sẵn **7 tài liệu nguồn mở & văn bản pháp luật công khai** khớp với tệp PDF trong `Storage/books/` *(bao gồm tài liệu kỹ thuật Microsoft MIT/Open Documentation, Pro Git CC BY-NC-SA 3.0 và văn bản pháp luật Việt Nam kèm 1 bản quét kiểm thử OCR)*:

```powershell
dotnet run --project QuanLyThuVien
```

4. Truy cập trên trình duyệt theo cấu hình mặc định trong [launchSettings.json](QuanLyThuVien/Properties/launchSettings.json):
   - HTTPS: `https://localhost:7035`
   - HTTP: `http://localhost:5083`

---

## 3. TÀI KHOẢN KHI KHỞI TẠO CSDL TRỐNG

Tài khoản mẫu chỉ được `DbInitializer` khởi tạo khi được khai báo qua `AdminAccount` / `DemoAccount` trong `appsettings.Development.json`, User Secrets hoặc biến môi trường (không hardcode mật khẩu trong mã nguồn):

| Vai trò | Cấu hình nguồn | Quyền hạn chính |
| :--- | :--- | :--- |
| **Admin** | `AdminAccount:Email` / `AdminAccount:Password` | Quản trị kho sách, biên mục thể loại/tác giả, duyệt đề xuất, kiểm duyệt đánh giá (`/Admin/Books/Edit`), quản lý người dùng, cấu hình AI Key & Vector RAG (`/Admin/Chatbot`). Trên các trang công khai (`/Books`), Admin có quyền ngang bằng độc giả thường. |
| **User** | `DemoAccount:Email` / `DemoAccount:Password` | Đọc sách trực tuyến, lưu tiến độ trang, tủ sách cá nhân, đánh giá/bình luận, gửi đề xuất sách mới, hỏi đáp PDF Deep RAG & nhập liệu giọng nói STT |
| **Guest** | *(Chưa đăng nhập)* | Duyệt danh mục, tìm kiếm/lọc đa tiêu chí, xem chi tiết sách, hỏi đáp AI mức danh mục & thống kê |

---

## 4. TÍNH NĂNG CỐT LÕI

- **Danh mục & Đọc trực tuyến PDF.js:** Tìm kiếm đa tiêu chí (thể loại, tác giả, năm xuất bản, nhà xuất bản, ngôn ngữ, sắp xếp), đọc trực tuyến trên trình duyệt bằng Mozilla PDF.js ES6 module kèm chế độ đọc Reflow trên mobile và đồng bộ tiến độ đọc theo thời gian thực.
- **Tủ sách cá nhân thống nhất (`/Bookshelf`):** Gom trải nghiệm sách đang đọc dở, sách yêu thích và đề xuất đóng góp vào một không gian thống nhất (`/Reading` và `/Favorites` là route chuyển hướng tương thích).
- **Kiểm soát bản quyền & tải PDF (`DRM` + `AllowDownload`):** Tệp PDF cô lập hoàn toàn ngoài `wwwroot` (`Storage/books/`, `Storage/requests/`), kiểm tra chữ ký nhị phân `%PDF-`, áp dụng bình đẳng quy tắc `AllowDownload` cho mọi vai trò trên trang công khai, cấp vé tải/luồng đọc ký số Data Protection (`DownloadToken` & `X-Reader-Stream-Token`) chống IDOR và cào dữ liệu.
- **Biên mục hợp nhất & Quản trị AI:** Cho phép chọn nhiều thể loại/tác giả, quản trị kiểm duyệt đánh giá tại `/Admin/Books/Edit`, và vận hành tập trung Chatbot/Vector/Kill Switch tại `/Admin/Chatbot`.
- **Trợ lý AI, Speech-to-Text & Full-text RAG + OCR:** Giao tiếp SSE thời gian thực (`/api/chat/stream`), nhập giọng nói tiếng Việt qua Gemini STT (`/api/chat/transcribe`), bảo vệ bằng Rate Limiter phân vùng theo User/IP, tích hợp **12 công cụ tra cứu SQL/Qdrant** (`LibraryAiTools`), trích xuất PDF `PdfPig` kết hợp Tesseract OCR tự động và hàng đợi nền `Channel<int>` đối soát 2 chiều với Qdrant Cloud.

---

## 5. KIỂM THỬ TỰ ĐỘNG

```powershell
# Backend (.NET xUnit: 91 tests)
dotnet test

# Client-side (Node.js test runner: 31 tests)
node --test tests/*.test.cjs
```

---

## 6. TÀI LIỆU & CẤU TRÚC THƯ MỤC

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
