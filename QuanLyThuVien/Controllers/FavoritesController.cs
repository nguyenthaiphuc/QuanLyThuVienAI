using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QuanLyThuVien.Common;
using QuanLyThuVien.Data;
using QuanLyThuVien.Models;

namespace QuanLyThuVien.Controllers;

/// <summary>
/// Quản lý danh sách sách yêu thích của người dùng đang đăng nhập.
/// </summary>
[Authorize]
public class FavoritesController : Controller
{
    private readonly ApplicationDbContext _context;
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly ILogger<FavoritesController> _logger;

    public FavoritesController(
        ApplicationDbContext context,
        UserManager<ApplicationUser> userManager,
        ILogger<FavoritesController> logger)
    {
        _context = context;
        _userManager = userManager;
        _logger = logger;
    }

    [HttpGet]
    public IActionResult Index()
    {
        return RedirectToAction("Index", "Bookshelf", new { tab = "favorites" });
    }

    /// <summary>
    /// Thêm hoặc xóa một cuốn sách khỏi danh sách yêu thích của người dùng (Toggle).
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Toggle(int bookId, string? returnUrl = null)
    {
        if (bookId <= 0) return NotFound();

        bool isFavorite = false;
        string message = string.Empty;

        try
        {
            var user = await _userManager.GetUserAsync(User);
            if (user == null || !user.IsActive) return Forbid();

            var book = await _context.Books.FindAsync(bookId);
            if (book == null || book.Status != BookStatus.Published) return NotFound();

            var existing = await _context.Favorites
                .FirstOrDefaultAsync(f => f.UserId == user.Id && f.BookId == bookId);

            if (existing != null)
            {
                _context.Favorites.Remove(existing);
                message = "Đã xóa sách khỏi danh sách yêu thích.";
                isFavorite = false;
            }
            else
            {
                _context.Favorites.Add(new Favorite
                {
                    UserId = user.Id,
                    BookId = bookId,
                    CreatedAt = DateTime.UtcNow
                });
                message = "Đã thêm sách vào danh sách yêu thích.";
                isFavorite = true;
            }

            await _context.SaveChangesAsync();
            if (TempData != null) TempData["SuccessMessage"] = message;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi xảy ra khi cập nhật yêu thích cho BookId {BookId}.", bookId);
            message = "Không thể cập nhật danh sách yêu thích lúc này. Vui lòng thử lại sau.";
            if (TempData != null) TempData["ErrorMessage"] = message;
            if (Request.IsAjaxOrJsonRequest())
            {
                return StatusCode(500, new { success = false, message });
            }
        }

        if (Request.IsAjaxOrJsonRequest())
        {
            return Json(new { success = true, isFavorite, message });
        }

        if (!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl))
        {
            return Redirect(returnUrl);
        }

        var referer = Request.Headers.Referer.ToString();
        if (!string.IsNullOrEmpty(referer))
        {
            if (Url.IsLocalUrl(referer))
            {
                return Redirect(referer);
            }

            if (Uri.TryCreate(referer, UriKind.Absolute, out var uri) &&
                string.Equals(uri.Host, Request.Host.Host, StringComparison.OrdinalIgnoreCase))
            {
                var localPathAndQuery = uri.PathAndQuery;
                if (Url.IsLocalUrl(localPathAndQuery))
                {
                    return Redirect(localPathAndQuery);
                }
            }
        }

        return RedirectToAction("Details", "Books", new { id = bookId });
    }
}
