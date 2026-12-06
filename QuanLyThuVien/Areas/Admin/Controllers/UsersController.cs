using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QuanLyThuVien.Data;
using QuanLyThuVien.Models;
using QuanLyThuVien.Models.ViewModels;

namespace QuanLyThuVien.Areas.Admin.Controllers;

/// <summary>
/// Quản trị tài khoản người dùng: Tra cứu danh sách và khóa / mở khóa tài khoản.
/// </summary>
[Area("Admin")]
[Authorize(Roles = "Admin")]
public class UsersController : Controller
{
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly ApplicationDbContext _context;
    private readonly ILogger<UsersController> _logger;

    public UsersController(
        UserManager<ApplicationUser> userManager,
        ApplicationDbContext context,
        ILogger<UsersController> logger)
    {
        _userManager = userManager;
        _context = context;
        _logger = logger;
    }

    [HttpGet]
    public async Task<IActionResult> Index(string? search)
    {
        try
        {
            var query = _userManager.Users.AsNoTracking().AsQueryable();

            if (!string.IsNullOrWhiteSpace(search))
            {
                var term = search.Trim();
                query = query.Where(u => (u.Email != null && u.Email.Contains(term)) ||
                                         u.FullName.Contains(term));
            }

            var users = await query.OrderByDescending(u => u.CreatedAt).ToListAsync();
            var userIds = users.Select(u => u.Id).ToList();

            var roleLookup = (await (
                    from ur in _context.UserRoles.AsNoTracking()
                    join r in _context.Roles.AsNoTracking() on ur.RoleId equals r.Id
                    where userIds.Contains(ur.UserId) && r.Name != null
                    select new { ur.UserId, RoleName = r.Name! })
                .ToListAsync())
                .GroupBy(x => x.UserId)
                .ToDictionary(g => g.Key, g => g.Select(x => x.RoleName).ToList());

            var model = users.Select(user => new AdminUserListItemViewModel
            {
                Id = user.Id,
                Email = user.Email ?? string.Empty,
                FullName = user.FullName,
                IsActive = user.IsActive,
                CreatedAt = user.CreatedAt,
                Roles = roleLookup.TryGetValue(user.Id, out var roles) ? roles : new List<string>()
            }).ToList();

            ViewBag.Search = search;
            return View(model);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi xảy ra khi tải danh sách người dùng.");
            return View(new List<AdminUserListItemViewModel>());
        }
    }

    /// <summary>
    /// Khóa hoặc mở khóa tài khoản người dùng; ngăn chặn Admin tự khóa chính mình.
    /// </summary>
    [HttpPost]
    [ActionName("ToggleStatus")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ToggleStatus(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return NotFound();

        var currentAdminId = _userManager.GetUserId(User);
        if (id == currentAdminId)
        {
            TempData["ErrorMessage"] = "Bạn không thể tự khóa tài khoản quản trị viên của chính mình.";
            return RedirectToAction(nameof(Index));
        }

        try
        {
            var user = await _userManager.FindByIdAsync(id);
            if (user == null) return NotFound();

            user.IsActive = !user.IsActive;
            var result = await _userManager.UpdateAsync(user);

            if (result.Succeeded)
            {
                // Nếu khóa tài khoản, lập tức cập nhật Security Stamp để thu hồi quyền trên toàn bộ các thiết bị
                if (!user.IsActive)
                {
                    await _userManager.UpdateSecurityStampAsync(user);
                }

                TempData["SuccessMessage"] = user.IsActive
                    ? $"Đã mở khóa tài khoản {user.Email}."
                    : $"Đã khóa tài khoản {user.Email}.";
            }
            else
            {
                TempData["ErrorMessage"] = "Không thể cập nhật trạng thái tài khoản. Vui lòng thử lại.";
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi xảy ra khi đổi trạng thái tài khoản người dùng ID {UserId}.", id);
            TempData["ErrorMessage"] = "Đã xảy ra sự cố khi cập nhật trạng thái tài khoản.";
        }

        return RedirectToAction(nameof(Index));
    }
}
