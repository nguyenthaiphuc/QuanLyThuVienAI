# ĐẶC TẢ ENDPOINT & WEB API (API DOCUMENTATION)
## Hệ Thống Quản Lý Thư Viện Điện Tử Tích Hợp Chatbot AI

---

## 1. TỔNG QUAN KỸ THUẬT

- **Nền tảng:** ASP.NET Core 10.0 (MVC + Web API SSE), Entity Framework Core 10.0.
- **Địa chỉ phát triển mặc định (`launchSettings.json`):** `https://localhost:7035` và `http://localhost:5083`.
- **Cơ chế xác thực & bảo mật:**
  - **Cookie Identity:** `.AspNetCore.Identity.Application` (`HttpOnly`, `SameSite=Lax`, hết hạn trượt 24 giờ). `OnValidatePrincipal` tự động thu hồi phiên ngay lập tức nếu tài khoản bị khóa (`IsActive == false`).
  - **Chống CSRF:** Các action `POST` MVC/AJAX đều yêu cầu `[ValidateAntiForgeryToken]` (gửi qua field form `__RequestVerificationToken` hoặc header `RequestVerificationToken` cho JSON `fetch`).
  - **Tải PDF & Luồng đọc ký số (`DownloadTokenService`):** Sử dụng ASP.NET Core Data Protection với payload `{BookId}:{UserId}:{Nonce}:{ExpiresAtUnixMs}`, TTL 60 giây, giới hạn tối đa 20 lượt request byte-range trên mỗi `Nonce` trong 120 giây; trình đọc trực tuyến sử dụng thêm header `X-Reader-Stream-Token` (ngắn hạn, theo sách và người dùng).
  - **Rate Limiting (`ChatStreamLimiter` & `ChatTranscribeLimiter`):** Fixed window **20 yêu cầu / 1 phút** cho chat SSE và **12 yêu cầu / 1 phút** cho STT `/api/chat/transcribe`, phân vùng riêng theo `user:{UserId}` hoặc `ip:{RemoteIpAddress}`, trả về HTTP `429 Too Many Requests` khi vượt ngưỡng.

---

## 2. PHÂN HỆ XÁC THỰC & TÀI KHOẢN (`AccountController`)

| Phương thức | Route | Tham số / Body | Quyền hạn | Mô tả |
| :---: | :--- | :--- | :---: | :--- |
| `GET` | `/Account/Login` | Query: `returnUrl?` | Công khai | Hiển thị form đăng nhập |
| `POST` | `/Account/Login` | Form: `Email`, `Password`, `RememberMe`, `ReturnUrl?` | Công khai + CSRF | Đăng nhập, khóa tạm 5 phút sau 5 lần sai; chặn nếu `IsActive = false` |
| `GET` | `/Account/Register` | Query: `returnUrl?` | Công khai | Hiển thị form đăng ký thành viên |
| `POST` | `/Account/Register` | Form: `FullName`, `Email`, `Password`, `ConfirmPassword`, `ReturnUrl?` | Công khai + CSRF | Tạo tài khoản với Role mặc định `User` |
| `POST` | `/Account/Logout` | — | Công khai + CSRF | Đăng xuất và xóa cookie phiên |
| `GET` | `/Account/Profile` | — | `[Authorize]` | Xem hồ sơ cá nhân |
| `POST` | `/Account/Profile` | Form: `FullName` | `[Authorize]` + CSRF | Cập nhật họ tên |
| `GET` | `/Account/ChangePassword` | — | `[Authorize]` | Giao diện đổi mật khẩu |
| `POST` | `/Account/ChangePassword` | Form: `CurrentPassword`, `NewPassword`, `ConfirmPassword` | `[Authorize]` + CSRF | Đổi mật khẩu và làm mới phiên đăng nhập |
| `GET` | `/Account/AccessDenied` | — | Công khai | Trang thông báo từ chối truy cập |

---

## 3. PHÂN HỆ DANH MỤC, ĐỌC SÁCH, TẢI PDF & ĐÁNH GIÁ (`BooksController`)

| Phương thức | Route | Tham số / Body | Quyền hạn | Mô tả |
| :---: | :--- | :--- | :---: | :--- |
| `GET` | `/` | — | Công khai | Trang chủ (`HomeController.Index`): sách mới nhất, danh mục và thẻ nổi bật |
| `GET` | `/Home/Error` | Query: `statusCode?` | Công khai | Trang thông báo lỗi thân thiện (403, 404, 500) |
| `GET` | `/Books` | Query (`BookFilterRequest`): `Search`, `CategoryId`, `CategoryIds[]`, `AuthorIds[]`, `FromYear`, `ToYear`, `Publisher`, `Language`, `SortBy` (`relevance`/`newest`/`rating`/`year_desc`/`title_asc`), `Page`, `PageSize` (`6`/`12`/`24`), `ViewMode` (`grid`/`list`) | Công khai | Danh mục sách công khai (`PUBLISHED`), lọc đa tiêu chí và phân trang |
| `GET` | `/Books/Details/{id}` | Path: `id` (int) | Công khai* | Chi tiết sách, trạng thái yêu thích, trang đọc dở gần nhất, đánh giá (*sách `DRAFT` chỉ người tải lên/Admin xem được) |
| `GET` | `/Books/Read/{id}` | Path: `id`, Query: `page?` | `[Authorize]` | Giao diện trình đọc PDF.js (kèm Reflow `Aa`), nhúng `data-stream-token` cho luồng PDF |
| `GET` | `/Books/StreamPdf/{id}` | Path: `id`, Header `Range` & `X-Reader-Stream-Token` | `[Authorize]` | Stream inline byte-range (`206 Partial Content`); kiểm tra `X-Reader-Stream-Token`, trả header `no-store` khi `AllowDownload = false`, chuyển hướng `302` về `/Books/Read/{id}` nếu mở trực tiếp |
| `POST` | `/Books/RequestDownload/{id}` | Path: `id` | `[Authorize]` + CSRF | Kiểm tra `AllowDownload` bình đẳng (`isAdmin: false`) và cấp URL tải kèm token 60s; trả `404` nếu tắt tải |
| `GET` | `/Books/Download/{id}` | Path: `id`, Query: `token` | `[Authorize]` | Tải tệp PDF dưới dạng attachment (`200`); chuyển hướng `302` về `/Account/AccessDenied` nếu token không hợp lệ/hết hạn/vượt chunk; trả `404` nếu `AllowDownload = false` |
| `POST` | `/Books/SaveProgress` | JSON (`SaveProgressRequest`): `{ "bookId": int, "page": int, "isExplicit": bool }` | `[Authorize]` + CSRF | Lưu tiến độ trang đang đọc; trả `{ success: true, page }` |
| `POST` | `/Reviews/Save` | Form: `bookId`, `rating` (1..5), `comment?` (<= 2000 ký tự) | `[Authorize]` + CSRF | Tạo mới hoặc cập nhật đánh giá sách `PUBLISHED` |
| `POST` | `/Reviews/Delete` | Form: `reviewId`, `bookId?` | `[Authorize]` + CSRF | Xóa đánh giá của chính mình (`isAdmin: false`; kiểm duyệt của Admin nằm tại `/Admin/Books/DeleteReview`) |

---

## 4. TỦ SÁCH CÁ NHÂN, YÊU THÍCH & ĐỀ XUẤT SÁCH

### 4.1. Tủ sách cá nhân & Yêu thích (`BookshelfController`, `FavoritesController`)

| Phương thức | Route | Tham số / Body | Quyền hạn | Mô tả |
| :---: | :--- | :--- | :---: | :--- |
| `GET` | `/Bookshelf` *(aliases: `/Reading`, `/Favorites`)* | Query: `tab?` (`reading` \| `favorites` \| `requests`) | `[Authorize]` | Không gian tủ sách cá nhân thống nhất (đang đọc dở, yêu thích, đề xuất) |
| `GET` | `/Favorites/Index` | — | `[Authorize]` | Chuyển hướng sang `/Bookshelf?tab=favorites` |
| `POST` | `/Favorites/Toggle` | Form: `bookId`, `returnUrl?` | `[Authorize]` + CSRF | Thêm/bỏ sách yêu thích; trả JSON `{ success, isFavorite, message }` khi gọi AJAX/JSON |

### 4.2. Đề xuất sách mới (`BookRequestsController`)

| Phương thức | Route | Tham số / Body | Quyền hạn | Mô tả |
| :---: | :--- | :--- | :---: | :--- |
| `GET` | `/BookRequests` | — | `[Authorize]` | Xem danh sách đề xuất của người dùng hiện tại |
| `GET` | `/BookRequests/Create` | — | `[Authorize]` | Biểu mẫu gửi đề xuất sách kèm PDF |
| `POST` | `/BookRequests/Create` | Multipart Form (`CreateBookRequestViewModel`): `Title`, `AuthorName?`, `Note?`, `PdfFile` (`.pdf`, <= 50 MiB, header `%PDF-`) | `[Authorize]` + CSRF | Lưu đề xuất trạng thái `PENDING` và lưu PDF vào `Storage/requests/` |

---

## 5. TRỢ LÝ AI CHATBOT & TOOL CALLING (`/api/chat`)

### 5.1. `POST /api/chat/stream` (`ChatController.StreamChat`)
- **Giới hạn lưu lượng:** `[EnableRateLimiting("ChatStreamLimiter")]` (20 req/phút/User hoặc IP).
- **Request Body (`application/json`):**
  ```json
  {
    "messages": [
      { "role": "user", "text": "Thư viện có những cuốn sách nào về ASP.NET Core?" }
    ],
    "bookId": 5,
    "currentPage": 12
  }
  ```
  *(Hệ thống giữ tối đa 8 tin nhắn gần nhất, giới hạn 4.000 ký tự mỗi tin nhắn).*
- **Response (`text/event-stream`):**
  ```text
  data: {"text":"Hiện thư viện có...","isError":false}

  data: {"text":"\n\n⚠️ ...","isError":true}
  ```

### 5.2. `GET /api/chat/quick-replies` (`ChatController.GetQuickReplies`)
- Trả về JSON danh sách các nhóm gợi ý câu hỏi chuẩn từ nguồn duy nhất `ChatbotQuickReplies.Groups` (đồng bộ trực tiếp với Chatbot Widget).

### 5.3. `POST /api/chat/transcribe` (`ChatController.TranscribeAudio`)
- **Giới hạn lưu lượng:** `[EnableRateLimiting("ChatTranscribeLimiter")]` (12 req/phút/User hoặc IP), giới hạn multipart body 10 MB (mặc định audio <= 8 MB cấu hình qua `Gemini:MaxAudioBytes`).
- **Request (`multipart/form-data`):** `audio` (tệp âm thanh `audio/webm`, `audio/wav`, `audio/ogg`, `audio/mp4`, `audio/mpeg`), `bookId?`, `mimeType?`.
- **Response JSON:** `{ success, text, errorCode, message }` (`499` nếu client hủy; `503` nếu bảo trì hoặc chưa cấu hình `Gemini:ApiKey`).

### 5.4. `GET /api/chat/status` (`ChatController.GetChatStatus`)
- Trả về trạng thái vận hành Chatbot thời gian thực:
  ```json
  {
    "isEnabled": true,
    "isKillSwitchOn": false,
    "maintenanceMessage": null,
    "isAiConfigured": true,
    "isSpeechEnabled": true
  }
  ```

### 5.5. Danh sách 12 C# AI Tools (`LibraryAiTools`)
| Tên tool cho LLM | Phương thức C# | Nguồn dữ liệu & Kiểm soát |
| :--- | :--- | :--- |
| `get_library_statistics` | `GetLibraryStatisticsAsync` | Đếm chính xác từ SQL Server theo thể loại/tác giả/năm, phân bổ toàn thư viện |
| `search_books` | `SearchBooksAsync` | Tìm kiếm & sắp xếp sách `PUBLISHED` từ SQL Server; tôn trọng `AllowDownload` |
| `get_book_details` | `GetBookDetailsAsync` | Chi tiết sách `PUBLISHED` từ SQL Server theo `bookId` |
| `recommend_books` | `RecommendBooksAsync` | Tìm ngữ nghĩa Qdrant (`library_books_metadata_v2`) + đối soát `PUBLISHED` SQL (fallback SQL keyword nếu chưa sẵn sàng) |
| `search_pdf_content` | `SearchPdfContentAsync` | Full-text RAG trên Qdrant (`library_document_chunks_v2`); yêu cầu đã đăng nhập và `IsActive == true` |
| `get_user_account_info` | `GetUserAccountInfoAsync` | Thống kê sách đang đọc/yêu thích; yêu cầu `IsActive == true`, trả link `/Bookshelf?tab=...` |
| `get_current_reading_page_content` | `GetCurrentReadingPageContentAsync` | Truy vấn nội dung trang sách đang đọc từ Qdrant theo ngữ cảnh màn hình đọc hoặc lịch sử gần nhất |
| `get_book_reviews` | `GetBookReviewsAsync` | Lấy danh sách nhận xét và điểm sao của bạn đọc cho sách `PUBLISHED` theo `bookId` |
| `get_my_bookshelf` | `GetMyBookshelfAsync` | Liệt kê chi tiết sách đang đọc dở (số trang, link đọc tiếp) và sách yêu thích; yêu cầu `IsActive == true` |
| `get_my_book_requests` | `GetMyBookRequestsAsync` | Theo dõi tình trạng các đề xuất đóng góp sách (`Pending`/`Approved`/`Rejected`); yêu cầu `IsActive == true` |
| `get_catalog_taxonomies` | `GetCatalogTaxonomiesAsync` | Liệt kê Thể loại & Tác giả có sách `PUBLISHED` kèm số lượng và URL lọc |
| `get_book_pages_range` | `GetBookPagesRangeAsync` | Đọc liên tiếp tối đa 5 trang liền kề (`fromPage..toPage`) từ Qdrant; yêu cầu `IsActive == true` |

---

## 6. PHÂN HỆ QUẢN TRỊ (`/Admin/*`, Yêu cầu `[Authorize(Roles = "Admin")]`)

### 6.1. Tổng quan & Người dùng (`DashboardController`, `UsersController`)
| Phương thức | Route | Tham số / Body | Mô tả |
| :---: | :--- | :--- | :--- |
| `GET` | `/Admin/Dashboard` | — | Thống kê tổng quan (Published/Draft/Hidden, đề xuất chờ duyệt, người dùng) |
| `GET` | `/Admin/Users` | Query: `search?` | Tra cứu danh sách tài khoản và vai trò |
| `POST` | `/Admin/Users/ToggleStatus/{id}` | Path: `id` (+ CSRF) | Khóa/mở khóa tài khoản; cập nhật `SecurityStamp` để thu hồi phiên tức thì (chặn Admin tự khóa chính mình) |

### 6.2. Biên mục Sách, Thể loại & Tác giả (`BooksController`)
| Phương thức | Route | Tham số / Body | Mô tả |
| :---: | :--- | :--- | :--- |
| `GET` | `/Admin/Books` | Query: `search?`, `status?`, `page` | Danh sách quản trị sách có lọc và phân trang |
| `GET` / `POST` | `/Admin/Books/Create` | Multipart Form (`AdminBookFormViewModel`) + CSRF | Biên mục sách mới (nhiều thể loại/tác giả, kiểm tra `%PDF-`, xác nhận `RightsSource` nếu công bố ngay) |
| `GET` / `POST` | `/Admin/Books/Edit/{id}` | Multipart Form (`AdminBookFormViewModel`) + CSRF | Cập nhật thông tin/PDF/bìa, bảo vệ xung đột bằng `RowVersion` |
| `POST` | `/Admin/Books/Publish/{id}` | Path: `id` + CSRF | Công bố sách (`PUBLISHED`) và đẩy vào hàng đợi lập chỉ mục AI |
| `POST` | `/Admin/Books/Hide/{id}` | Path: `id` + CSRF | Xóa vector trên Qdrant và chuyển sách sang `HIDDEN` |
| `POST` | `/Admin/Books/Delete/{id}` | Path: `id` + CSRF | Xóa vector Qdrant, tệp PDF/bìa vật lý và bản ghi CSDL |
| `POST` | `/Admin/Books/DeleteReview` | Form: `reviewId`, `bookId` + CSRF | Kiểm duyệt xóa bình luận đánh giá của độc giả từ màn hình `/Admin/Books/Edit/{id}` |
| `GET` | `/Admin/Books/PreviewPdf/{id}` | Path: `id` | Xem trước tệp PDF (kể cả sách `DRAFT` / `HIDDEN`) |
| `GET` | `/Admin/Books/Taxonomy` | Query: `tab?` (`categories`\|`authors`), `editCategoryId?`, `editAuthorId?`, `q?` | Trang quản trị chuẩn hóa Thể loại & Tác giả trong quy trình biên mục |
| `POST` | `/Admin/Books/SaveCategory` | Form: `id?`, `name`, `description?`, `reuseIfExists?` + CSRF | Thêm/sửa thể loại (hỗ trợ cả Redirect MVC và JSON khi gọi AJAX từ TagPicker) |
| `POST` | `/Admin/Books/DeleteCategory` | Form/Route: `id` + CSRF | Xóa thể loại chưa gắn với sách nào (hỗ trợ cả MVC & JSON) |
| `POST` | `/Admin/Books/SaveAuthor` | Form: `id?`, `name`, `biography?`, `reuseIfExists?` + CSRF | Thêm/sửa tác giả (hỗ trợ cả MVC & JSON) |
| `POST` | `/Admin/Books/DeleteAuthor` | Form/Route: `id` + CSRF | Xóa tác giả chưa gắn với sách nào (hỗ trợ cả MVC & JSON) |

### 6.3. Xét duyệt Đề xuất Sách (`BookRequestsController`)
| Phương thức | Route | Tham số / Body | Mô tả |
| :---: | :--- | :--- | :--- |
| `GET` | `/Admin/BookRequests` | Query: `status?` | Danh sách đề xuất từ bạn đọc |
| `GET` | `/Admin/BookRequests/Details/{id}` | Path: `id` | Chi tiết đề xuất kèm chọn trước tác giả & thể loại |
| `GET` | `/Admin/BookRequests/PreviewPdf/{id}` | Path: `id` | Xem trước tệp PDF đính kèm trong `Storage/requests/` |
| `POST` | `/Admin/BookRequests/Review` | Form: `id`, `approve` (bool), `adminNote?`, `categoryIds?`, `categoryId?`, `authorIds?` + CSRF | Duyệt (transaction nguyên tử di chuyển PDF sang `Storage/books/` và tạo sách `DRAFT`) hoặc từ chối |

### 6.4. Trung tâm Vận hành Chatbot & Vector AI (`ChatbotController`)
| Phương thức | Route | Tham số / Body | Mô tả |
| :---: | :--- | :--- | :--- |
| `GET` | `/Admin/Chatbot` | — | Bảng điều khiển sức khỏe Qdrant, Ollama, Gemini, Tesseract và hàng đợi lập chỉ mục |
| `POST` | `/Admin/Chatbot/SyncIncremental` | + CSRF | Đối soát dọn vector mồ côi trên Qdrant và đưa các sách `PUBLISHED` mới/thay đổi vào hàng đợi |
| `POST` | `/Admin/Chatbot/SyncForceAll` | Form: `confirm` (bool) + CSRF | Đối soát Qdrant và nạp lại toàn bộ sách `PUBLISHED` vào hàng đợi |
| `POST` | `/Admin/Chatbot/SyncSingleBook` | Form: `bookId`, `returnUrl?` + CSRF | Đưa 1 cuốn sách `PUBLISHED` vào hàng đợi lập chỉ mục |
| `POST` | `/Admin/Chatbot/CancelPendingJobs` | Form: `cancelRunning` (bool) + CSRF | Hủy tác vụ đang chờ (và gửi tín hiệu dừng tác vụ đang chạy nếu chọn) |
| `POST` | `/Admin/Chatbot/ToggleKillSwitch` | Form: `isEnabled`, `maintenanceMessage?` + CSRF | Bật/tắt Kill Switch Chatbot lưu trong `Storage/chatbot_state.json` (hỗ trợ JSON và Redirect) |
| `POST` | `/Admin/Chatbot/TestAiConnections` | + CSRF | Đo độ trễ kết nối thực tế (ms) tới Gemini Chat, Qdrant Cloud và Ollama từ cấu hình cục bộ |
| `GET` | `/Admin/Chatbot/GetLiveStatusJson` | Query: `checkHealth` (bool) | Trả `ChatbotLiveStatusDto` JSON cho dashboard polling realtime |
