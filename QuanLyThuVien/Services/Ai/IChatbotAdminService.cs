using QuanLyThuVien.Common;
using QuanLyThuVien.Models.ViewModels;

namespace QuanLyThuVien.Services.Ai;

/// <summary>
/// Dịch vụ quản trị và điều phối vận hành hạ tầng Chatbot, kiểm tra sức khỏe và đồng bộ Vector.
/// </summary>
public interface IChatbotAdminService
{
    Task<ChatbotDashboardViewModel> GetDashboardViewModelAsync();
    Task<ServiceResult> SyncIncrementalAsync();
    Task<ServiceResult> SyncForceAllAsync(bool confirm);
    Task<ServiceResult> SyncSingleBookAsync(int bookId);
    ServiceResult CancelPendingJobs(bool cancelRunning);
    Task<ChatbotLiveStatusDto> GetLiveStatusAsync(bool checkHealth = false);
    void ToggleKillSwitch(bool isEnabled, string? maintenanceMessage, string? updatedBy);
    Task<AiConnectionsTestReport> TestAiConnectionsAsync(CancellationToken cancellationToken = default);
}
