using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using QuanLyThuVien.Models;
using QuanLyThuVien.Models.ViewModels;
using QuanLyThuVien.Services.Library;

namespace QuanLyThuVien.Controllers;

/// <summary>
/// Controller điều phối biểu mẫu đề xuất sách mới của bạn đọc.
/// Tuân thủ chuẩn Thin Controller trong MVC: Ủy quyền toàn bộ xử lý cho IBookRequestService.
/// </summary>
[Authorize]
public class BookRequestsController : Controller
{
    private readonly IBookRequestService _requestService;
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly ILogger<BookRequestsController> _logger;

    public BookRequestsController(
        IBookRequestService requestService,
        UserManager<ApplicationUser> userManager,
        ILogger<BookRequestsController> logger)
    {
        _requestService = requestService;
        _userManager = userManager;
        _logger = logger;
    }

    /// <summary>
    /// Danh sách các đề xuất do chính người dùng hiện tại đã gửi.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> Index()
    {
        try
        {
            var user = await _userManager.GetUserAsync(User);
            if (user == null) return Challenge();

            var requests = await _requestService.GetUserRequestsAsync(user.Id);
            return View(requests);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi xảy ra khi tải danh sách đề xuất của người dùng.");
            TempData["ErrorMessage"] = "Không thể tải danh sách đề xuất lúc này do sự cố hệ thống.";
            return View(new List<BookRequest>());
        }
    }

    /// <summary>
    /// Màn hình biểu mẫu đề xuất sách mới kèm tệp PDF.
    /// </summary>
    [HttpGet]
    public IActionResult Create()
    {
        return View(new CreateBookRequestViewModel());
    }

    /// <summary>
    /// Tiếp nhận đề xuất sách mới và lưu trữ an toàn tệp PDF ngoài wwwroot.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(CreateBookRequestViewModel model)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null || !user.IsActive) return Forbid();

        if (!ModelState.IsValid)
        {
            return View(model);
        }

        try
        {
            var result = await _requestService.CreateRequestAsync(model, user.Id);
            if (!result.Success)
            {
                ModelState.AddModelError(string.Empty, result.ErrorMessage ?? "Lỗi xử lý đề xuất.");
                return View(model);
            }

            TempData["SuccessMessage"] = result.Message;
            return RedirectToAction(nameof(Index));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi khi xử lý đề xuất sách cho người dùng {UserId}.", user.Id);
            ModelState.AddModelError(string.Empty, "Không thể gửi đề xuất lúc này do sự cố hệ thống. Vui lòng thử lại sau.");
            return View(model);
        }
    }
}
