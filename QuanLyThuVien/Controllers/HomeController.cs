using System.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QuanLyThuVien.Data;
using QuanLyThuVien.Models;
using QuanLyThuVien.Models.ViewModels;

namespace QuanLyThuVien.Controllers;

/// <summary>
/// Quản lý trang chủ và các trang thông báo lỗi dùng chung của hệ thống.
/// </summary>
public class HomeController : Controller
{
    private readonly ApplicationDbContext _context;
    private readonly ILogger<HomeController> _logger;

    public HomeController(ApplicationDbContext context, ILogger<HomeController> logger)
    {
        _context = context;
        _logger = logger;
    }

    public async Task<IActionResult> Index()
    {
        try
        {
            var latestBooks = await _context.Books
                .AsNoTracking()
                .Where(b => b.Status == BookStatus.Published)
                .Include(b => b.BookCategories).ThenInclude(bc => bc.Category)
                .Include(b => b.BookAuthors).ThenInclude(ba => ba.Author)
                .OrderByDescending(b => b.CreatedAt)
                .Take(8)
                .ToListAsync();

            var categoryCounts = await _context.BookCategories
                .Where(bc => bc.Book.Status == BookStatus.Published)
                .GroupBy(bc => bc.CategoryId)
                .Select(g => new { CategoryId = g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.CategoryId, x => x.Count);

            var allCategories = await _context.Categories
                .AsNoTracking()
                .OrderBy(c => c.Name)
                .ToListAsync();

            var categories = allCategories
                .Select(c => new CategoryFacetViewModel(c.Id, c.Name, categoryCounts.GetValueOrDefault(c.Id, 0)))
                .Where(c => c.BookCount > 0)
                .OrderByDescending(c => c.BookCount)
                .ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();

            var popularCategories = categories
                .Take(4)
                .ToList();

            return View(new HomeIndexViewModel
            {
                LatestBooks = latestBooks,
                Categories = categories,
                PopularCategories = popularCategories
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi xảy ra khi tải dữ liệu trang chủ.");
            return View(new HomeIndexViewModel());
        }
    }

    /// <summary>
    /// Xử lý trang lỗi thân thiện, phân loại mã trạng thái HTTP (404, 403, 500) mà không để lộ chi tiết kỹ thuật.
    /// </summary>
    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public IActionResult Error(int? statusCode = null)
    {
        var model = new ErrorViewModel
        {
            RequestId = Activity.Current?.Id ?? HttpContext.TraceIdentifier,
            StatusCode = statusCode
        };

        var exceptionHandlerPathFeature = HttpContext.Features.Get<Microsoft.AspNetCore.Diagnostics.IExceptionHandlerPathFeature>();
        if (exceptionHandlerPathFeature?.Error != null)
        {
            _logger.LogError(exceptionHandlerPathFeature.Error, "Sự cố chưa xử lý tại đường dẫn {Path}.", exceptionHandlerPathFeature.Path);
            model.StatusCode = 500;
            model.Message = "Hệ thống đang gặp sự cố tạm thời khi xử lý yêu cầu. Đội ngũ kỹ thuật đã được thông báo và đang tiến hành khắc phục.";
        }
        else if (statusCode == 404)
        {
            model.Message = "Trang hoặc tài liệu bạn đang tìm kiếm không tồn tại hoặc đã được gỡ bỏ.";
        }
        else if (statusCode == 403)
        {
            model.Message = "Bạn không có quyền hạn truy cập vào khu vực này.";
        }
        else
        {
            model.Message = "Hệ thống đang gặp sự cố tạm thời khi xử lý yêu cầu. Vui lòng thử lại sau giây lát.";
        }

        return View(model);
    }
}
