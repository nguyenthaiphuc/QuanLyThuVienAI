using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using QuanLyThuVien.Common;
using QuanLyThuVien.Models;
using QuanLyThuVien.Models.ViewModels;
using QuanLyThuVien.Services.Infrastructure;
using QuanLyThuVien.Services.Library;

namespace QuanLyThuVien.Controllers;

/// <summary>
/// Controller điều phối trải nghiệm khám phá, đọc sách trực tuyến và đánh giá của bạn đọc.
/// Tuân thủ chuẩn Thin Controller trong MVC: Chỉ xử lý HTTP request/response và ủy quyền nghiệp vụ cho IBookReaderService.
/// </summary>
public class BooksController : Controller
{
    private readonly IBookReaderService _readerService;
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly IDownloadTokenService _tokenService;
    private readonly ILogger<BooksController> _logger;

    public BooksController(
        IBookReaderService readerService,
        UserManager<ApplicationUser> userManager,
        IDownloadTokenService tokenService,
        ILogger<BooksController> logger)
    {
        _readerService = readerService;
        _userManager = userManager;
        _tokenService = tokenService;
        _logger = logger;
    }

    /// <summary>
    /// Danh mục sách công khai: Hỗ trợ tìm kiếm đa diện, lọc nâng cao, phân trang và sắp xếp.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> Index([FromQuery] BookFilterRequest filter)
    {
        try
        {
            var model = await _readerService.GetCatalogAsync(filter);
            return View(model);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi xảy ra khi tải danh mục sách.");
            TempData["ErrorMessage"] = "Không thể tải danh mục tài liệu lúc này do sự cố hệ thống. Vui lòng thử lại sau.";
            return View(new BookListViewModel());
        }
    }

    /// <summary>
    /// Endpoint AJAX trả về vùng kết quả danh mục và số lượng bộ lọc tức thì (không reload trang).
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> Results([FromQuery] BookFilterRequest filter)
    {
        try
        {
            var model = await _readerService.GetCatalogAsync(filter);
            return PartialView("_CatalogResults", model);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi xảy ra khi lọc danh mục sách.");
            return StatusCode(500);
        }
    }

    /// <summary>
    /// Xem chi tiết cuốn sách kèm trạng thái yêu thích và lịch sử đọc dở của người dùng.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> Details(int id)
    {
        if (id <= 0) return NotFound();

        try
        {
            var currentUserId = _userManager.GetUserId(User);

            var viewModel = await _readerService.GetBookDetailsAsync(id, currentUserId, isAdmin: false);
            if (viewModel == null) return NotFound();

            return View(viewModel);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi khi tải chi tiết sách #{BookId}.", id);
            return StatusCode(500);
        }
    }

    public const string ReaderStreamTokenHeader = "X-Reader-Stream-Token";

    /// <summary>
    /// Mở màn hình đọc PDF trực tuyến: Yêu cầu tài khoản đang hoạt động.
    /// </summary>
    [Authorize]
    [HttpGet]
    public async Task<IActionResult> Read(int id, int? page = null)
    {
        if (id <= 0) return NotFound();

        try
        {
            var user = await GetActiveUserAsync();
            if (user == null) return Forbid();

            var model = await _readerService.GetReaderModelAsync(id, page, user.Id, isAdmin: false);
            if (model == null) return NotFound();

            model.PdfStreamToken = _tokenService.GenerateReaderStreamToken(id, user.Id, TimeSpan.FromHours(2));
            return View(model);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi khi mở giao diện đọc sách #{BookId}.", id);
            return StatusCode(500);
        }
    }

    /// <summary>
    /// Stream nội dung PDF dưới dạng inline byte-range cho trình đọc nhúng.
    /// Yêu cầu vé stream phiên đọc và chặn mở trực tiếp/nhúng khung để bảo vệ tài liệu chỉ đọc trực tuyến.
    /// </summary>
    [Authorize]
    [HttpGet]
    public async Task<IActionResult> StreamPdf(int id)
    {
        if (id <= 0) return NotFound();

        var secFetchDest = Request.Headers["Sec-Fetch-Dest"].ToString();
        if (string.Equals(secFetchDest, "document", StringComparison.OrdinalIgnoreCase))
        {
            return RedirectToAction("Read", new { id });
        }

        if (string.Equals(secFetchDest, "iframe", StringComparison.OrdinalIgnoreCase)
            || string.Equals(secFetchDest, "embed", StringComparison.OrdinalIgnoreCase)
            || string.Equals(secFetchDest, "object", StringComparison.OrdinalIgnoreCase)
            || string.Equals(secFetchDest, "frame", StringComparison.OrdinalIgnoreCase)
            || string.Equals(secFetchDest, "fencedframe", StringComparison.OrdinalIgnoreCase))
        {
            return StatusCode(StatusCodes.Status403Forbidden);
        }

        try
        {
            var user = await GetActiveUserAsync();
            if (user == null) return Forbid();

            var streamToken = Request.Headers[ReaderStreamTokenHeader].ToString();
            if (!_tokenService.ValidateReaderStreamToken(id, user.Id, streamToken))
            {
                _logger.LogWarning("Từ chối stream PDF sách #{BookId} cho người dùng {UserId}: Thiếu hoặc sai vé stream trình đọc.", id, user.Id);
                return StatusCode(StatusCodes.Status403Forbidden);
            }

            var canDownload = await _readerService.CanDownloadBookAsync(id, isAdmin: false, user.Id);
            var result = await _readerService.GetPdfStreamAsync(id, isAdmin: false, user.Id);
            if (!result.Success || result.Data == null)
            {
                return NotFound(result.ErrorMessage ?? "Không tìm thấy tệp tài liệu.");
            }

            Response.Headers["X-Content-Type-Options"] = "nosniff";
            Response.Headers["Content-Disposition"] = "inline";
            if (!canDownload)
            {
                Response.Headers["Cache-Control"] = "no-store, no-cache, must-revalidate";
                Response.Headers["Pragma"] = "no-cache";
                Response.Headers["X-Robots-Tag"] = "noindex, nofollow";
            }

            return File(result.Data, "application/pdf", enableRangeProcessing: true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi khi stream file PDF của sách #{BookId}.", id);
            return StatusCode(500);
        }
    }

    /// <summary>
    /// Cấp vé tải ký số tạm thời (One-Time Signed Token có thời hạn 60 giây) cho người dùng hợp lệ.
    /// Chống tấn công duyệt số ID (IDOR) và ngăn chặn cào dữ liệu tự động.
    /// </summary>
    [Authorize]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RequestDownload(int id)
    {
        if (id <= 0) return NotFound();

        try
        {
            var user = await GetActiveUserAsync();
            if (user == null) return Forbid();

            var canDownload = await _readerService.CanDownloadBookAsync(id, isAdmin: false, user.Id);
            if (!canDownload)
            {
                return NotFound("Không tìm thấy tệp tài liệu hoặc sách chưa được xuất bản.");
            }

            var token = _tokenService.GenerateDownloadToken(id, user.Id, TimeSpan.FromSeconds(60));
            var downloadUrl = Url.Action("Download", "Books", new { id, token })!;

            if (Request.IsAjaxOrJsonRequest())
            {
                return Json(new { success = true, downloadUrl });
            }

            return Redirect(downloadUrl);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi khi yêu cầu vé tải sách #{BookId}.", id);
            if (Request.IsAjaxOrJsonRequest())
            {
                return StatusCode(500, new { success = false, message = "Không thể tạo vé tải lúc này do sự cố hệ thống." });
            }
            TempData["ErrorMessage"] = "Không thể xử lý yêu cầu tải sách lúc này do lỗi hệ thống.";
            return RedirectToAction(nameof(Details), new { id });
        }
    }

    /// <summary>
    /// Tải tệp PDF về máy dưới dạng attachment với tên sách an toàn.
    /// Yêu cầu bắt buộc Token ký số hợp lệ và còn hạn trong 60 giây (chống IDOR).
    /// </summary>
    [Authorize]
    [HttpGet]
    public async Task<IActionResult> Download(int id, [FromQuery] string? token)
    {
        if (id <= 0) return NotFound();

        try
        {
            var user = await GetActiveUserAsync();
            if (user == null) return Forbid();

            if (string.IsNullOrWhiteSpace(token))
            {
                return RedirectToAction("Details", new { id });
            }

            if (!_tokenService.ValidateAndConsumeToken(id, user.Id, token))
            {
                return Forbid();
            }

            var result = await _readerService.GetDownloadStreamAsync(id, isAdmin: false, user.Id);
            if (!result.Success)
            {
                return NotFound(result.ErrorMessage ?? "Không tìm thấy tệp tài liệu.");
            }

            return File(result.Data.Stream, "application/pdf", result.Data.SafeFileName, enableRangeProcessing: true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi xảy ra trong quá trình tải tệp sách #{BookId}.", id);
            TempData["ErrorMessage"] = "Không thể tải tệp lúc này do lỗi hệ thống.";
            return RedirectToAction(nameof(Details), new { id });
        }
    }

    /// <summary>
    /// Lưu tiến độ đọc sách an toàn theo session người dùng.
    /// </summary>
    [Authorize]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveProgress([FromBody] SaveProgressRequest? request)
    {
        if (request == null || request.BookId <= 0 || request.Page <= 0)
        {
            return BadRequest(new { success = false, message = "Dữ liệu tiến độ đọc không hợp lệ." });
        }

        try
        {
            var user = await GetActiveUserAsync();
            if (user == null) return Forbid();

            var result = await _readerService.SaveReadingProgressAsync(request.BookId, user.Id, request.Page, request.IsExplicit, isAdmin: false);
            if (!result.Success)
            {
                return BadRequest(new { success = false, message = result.ErrorMessage });
            }

            return Ok(new { success = true, page = result.Data });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi khi lưu tiến độ đọc sách #{BookId}.", request.BookId);
            return StatusCode(500, new { success = false, message = "Không thể lưu tiến độ lúc này do sự cố hệ thống." });
        }
    }

    /// <summary>
    /// Gửi hoặc cập nhật đánh giá & nhận xét cho cuốn sách.
    /// </summary>
    [HttpPost("Reviews/Save")]
    [Authorize]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AddOrUpdateReview(int bookId, int rating, string? comment)
    {
        if (bookId <= 0 || rating < 1 || rating > 5 || (!string.IsNullOrWhiteSpace(comment) && comment.Length > 2000))
        {
            TempData["ErrorMessage"] = "Dữ liệu đánh giá không hợp lệ. Vui lòng kiểm tra lại điểm sao và độ dài nhận xét.";
            return RedirectToAction(nameof(Details), new { id = bookId });
        }

        try
        {
            var user = await GetActiveUserAsync();
            if (user == null) return Challenge();

            var result = await _readerService.AddOrUpdateReviewAsync(bookId, user.Id, rating, comment);

            if (result.Success)
            {
                TempData["SuccessMessage"] = result.Message;
            }
            else
            {
                TempData["ErrorMessage"] = result.ErrorMessage;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi khi lưu đánh giá cho sách #{BookId}.", bookId);
            TempData["ErrorMessage"] = "Không thể lưu đánh giá lúc này do lỗi hệ thống. Vui lòng thử lại sau.";
        }

        return RedirectToAction(nameof(Details), new { id = bookId });
    }

    /// <summary>
    /// Xóa đánh giá của chính mình trên trang chi tiết sách.
    /// </summary>
    [HttpPost("Reviews/Delete")]
    [Authorize]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteReview(int reviewId, int? bookId = null)
    {
        if (reviewId <= 0)
        {
            TempData["ErrorMessage"] = "Mã đánh giá không hợp lệ.";
            return RedirectToAction(nameof(Index));
        }

        try
        {
            var user = await GetActiveUserAsync();
            if (user == null) return Challenge();

            var result = await _readerService.DeleteReviewAsync(reviewId, user.Id, isAdmin: false);

            if (result.Success)
            {
                TempData["SuccessMessage"] = result.Message;
                if (!bookId.HasValue) bookId = result.Data;
            }
            else
            {
                TempData["ErrorMessage"] = result.ErrorMessage;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi khi xóa đánh giá ID {ReviewId}.", reviewId);
            TempData["ErrorMessage"] = "Không thể xóa đánh giá lúc này do sự cố hệ thống.";
        }

        var targetBookId = bookId ?? 0;
        if (targetBookId > 0)
        {
            return RedirectToAction(nameof(Details), new { id = targetBookId });
        }

        return RedirectToAction(nameof(Index));
    }

    private async Task<ApplicationUser?> GetActiveUserAsync()
    {
        var user = await _userManager.GetUserAsync(User);
        return (user != null && user.IsActive) ? user : null;
    }
}
