namespace QuanLyThuVien.Services.Ai;

/// <summary>
/// Trừu tượng hóa trạng thái vận hành Chatbot (Kill Switch &amp; thông điệp bảo trì).
/// </summary>
public interface IChatbotRuntimeState
{
    bool IsEnabled { get; }
    string MaintenanceMessage { get; }
    DateTime? UpdatedAt { get; }
    string? UpdatedBy { get; }

    void SetState(bool isEnabled, string? maintenanceMessage, string? updatedBy);
}
