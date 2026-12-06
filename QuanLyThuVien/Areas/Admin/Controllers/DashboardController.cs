using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QuanLyThuVien.Data;
using QuanLyThuVien.Models;

namespace QuanLyThuVien.Areas.Admin.Controllers;

[Area("Admin")]
[Authorize(Roles = "Admin")]
public class DashboardController : Controller
{
    private readonly ApplicationDbContext _context;
    private readonly ILogger<DashboardController> _logger;

    public DashboardController(ApplicationDbContext context, ILogger<DashboardController> logger)
    {
        _context = context;
        _logger = logger;
    }

    public async Task<IActionResult> Index()
    {
        try
        {
            ViewBag.TotalPublished = await _context.Books.CountAsync(b => b.Status == BookStatus.Published);
            ViewBag.TotalDraft = await _context.Books.CountAsync(b => b.Status == BookStatus.Draft);
            ViewBag.TotalHidden = await _context.Books.CountAsync(b => b.Status == BookStatus.Hidden);
            ViewBag.PendingRequests = await _context.BookRequests.CountAsync(r => r.Status == RequestStatus.Pending);
            ViewBag.TotalUsers = await _context.Users.CountAsync();

            var recentRequests = await _context.BookRequests
                .AsNoTracking()
                .Include(r => r.User)
                .OrderByDescending(r => r.CreatedAt)
                .Take(5)
                .ToListAsync();

            return View(recentRequests);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi xảy ra khi tải dữ liệu trang Dashboard quản trị.");
            ViewBag.TotalPublished = 0;
            ViewBag.TotalDraft = 0;
            ViewBag.TotalHidden = 0;
            ViewBag.PendingRequests = 0;
            ViewBag.TotalUsers = 0;
            TempData["ErrorMessage"] = "Không thể tải đầy đủ số liệu thống kê lúc này.";
            return View(new List<BookRequest>());
        }
    }
}
