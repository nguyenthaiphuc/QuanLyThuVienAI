using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using QuanLyThuVien.Common;
using QuanLyThuVien.Services.Ai;

namespace QuanLyThuVien.Areas.Admin.Controllers;

/// <summary>
/// Controller điều phối Trung tâm Vận hành Chatbot & Dữ liệu Vector AI.
/// Tuân thủ chuẩn Thin Controller trong MVC: Chỉ xử lý HTTP request/response và ủy quyền toàn bộ cho IChatbotAdminService.
/// </summary>
[Area("Admin")]
[Authorize(Roles = "Admin")]
public class ChatbotController : Controller
{
    private readonly IChatbotAdminService _chatbotAdminService;
    private readonly ILogger<ChatbotController> _logger;

    public ChatbotController(IChatbotAdminService chatbotAdminService, ILogger<ChatbotController> logger)
    {
        _chatbotAdminService = chatbotAdminService;
        _logger = logger;
    }

    /// <summary>
    /// Màn hình chính Trung tâm Vận hành Chatbot & Dữ liệu Vector AI.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> Index()
    {
        try
        {
            var vm = await _chatbotAdminService.GetDashboardViewModelAsync();
            return View(vm);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi khi tải Dashboard Chatbot.");
            TempData["ErrorMessage"] = "Không thể tải thông tin trạng thái Chatbot lúc này.";
            return View(new Models.ViewModels.ChatbotDashboardViewModel());
        }
    }

    /// <summary>
    /// Đồng bộ gia tăng: Quét nhanh các sách Published chưa từng index hoặc có UpdatedAt > LastIndexedAt.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SyncIncremental()
    {
        try
        {
            var result = await _chatbotAdminService.SyncIncrementalAsync();
            TempData["SuccessMessage"] = result.Message;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi khi đồng bộ gia tăng dữ liệu Chatbot.");
            TempData["ErrorMessage"] = "Không thể thực hiện đồng bộ gia tăng lúc này.";
        }
        return RedirectToAction(nameof(Index));
    }

    /// <summary>
    /// Đồng bộ cưỡng bức toàn bộ thư viện: Quét lại tất cả sách Published (yêu cầu xác nhận).
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SyncForceAll(bool confirm)
    {
        try
        {
            var result = await _chatbotAdminService.SyncForceAllAsync(confirm);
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
            _logger.LogError(ex, "Lỗi khi đồng bộ toàn bộ thư viện.");
            TempData["ErrorMessage"] = "Không thể thực hiện đồng bộ toàn bộ lúc này.";
        }

        return RedirectToAction(nameof(Index));
    }

    /// <summary>
    /// Lập chỉ mục cho 1 cuốn sách đơn lẻ.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SyncSingleBook(int bookId, string? returnUrl = null)
    {
        try
        {
            var result = await _chatbotAdminService.SyncSingleBookAsync(bookId);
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
            _logger.LogError(ex, "Lỗi khi lập chỉ mục sách ID {BookId}.", bookId);
            TempData["ErrorMessage"] = "Không thể lập chỉ mục sách lúc này.";
        }

        return RedirectToLocalOrIndex(returnUrl);
    }

    /// <summary>
    /// Hủy các tác vụ đang PENDING hoặc đang chạy trong hàng đợi in-memory.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult CancelPendingJobs(bool cancelRunning = false)
    {
        try
        {
            var result = _chatbotAdminService.CancelPendingJobs(cancelRunning);
            TempData["SuccessMessage"] = result.Message;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi khi hủy hàng đợi tác vụ Chatbot.");
            TempData["ErrorMessage"] = "Không thể hủy tác vụ lúc này.";
        }
        return RedirectToAction(nameof(Index));
    }

    /// <summary>
    /// Bật / Tắt công tắc khẩn cấp Chatbot (Kill Switch).
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult ToggleKillSwitch(bool isEnabled, string? maintenanceMessage)
    {
        string message = string.Empty;
        try
        {
            _chatbotAdminService.ToggleKillSwitch(isEnabled, maintenanceMessage, User.Identity?.Name);
            if (isEnabled)
            {
                message = "Đã BẬT Chatbot. Hệ thống đang sẵn sàng phục vụ độc giả.";
                if (TempData != null) TempData["SuccessMessage"] = message;
            }
            else
            {
                message = "Đã TẮT Chatbot. Widget phía người dùng đã được chuyển sang chế độ tạm bảo trì.";
                if (TempData != null) TempData["InfoMessage"] = message;
            }

            if (Request.IsAjaxOrJsonRequest())
            {
                return Json(new { success = true, isEnabled, message });
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi khi bật/tắt Kill Switch Chatbot.");
            message = "Không thể thay đổi trạng thái Chatbot lúc này.";
            if (TempData != null) TempData["ErrorMessage"] = message;
            if (Request.IsAjaxOrJsonRequest())
            {
                return StatusCode(500, new { success = false, message });
            }
        }

        return RedirectToAction(nameof(Index));
    }

    /// <summary>
    /// Kiểm tra kết nối thực tế kèm độ trễ (ms) tới Gemini, Qdrant Cloud và Ollama từ cấu hình hiệu lực hiện tại.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> TestAiConnections(CancellationToken cancellationToken)
    {
        try
        {
            var report = await _chatbotAdminService.TestAiConnectionsAsync(cancellationToken);
            if (Request.IsAjaxOrJsonRequest())
            {
                return Json(new { success = true, report });
            }

            TempData["InfoMessage"] =
                $"Gemini: {(report.Gemini.IsHealthy ? "OK" : "Lỗi")} ({report.Gemini.LatencyMs}ms) | " +
                $"Qdrant: {(report.Qdrant.IsHealthy ? "OK" : "Lỗi")} ({report.Qdrant.LatencyMs}ms) | " +
                $"Ollama: {(report.Ollama.IsHealthy ? "OK" : "Chưa chạy")} ({report.Ollama.LatencyMs}ms)";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi khi kiểm tra kết nối hạ tầng AI.");
            if (Request.IsAjaxOrJsonRequest())
            {
                return StatusCode(500, new { success = false, message = "Không thể kiểm tra kết nối lúc này." });
            }
            TempData["ErrorMessage"] = "Không thể kiểm tra kết nối hạ tầng AI lúc này.";
        }

        return RedirectToAction(nameof(Index));
    }

    /// <summary>
    /// API JSON cung cấp dữ liệu tiến trình realtime và sức khỏe hạ tầng AI cho trang Dashboard.
    /// Hỗ trợ tham số checkHealth để kiểm tra lại trạng thái kết nối Ollama/Qdrant ngay lập tức.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> GetLiveStatusJson([FromQuery] bool checkHealth = false)
    {
        try
        {
            var status = await _chatbotAdminService.GetLiveStatusAsync(checkHealth);
            return Json(status);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi khi lấy dữ liệu tiến trình realtime Chatbot.");
            return StatusCode(500, new { error = "Không thể lấy thông tin tiến trình." });
        }
    }

    private IActionResult RedirectToLocalOrIndex(string? returnUrl)
    {
        if (!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl))
        {
            return Redirect(returnUrl);
        }
        return RedirectToAction(nameof(Index));
    }
}
