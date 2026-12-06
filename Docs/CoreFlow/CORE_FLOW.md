# 1. LUỒNG NGHIỆP VỤ CỐT LÕI (CORE FLOW)
## Frontend → Backend → Database & Cơ chế bảo đảm toàn vẹn, không crash

> Tài liệu này mô tả chi tiết các luồng nghiệp vụ chính chạy xuyên suốt từ **Giao diện (Razor Views + JS)** qua **Controller & Service Layer (ASP.NET Core 10)** xuống **Cơ sở dữ liệu (EF Core / SQL Server)** và **File Storage / AI Vector Queue**, đồng thời ghi nhận đầy đủ kết quả kiểm chứng thực tế trên codebase.

---

## 1. Kiến trúc xuyên suốt & Nguyên tắc chống crash

Toàn bộ luồng nghiệp vụ được tổ chức theo mô hình **Thin Controller → Service Layer (`ServiceResult`) → `ApplicationDbContext` + `FileStorageService`**:

```mermaid
flowchart LR
    FE["Frontend (Razor View / PDF.js / Fetch + CSRF)"] --> CTRL["Controller ([Authorize] / [ValidateAntiForgeryToken])"]
    CTRL --> SVC["Service Layer (BookReader / BookAdmin / BookRequest)"]
    SVC --> DB["SQL Server (ApplicationDbContext / EF Core)"]
    SVC --> DISK["FileStorageService (Storage ngoài wwwroot)"]
    SVC --> QUEUE["IndexingQueue (Channel -> Qdrant Cloud)"]
```

Các cơ chế bảo vệ chống crash và giữ nhất quán dữ liệu khi thao tác:
- **Kiểm soát đầu vào & lỗi hệ thống tập trung:** Các Controller đều kiểm tra `id <= 0` (`NotFound()`), `ModelState.IsValid`, trạng thái người dùng đang hoạt động (`user.IsActive`) và bọc thao tác ghi/đọc bằng `try/catch` trả về `TempData["ErrorMessage"]` hoặc JSON HTTP status phù hợp thay vì văng exception ra giao diện.
- **Chống ghi đè đồng thời:** Entity `Book` có cột `RowVersion` (`IsRowVersion()`), khi cập nhật đồng thời `BookAdminService.UpdateBookAsync` bắt `DbUpdateConcurrencyException` và báo tải lại trang an toàn.
- **Giao dịch nguyên tử & dọn rác file:** Khi duyệt đề xuất (`ApproveRequestAsync`), hệ thống dùng `BeginTransactionAsync()`; nếu lỗi CSDL xảy ra sau khi di chuyển file PDF, khối `catch` tự gọi `RollbackAsync()` và `TryRestoreMovedPdf(...)` để hoàn tác file về vị trí cũ. Tương tự, `CreateRequestAsync` và `CreateBookAsync` tự xóa PDF/ảnh bìa vừa lưu nếu ghi DB thất bại.
- **Ràng buộc toàn vẹn ở CSDL (`ApplicationDbContext`):**
  - `Category.Name` và `Author.Name` là **duy nhất (`IsUnique`)**, dùng `DeleteBehavior.Restrict` để chặn xóa thể loại/tác giả khi vẫn còn sách liên kết.
  - `Favorite` dùng khóa chính kép `(UserId, BookId)`.
  - `ReadingHistory` có unique index `(UserId, BookId)` bảo đảm mỗi bạn đọc chỉ có một bản ghi tiến độ cho mỗi cuốn sách.
  - `BookRequest.CreatedBookId` có `DeleteBehavior.SetNull` với filtered unique index `[CreatedBookId] IS NOT NULL`: nếu sách bị xóa, lịch sử đề xuất vẫn được giữ nguyên.

---

## 2. Chi tiết các luồng nghiệp vụ cốt lõi

### Luồng A — Khám phá, tìm kiếm đa tiêu chí & xem chi tiết sách (Guest / Độc giả)

1. **Frontend:**
   - Trang chủ ([Home/Index.cshtml](../../QuanLyThuVien/Views/Home/Index.cshtml)) hiển thị sách mới phát hành và lối tắt chủ đề.
   - Danh mục kho sách ([Books/Index.cshtml](../../QuanLyThuVien/Views/Books/Index.cshtml)) gửi `GET /Books` với `BookFilterRequest` (`Search`, `CategoryId`, `CategoryIds[]`, `AuthorIds[]`, `FromYear`, `ToYear`, `Publisher`, `Language`, `SortBy`, `Page`, `PageSize`, `ViewMode`).
   - Trang chi tiết ([Books/Details.cshtml](../../QuanLyThuVien/Views/Books/Details.cshtml)) gọi `GET /Books/Details/{id}`.
2. **Backend (`BooksController` → `BookReaderService`):**
   - `GetCatalogAsync` chỉ truy vấn sách có `Status == BookStatus.Published`.
   - `GetBookDetailsAsync` kiểm tra quyền hiển thị: sách `Published` xem công khai; sách `Draft` chỉ hiển thị cho `Admin` hoặc chính `UploadedById` (nếu không hợp lệ trả `null` → `404`).
3. **Database:** Truy vấn bảng `Books` kèm `BookCategories`/`Categories`, `BookAuthors`/`Authors`, `BookReviews`, và kiểm tra trạng thái `Favorites` + `ReadingHistories` của user hiện tại (nếu đã đăng nhập).

---

### Luồng B — Đọc PDF trực tuyến, lưu tiến độ & tải PDF có kiểm soát bản quyền (Độc giả)

```mermaid
flowchart TD
    R1["GET /Books/Read/{id} (View PDF.js)"] --> R2["GET /Books/StreamPdf/{id} (Header Range)"]
    R2 -->|"Sec-Fetch-Dest: document"| R1
    R2 -->|"Authorized + Active"| R3["206 Partial Content (Stream từ Storage/books)"]
    R1 -->|"Chuyển trang / Lưu trang"| SP["POST /Books/SaveProgress (JSON + CSRF)"]
    SP --> DB1["Upsert ReadingHistories (UserId, BookId, CurrentPage)"]
    R1 -->|"Yêu cầu tải (nếu AllowDownload=true)"| RD["POST /Books/RequestDownload/{id}"]
    RD --> TOK["DownloadTokenService cấp vé Data Protection TTL 60s"]
    TOK --> DL["GET /Books/Download/{id}?token=..."]
```

- **Chống mở URL PDF trực tiếp & bảo vệ luồng đọc (`X-Reader-Stream-Token`):** `BooksController.StreamPdf` yêu cầu mã luồng ngắn hạn `X-Reader-Stream-Token` hợp lệ, trả header `Cache-Control: no-store` khi `AllowDownload = false`, và chuyển hướng `302` về `/Books/Read/{id}` nếu `Sec-Fetch-Dest == "document"`. Trên UI sách chỉ đọc, `reader.js` và `reader.css` chặn phím tắt lưu/in và menu chuột phải, đồng thời cung cấp chế độ đọc văn bản *Reflow (`Aa`)* cho màn hình nhỏ.
- **Lưu tiến độ đọc (`SaveProgress`):** Chặn `BookId <= 0` hoặc `Page <= 0` (`400 Bad Request`), xác thực tài khoản đang hoạt động (`IsActive == true`), lưu/cập nhật vào `ReadingHistories` và đồng bộ lên Tủ sách cá nhân.
- **Tải tệp có ký số bình đẳng (`RequestDownload` & `Download`):** Kiểm tra `Book.AllowDownload` **bình đẳng cho mọi vai trò** (`isAdmin: false`); trả `404` nếu sách cấm tải; cấp token ký số Data Protection chứa `{BookId}:{UserId}:{Nonce}:{ExpiresAtUnixMs}` (hạn 60 giây, tối đa 20 chunk/120 giây trên mỗi `Nonce`). Token hết hạn/sai/vượt ngưỡng sẽ điều hướng sang `/Account/AccessDenied`.

---

### Luồng C — Tủ sách cá nhân, Yêu thích & Đánh giá sách (Độc giả)

1. **Tủ sách thống nhất (`BookshelfController`):**
   - Các route `GET /Bookshelf`, `/Reading`, `/Favorites` trỏ về cùng `BookshelfController.Index(tab)` (`reading` | `favorites` | `requests`), lấy dữ liệu từ `ReadingHistories`, `Favorites`, và `BookRequests` qua `IBookReaderService.GetPersonalShelfAsync`.
2. **Yêu thích (`FavoritesController.Toggle`):**
   - Yêu cầu `[Authorize]` + `[ValidateAntiForgeryToken]`, kiểm tra `user.IsActive`, xác nhận sách tồn tại và đang `Published`.
   - Thêm hoặc xóa bản ghi `Favorites` theo cặp `(UserId, BookId)`; hỗ trợ cả form redirect lẫn AJAX JSON (`{ success, isFavorite, message }`).
3. **Đánh giá sách (`BooksController.AddOrUpdateReview` & `DeleteReview` / Admin Moderation):**
   - `POST /Reviews/Save`: kiểm tra `bookId > 0`, `rating` trong khoảng `1..5`, `comment` không vượt quá `2000` ký tự; tạo mới hoặc cập nhật `BookReviews`.
   - `POST /Reviews/Delete`: trên trang công khai chỉ chủ sở hữu đánh giá được xóa (`isAdmin: false`); quyền kiểm duyệt xóa đánh giá của Admin nằm riêng tại `POST /Admin/Books/DeleteReview` trên `/Admin/Books/Edit/{id}`.

---

### Luồng D — Đề xuất sách mới & Xét duyệt xuất bản (Độc giả → Admin)

```mermaid
flowchart LR
    U["Độc giả: POST /BookRequests/Create"] --> V["ValidatePdf (.pdf, <= 50 MiB, header %PDF-)"]
    V --> S1["Lưu Storage/requests/{guid}.pdf"]
    S1 --> D1["Insert BookRequests (Status = Pending)"]
    D1 --> A1["Admin: GET /Admin/BookRequests/Details/{id} + PreviewPdf"]
    A1 -->|"Chấp thuận (Review approve=true)"| TX["EF Transaction: Move PDF -> Storage/books/ + Insert Book (Draft) + Set Approved"]
    A1 -->|"Từ chối (Review approve=false)"| REJ["Cập nhật BookRequests (Status = Rejected + AdminNote)"]
```

- **Phía Độc giả (`BookRequestsController` → `BookRequestService.CreateRequestAsync`):**
  - Kiểm tra chữ ký nhị phân `%PDF-`, phần mở rộng `.pdf`, dung lượng tối đa `50 MiB` (`FileStorageService.ValidatePdf`).
  - Lưu file bằng GUID ngẫu nhiên ngoài `wwwroot` (`Storage/requests/`), tạo bản ghi `BookRequests` ở trạng thái `Pending`.
- **Phía Admin (`Admin/BookRequestsController` → `ApproveRequestAsync` / `RejectRequestAsync`):**
  - Cho phép xem trước PDF trực tiếp qua `GET /Admin/BookRequests/PreviewPdf/{id}`.
  - Khi chấp thuận: bắt buộc chọn ít nhất 1 thể loại (`categoryIds`/`categoryId`), chống duyệt lại đề xuất đã xử lý (`Status != Pending`), di chuyển PDF sang `Storage/books/`, tạo `Book` trạng thái `Draft` với `UploadedById = request.UserId`, liên kết `CreatedBookId` và chuyển hướng Admin sang `/Admin/Books/Edit/{newBookId}` để hoàn tất thông tin bản quyền trước khi công bố.

---

### Luồng E — Quản trị kho sách, Biên mục Taxonomy & Đồng bộ AI Vector (Admin)

1. **Tạo & Sửa sách (`Admin/BooksController` → `BookAdminService`):**
   - Bắt buộc có ít nhất 1 thể loại và 1 tác giả (chọn có sẵn hoặc nhập nhanh `NewCategoryName` / `NewAuthorName`).
   - Kiểm soát bản quyền: khi tạo với `PublishNow = true` hoặc gọi `PublishBookAsync`, hệ thống bắt buộc có `RightsSource` và đã xác nhận bản quyền (`ConfirmRights` / `RightsConfirmedAt`).
2. **Quản lý Taxonomy (`/Admin/Books/Taxonomy`):**
   - Thêm/sửa/xóa `Categories` và `Authors` qua `SaveCategory`, `DeleteCategory`, `SaveAuthor`, `DeleteAuthor`. Nếu đối tượng đang gắn với sách, ràng buộc DB (`Restrict`) và kiểm tra nghiệp vụ sẽ từ chối xóa an toàn kèm thông báo lỗi.
3. **Vòng đời sách & Đồng bộ AI (`IndexingQueue` → `QdrantService`):**
   - `PublishBookAsync` / `UpdateBookAsync` (trạng thái `Published`): đưa `BookId` vào `IndexingQueue` (`Channel<int>`) để nền xử lý trích xuất text (`PdfPig` / `Tesseract` OCR) → tạo embedding Ollama `bge-m3` → upsert vào Qdrant Cloud.
   - `HideBookAsync` / `DeleteBookAsync`: gọi `_vectorStore.DeleteBookVectorsAsync(id)` để gỡ vector khỏi Qdrant, đồng thời `DeleteBookAsync` xóa file PDF & ảnh bìa trên đĩa trước khi xóa dòng trong `Books`.

---

### Luồng F — Xác thực, Khóa tài khoản & Trợ lý AI Chatbot (SSE + Kill Switch)

- **Tài khoản (`AccountController` & `Admin/UsersController`):**
  - `Register` luôn gán role mặc định `User`.
  - `Login` bật `lockoutOnFailure: true` (khóa tạm 5 phút sau 5 lần sai) và chặn đăng nhập nếu `IsActive == false`.
  - Admin khóa tài khoản (`POST /Admin/Users/ToggleStatus`): chặn Admin tự khóa chính mình; khi khóa (`IsActive = false`) lập tức gọi `UpdateSecurityStampAsync(user)` để thu hồi phiên cookie hiện hành ở mọi thiết bị.
- **Chatbot SSE, STT & Vận hành AI (`ChatController`, `DynamicGeminiChatClient`, `DynamicOllamaEmbeddingGenerator`):**
  - Toàn bộ khóa kết nối (`Gemini:ApiKey`, `Qdrant:Endpoint`, `Qdrant:ApiKey`) và thông số mô hình được nạp từ hệ thống cấu hình ASP.NET Core (`appsettings.Development.json` / `.NET User Secrets` / biến môi trường) thông qua `IOptionsMonitor` (`GeminiOptions`, `QdrantOptions`, `OllamaOptions`, `PdfIndexingOptions`), không cần khởi động lại ứng dụng khi cập nhật cấu hình cục bộ; trạng thái bảo trì `Kill Switch` được lưu cục bộ trong `Storage/chatbot_state.json`.
  - `POST /api/chat/transcribe` nhận audio thu từ micro qua `GeminiSpeechService` chuyển thành văn bản đưa về ô soạn tin để kiểm tra/chỉnh sửa (`ChatTranscribeLimiter` 12 req/phút).
  - `POST /api/chat/stream` kiểm tra Kill Switch, nạp System Prompt và 12 công cụ C# (`LibraryAiTools`), truyền phát SSE kèm liên kết nhảy trang (`ChatStreamLimiter` 20 req/phút).

---

## 3. Bộ kiểm thử đi kèm trong mã nguồn

| Hạng mục kiểm thử | Lệnh thực thi | Phạm vi chính |
| :--- | :--- | :--- |
| **xUnit Backend Tests** | `dotnet test` | 11 lớp kiểm thử đơn vị C# (`91` test cases trên EF Core InMemory) kiểm tra xác thực, khóa tạm 5 phút, bảo vệ tải tệp, 12 công cụ AI, đồng bộ Dashboard và Gemini STT |
| **Node.js Client Tests** | `node --test tests/*.test.cjs` | `31` test cases kiểm tra logic tìm kiếm không dấu, trình đọc PDF.js / Reflow, lưu tiến độ `saveProgress`, sanitize Markdown, giọng nói STT và DTO 12 công cụ AI |
| **Kịch bản đo RAG & AI** | `node tests/benchmark-rag-chatbot.mjs` | Kịch bản kiểm thử luồng SSE, đa câu hỏi, Kill Switch và STT trên máy chủ đang chạy |
