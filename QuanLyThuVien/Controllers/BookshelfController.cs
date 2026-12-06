using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using QuanLyThuVien.Models;
using QuanLyThuVien.Models.ViewModels;
using QuanLyThuVien.Services.Library;

namespace QuanLyThuVien.Controllers;

/// <summary>
/// Không gian Tủ sách cá nhân thống nhất của bạn đọc: Đang đọc dở, Đã lưu yêu thích và Đề xuất đóng góp.
/// Thay thế cho việc tách rời giao diện theo từng bảng dữ liệu (ReadingHistories / Favorites).
/// </summary>
[Authorize]
public class BookshelfController : Controller
{
    private readonly IBookReaderService _readerService;
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly ILogger<BookshelfController> _logger;

    public BookshelfController(
        IBookReaderService readerService,
        UserManager<ApplicationUser> userManager,
        ILogger<BookshelfController> logger)
    {
        _readerService = readerService;
        _userManager = userManager;
        _logger = logger;
    }

    [HttpGet("/Bookshelf")]
    [HttpGet("/Reading")]
    [HttpGet("/Favorites")]
    public async Task<IActionResult> Index(string? tab = null)
    {
        var activeTab = ResolveActiveTab(tab);

        try
        {
            var user = await _userManager.GetUserAsync(User);
            if (user == null) return Challenge();

            var viewModel = await _readerService.GetPersonalShelfAsync(user.Id, activeTab);
            return View(viewModel);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi xảy ra khi tải tủ sách cá nhân.");
            TempData["ErrorMessage"] = "Không thể tải tủ sách cá nhân lúc này do sự cố hệ thống.";
            return View(new PersonalBookshelfViewModel { ActiveTab = activeTab });
        }
    }

    private string ResolveActiveTab(string? tab)
    {
        if (!string.IsNullOrWhiteSpace(tab))
        {
            return tab.Trim().ToLowerInvariant();
        }

        var path = HttpContext?.Request.Path.Value?.ToLowerInvariant() ?? string.Empty;
        if (path.StartsWith("/favorites")) return "favorites";
        if (path.StartsWith("/reading")) return "reading";
        return "reading";
    }
}
