using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using QuanLyThuVien.Services.Library;

namespace QuanLyThuVien.Areas.Admin.Controllers;

/// <summary>
/// Controller xét duyệt đề xuất tài liệu sách từ độc giả dành cho Quản trị viên.
/// Tuân thủ chuẩn Thin Controller: Ủy quyền toàn bộ nghiệp vụ cho IBookRequestService.
/// </summary>
[Area("Admin")]
[Authorize(Roles = "Admin")]
public class BookRequestsController : Controller
{
    private readonly IBookRequestService _requestService;
    private readonly ILogger<BookRequestsController> _logger;

    public BookRequestsController(
        IBookRequestService requestService,
        ILogger<BookRequestsController> logger)
    {
        _requestService = requestService;
        _logger = logger;
    }

    /// <summary>
    /// Danh sách toàn bộ đề xuất của người dùng, lọc theo trạng thái.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> Index(string? status)
    {
        try
        {
            var requests = await _requestService.GetAdminRequestsAsync(status);
            ViewBag.Status = status;
            return View(requests);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi xảy ra khi tải danh sách đề xuất của quản trị viên.");
            TempData["ErrorMessage"] = "Không thể nạp danh sách đề xuất lúc này do sự cố hệ thống.";
            return View(new List<QuanLyThuVien.Models.BookRequest>());
        }
    }

    /// <summary>
    /// Chi tiết một đề xuất cụ thể kèm thông tin biên mục thể loại/tác giả khi xét duyệt.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> Details(int id)
    {
        if (id <= 0) return NotFound();

        try
        {
            var viewModel = await _requestService.GetAdminRequestDetailsAsync(id);
            if (viewModel == null) return NotFound();

            return View(viewModel);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi khi tải chi tiết đề xuất ID {RequestId}.", id);
            TempData["ErrorMessage"] = "Không thể tải chi tiết đề xuất lúc này.";
            return RedirectToAction(nameof(Index));
        }
    }

    /// <summary>
    /// Xem trước tệp PDF đính kèm của đề xuất sách.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> PreviewPdf(int id)
    {
        if (id <= 0) return NotFound();

        try
        {
            var result = await _requestService.GetRequestPdfStreamAsync(id);
            if (!result.Success || result.Data == null)
            {
                return NotFound(result.ErrorMessage ?? "Không tìm thấy tệp PDF của đề xuất.");
            }

            Response.Headers.Append("Content-Disposition", "inline; filename=\"request-preview.pdf\"");
            return File(result.Data, "application/pdf");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi khi xem trước file PDF của đề xuất ID {RequestId}.", id);
            return StatusCode(500);
        }
    }

    /// <summary>
    /// Xét duyệt đề xuất: Chấp thuận hoặc từ chối.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Review(int id, bool approve, string? adminNote, List<int>? categoryIds, int? categoryId, List<int>? authorIds = null)
    {
        if (id <= 0) return NotFound();

        try
        {
            var reviewerId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;

            if (approve)
            {
                var result = await _requestService.ApproveRequestAsync(id, adminNote, reviewerId, categoryIds, categoryId, createBook: true, authorIds: authorIds);
                if (!result.Success)
                {
                    TempData["ErrorMessage"] = result.ErrorMessage;
                    return RedirectToAction(nameof(Details), new { id });
                }

                TempData["SuccessMessage"] = result.Message;
                if (result.Data.HasValue)
                {
                    return RedirectToAction("Edit", "Books", new { area = "Admin", id = result.Data.Value });
                }
                return RedirectToAction(nameof(Index));
            }
            else
            {
                var result = await _requestService.RejectRequestAsync(id, adminNote, reviewerId);
                if (!result.Success)
                {
                    TempData["ErrorMessage"] = result.ErrorMessage;
                    return RedirectToAction(nameof(Details), new { id });
                }

                TempData["SuccessMessage"] = result.Message;
                return RedirectToAction(nameof(Index));
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi khi xét duyệt đề xuất ID {RequestId}.", id);
            TempData["ErrorMessage"] = "Không thể xử lý xét duyệt lúc này do sự cố hệ thống. Vui lòng thử lại sau.";
            return RedirectToAction(nameof(Details), new { id });
        }
    }
}
