using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using QuanLyThuVien.Common;
using QuanLyThuVien.Models.ViewModels;
using QuanLyThuVien.Services.Library;

namespace QuanLyThuVien.Areas.Admin.Controllers;

/// <summary>
/// Controller quản trị tài liệu Sách dành cho Thủ thư/Quản trị viên.
/// Tuân thủ chuẩn Thin Controller: Chỉ điều hướng HTTP request/response và ủy quyền toàn bộ nghiệp vụ cho IBookAdminService.
/// </summary>
[Area("Admin")]
[Authorize(Roles = "Admin")]
public class BooksController : Controller
{
    private readonly IBookAdminService _adminService;
    private readonly IBookReaderService _readerService;
    private readonly ILogger<BooksController> _logger;

    public BooksController(
        IBookAdminService adminService,
        IBookReaderService readerService,
        ILogger<BooksController> logger)
    {
        _adminService = adminService;
        _readerService = readerService;
        _logger = logger;
    }

    /// <summary>
    /// Danh sách toàn bộ sách trong hệ thống kèm bộ lọc và phân trang.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> Index(string? search, string? status, int page = 1)
    {
        try
        {
            var (books, totalPages, totalItems) = await _adminService.GetPagedBooksAsync(search, status, page);
            return View(new AdminBookListViewModel
            {
                Books = books,
                Search = search,
                Status = status,
                CurrentPage = page < 1 ? 1 : page,
                TotalPages = totalPages,
                TotalBooks = totalItems
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi xảy ra khi tải danh sách quản trị sách.");
            TempData["ErrorMessage"] = "Không thể tải danh sách sách lúc này do sự cố hệ thống.";
            return View(new AdminBookListViewModel { Search = search, Status = status, CurrentPage = page < 1 ? 1 : page });
        }
    }

    /// <summary>
    /// Màn hình thêm mới sách.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> Create()
    {
        try
        {
            var model = new AdminBookFormViewModel();
            await _adminService.PopulateDropdownsAsync(model);
            return View(model);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi khi nạp dữ liệu form thêm mới sách.");
            TempData["ErrorMessage"] = "Không thể mở form thêm sách lúc này.";
            return RedirectToAction(nameof(Index));
        }
    }

    /// <summary>
    /// Xử lý tải lên và lưu trữ sách mới ở trạng thái Nháp.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> Create(AdminBookFormViewModel model)
        => SaveBookFormAsync(
            model,
            async m =>
            {
                var result = await _adminService.CreateBookAsync(m, User.FindFirstValue(ClaimTypes.NameIdentifier));
                return result.Success ? ServiceResult.Ok(result.Message!) : ServiceResult.Fail(result.ErrorMessage ?? "Lỗi xử lý thêm sách.");
            },
            "lưu sách mới",
            "Không thể lưu sách lúc này do sự cố hệ thống. Vui lòng thử lại sau.");

    /// <summary>
    /// Màn hình chỉnh sửa thông tin sách.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> Edit(int id)
    {
        if (id <= 0) return NotFound();

        try
        {
            var model = await _adminService.GetBookForEditAsync(id);
            if (model == null) return NotFound();

            await _adminService.PopulateDropdownsAsync(model);
            return View(model);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi khi nạp thông tin chỉnh sửa sách #{BookId}.", id);
            TempData["ErrorMessage"] = "Không thể tải thông tin sách để chỉnh sửa lúc này.";
            return RedirectToAction(nameof(Index));
        }
    }

    /// <summary>
    /// Lưu các thay đổi thông tin sách và bảo vệ xung đột đồng thời.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> Edit(AdminBookFormViewModel model)
        => SaveBookFormAsync(
            model,
            _adminService.UpdateBookAsync,
            $"cập nhật sách #{model.Id}",
            "Không thể cập nhật sách lúc này do sự cố hệ thống. Vui lòng thử lại sau.");

    private async Task<IActionResult> SaveBookFormAsync(
        AdminBookFormViewModel model,
        Func<AdminBookFormViewModel, Task<ServiceResult>> saveAction,
        string operationLabel,
        string fallbackErrorMessage)
    {
        if (!ModelState.IsValid)
        {
            await _adminService.PopulateDropdownsAsync(model);
            return View(model);
        }

        try
        {
            var result = await saveAction(model);
            if (!result.Success)
            {
                ModelState.AddModelError(string.Empty, result.ErrorMessage ?? fallbackErrorMessage);
                await _adminService.PopulateDropdownsAsync(model);
                return View(model);
            }

            TempData["SuccessMessage"] = result.Message;
            return RedirectToAction(nameof(Index));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi khi {Operation}.", operationLabel);
            ModelState.AddModelError(string.Empty, fallbackErrorMessage);
            await _adminService.PopulateDropdownsAsync(model);
            return View(model);
        }
    }

    /// <summary>
    /// Xuất bản sách ra cộng đồng và kích hoạt lập chỉ mục Vector AI.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> Publish(int id)
        => ExecuteBookLifecycleActionAsync(id, _adminService.PublishBookAsync, "công bố sách");

    /// <summary>
    /// Tạm ẩn sách khỏi bạn đọc.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> Hide(int id)
        => ExecuteBookLifecycleActionAsync(id, _adminService.HideBookAsync, "tạm ẩn sách");

    /// <summary>
    /// Xóa vĩnh viễn sách khỏi đĩa lưu trữ, Qdrant và CSDL.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> Delete(int id)
        => ExecuteBookLifecycleActionAsync(id, _adminService.DeleteBookAsync, "xóa sách");

    /// <summary>
    /// Kiểm duyệt và xóa đánh giá vi phạm của bạn đọc từ trang quản trị sách.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteReview(int reviewId, int bookId)
    {
        if (reviewId <= 0 || bookId <= 0)
        {
            TempData["ErrorMessage"] = "Thông tin đánh giá không hợp lệ.";
            return RedirectToAction(nameof(Index));
        }

        try
        {
            var reviewerId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
            var result = await _readerService.DeleteReviewAsync(reviewId, reviewerId, isAdmin: true);
            TempData[result.Success ? "SuccessMessage" : "ErrorMessage"] = result.Success ? result.Message : result.ErrorMessage;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi khi quản trị viên xóa đánh giá #{ReviewId} của sách #{BookId}.", reviewId, bookId);
            TempData["ErrorMessage"] = "Không thể xóa đánh giá lúc này do sự cố hệ thống.";
        }

        return RedirectToAction(nameof(Edit), new { id = bookId });
    }

    /// <summary>
    /// Cho phép Admin xem trực tiếp nội dung file PDF của sách (kể cả sách DRAFT / HIDDEN).
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> PreviewPdf(int id)
    {
        if (id <= 0) return NotFound();

        try
        {
            var result = await _readerService.GetPdfStreamAsync(id, isAdmin: true);
            if (!result.Success || result.Data == null)
            {
                return NotFound(result.ErrorMessage ?? "Không tìm thấy tệp tài liệu PDF.");
            }

            Response.Headers.Append("Content-Disposition", "inline; filename=\"preview.pdf\"");
            return File(result.Data, "application/pdf");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi khi mở xem trước PDF của sách #{BookId}.", id);
            return StatusCode(500);
        }
    }

    /// <summary>
    /// Trang quản lý Thể loại &amp; Tác giả trong quy trình biên mục tài liệu.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> Taxonomy(string? tab = "categories", int? editCategoryId = null, int? editAuthorId = null, string? q = null)
    {
        try
        {
            var snapshot = await _adminService.GetTaxonomySnapshotAsync();
            var normalizedTab = string.Equals(tab, "authors", StringComparison.OrdinalIgnoreCase)
                ? "authors"
                : "categories";

            if (editAuthorId.HasValue) normalizedTab = "authors";
            if (editCategoryId.HasValue) normalizedTab = "categories";

            snapshot.ActiveTab = normalizedTab;
            snapshot.SearchQuery = q;

            if (editCategoryId.HasValue)
            {
                snapshot.EditingCategory = snapshot.Categories.FirstOrDefault(c => c.Id == editCategoryId.Value);
            }
            if (editAuthorId.HasValue)
            {
                snapshot.EditingAuthor = snapshot.Authors.FirstOrDefault(a => a.Id == editAuthorId.Value);
            }

            if (!string.IsNullOrWhiteSpace(q))
            {
                var term = q.Trim();
                if (normalizedTab == "categories")
                {
                    snapshot.Categories = snapshot.Categories
                        .Where(c => c.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                                    (!string.IsNullOrEmpty(c.Notes) && c.Notes.Contains(term, StringComparison.OrdinalIgnoreCase)))
                        .ToList();
                }
                else
                {
                    snapshot.Authors = snapshot.Authors
                        .Where(a => a.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                                    (!string.IsNullOrEmpty(a.Notes) && a.Notes.Contains(term, StringComparison.OrdinalIgnoreCase)))
                        .ToList();
                }
            }

            return View(snapshot);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi khi tải trang quản lý Thể loại & Tác giả.");
            TempData["ErrorMessage"] = "Không thể tải danh mục Thể loại & Tác giả lúc này.";
            return RedirectToAction(nameof(Index));
        }
    }

    /// <summary>
    /// Thêm mới hoặc cập nhật Thể loại (hỗ trợ cả form MVC và AJAX thêm nhanh khi biên mục).
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> SaveCategory(int? id, string name, string? description = null, bool reuseIfExists = false)
        => ExecuteTaxonomySaveAsync(() => _adminService.SaveCategoryAsync(id, name, description, reuseIfExists), "lưu thể loại", "categories");

    /// <summary>
    /// Xóa Thể loại chưa gắn với sách nào.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> DeleteCategory(int id)
        => ExecuteTaxonomyDeleteAsync(id, "Mã thể loại không hợp lệ.", _adminService.DeleteCategoryAsync, "xóa thể loại", "categories");

    /// <summary>
    /// Thêm mới hoặc cập nhật Tác giả (hỗ trợ cả form MVC và AJAX thêm nhanh khi biên mục).
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> SaveAuthor(int? id, string name, string? biography = null, bool reuseIfExists = false)
        => ExecuteTaxonomySaveAsync(() => _adminService.SaveAuthorAsync(id, name, biography, reuseIfExists), "lưu tác giả", "authors");

    /// <summary>
    /// Xóa Tác giả chưa gắn với sách nào.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> DeleteAuthor(int id)
        => ExecuteTaxonomyDeleteAsync(id, "Mã tác giả không hợp lệ.", _adminService.DeleteAuthorAsync, "xóa tác giả", "authors");

    private async Task<IActionResult> ExecuteBookLifecycleActionAsync(int id, Func<int, Task<ServiceResult>> action, string operationLabel)
    {
        if (id <= 0) return NotFound();

        try
        {
            var result = await action(id);
            TempData[result.Success ? "SuccessMessage" : "ErrorMessage"] = result.Success ? result.Message : result.ErrorMessage;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi khi {Operation} #{BookId}.", operationLabel, id);
            TempData["ErrorMessage"] = $"Không thể {operationLabel} lúc này do sự cố hệ thống.";
        }

        return RedirectToAction(nameof(Index));
    }

    private async Task<IActionResult> ExecuteTaxonomySaveAsync(
        Func<Task<ServiceResult<CatalogTaxonomyItemViewModel>>> action,
        string operationLabel,
        string tab)
    {
        try
        {
            var result = await action();
            if (Request.IsAjaxOrJsonRequest())
            {
                if (!result.Success || result.Data == null)
                {
                    return Json(new { success = false, message = result.ErrorMessage });
                }

                return Json(new
                {
                    success = true,
                    id = result.Data.Id,
                    name = result.Data.Name,
                    notes = result.Data.Notes,
                    bookCount = result.Data.BookCount,
                    message = result.Message
                });
            }

            TempData[result.Success ? "SuccessMessage" : "ErrorMessage"] = result.Success ? result.Message : result.ErrorMessage;
            return RedirectToAction(nameof(Taxonomy), new { tab });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi khi {Operation} trong quy trình biên mục.", operationLabel);
            if (Request.IsAjaxOrJsonRequest())
            {
                return StatusCode(500, new { success = false, message = $"Không thể {operationLabel} lúc này." });
            }

            TempData["ErrorMessage"] = $"Không thể {operationLabel} lúc này.";
            return RedirectToAction(nameof(Taxonomy), new { tab });
        }
    }

    private async Task<IActionResult> ExecuteTaxonomyDeleteAsync(
        int id,
        string invalidIdMessage,
        Func<int, Task<ServiceResult>> action,
        string operationLabel,
        string tab)
    {
        if (id <= 0)
        {
            if (Request.IsAjaxOrJsonRequest())
            {
                return Json(new { success = false, message = invalidIdMessage });
            }

            TempData["ErrorMessage"] = invalidIdMessage;
            return RedirectToAction(nameof(Taxonomy), new { tab });
        }

        try
        {
            var result = await action(id);
            if (Request.IsAjaxOrJsonRequest())
            {
                return Json(new
                {
                    success = result.Success,
                    message = result.Success ? result.Message : result.ErrorMessage
                });
            }

            TempData[result.Success ? "SuccessMessage" : "ErrorMessage"] = result.Success ? result.Message : result.ErrorMessage;
            return RedirectToAction(nameof(Taxonomy), new { tab });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi khi {Operation} #{EntityId}.", operationLabel, id);
            if (Request.IsAjaxOrJsonRequest())
            {
                return StatusCode(500, new { success = false, message = $"Không thể {operationLabel} lúc này." });
            }

            TempData["ErrorMessage"] = $"Không thể {operationLabel} lúc này.";
            return RedirectToAction(nameof(Taxonomy), new { tab });
        }
    }
}
