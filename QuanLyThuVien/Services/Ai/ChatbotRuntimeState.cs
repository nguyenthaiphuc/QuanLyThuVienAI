using System.Text.Json;

namespace QuanLyThuVien.Services.Ai;

/// <summary>
/// Quản lý trạng thái vận hành của Chatbot (Kill Switch & thông điệp bảo trì), lưu bền vững vào tệp JSON cục bộ.
/// </summary>
public class ChatbotRuntimeState : IChatbotRuntimeState
{
    private readonly object _lock = new();
    private readonly string _stateFilePath;
    private readonly ILogger<ChatbotRuntimeState> _logger;

    private bool _isEnabled = true;
    private string _maintenanceMessage = "Hệ thống Chatbot hiện đang tạm bảo trì để cập nhật dữ liệu. Quý độc giả vui lòng quay lại sau ít phút!";
    private DateTime? _updatedAt;
    private string? _updatedBy;

    public bool IsEnabled => _isEnabled;
    public string MaintenanceMessage => _maintenanceMessage;
    public DateTime? UpdatedAt => _updatedAt;
    public string? UpdatedBy => _updatedBy;

    public ChatbotRuntimeState(
        IWebHostEnvironment env,
        IConfiguration config,
        ILogger<ChatbotRuntimeState> logger)
    {
        _logger = logger;

        var configuredPath = config["FileStorage:RootPath"];
        var storageRoot = !string.IsNullOrWhiteSpace(configuredPath)
            ? (Path.IsPathRooted(configuredPath)
                ? Path.GetFullPath(configuredPath)
                : Path.GetFullPath(Path.Combine(env.ContentRootPath, configuredPath)))
            : Path.Combine(env.ContentRootPath, "Storage");

        Directory.CreateDirectory(storageRoot);
        _stateFilePath = Path.Combine(storageRoot, "chatbot_state.json");

        LoadStateFromDisk();
    }

    private void LoadStateFromDisk()
    {
        lock (_lock)
        {
            try
            {
                if (File.Exists(_stateFilePath))
                {
                    var json = File.ReadAllText(_stateFilePath);
                    var dto = JsonSerializer.Deserialize<StateDto>(json);
                    if (dto != null)
                    {
                        _isEnabled = dto.IsEnabled;
                        if (!string.IsNullOrWhiteSpace(dto.MaintenanceMessage))
                        {
                            _maintenanceMessage = dto.MaintenanceMessage;
                        }
                        _updatedAt = dto.UpdatedAt;
                        _updatedBy = dto.UpdatedBy;
                        _logger.LogInformation("Đã nạp trạng thái Chatbot từ đĩa: IsEnabled={IsEnabled}", _isEnabled);
                        return;
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Không thể đọc file trạng thái chatbot tại {Path}. Sử dụng cấu hình mặc định (Bật).", _stateFilePath);
            }

            _isEnabled = true;
        }
    }

    public void SetState(bool isEnabled, string? maintenanceMessage, string? updatedBy)
    {
        lock (_lock)
        {
            _isEnabled = isEnabled;
            if (!string.IsNullOrWhiteSpace(maintenanceMessage))
            {
                _maintenanceMessage = maintenanceMessage.Trim();
            }
            _updatedAt = DateTime.UtcNow;
            _updatedBy = updatedBy ?? "Hệ thống";

            try
            {
                var dto = new StateDto
                {
                    IsEnabled = _isEnabled,
                    MaintenanceMessage = _maintenanceMessage,
                    UpdatedAt = _updatedAt,
                    UpdatedBy = _updatedBy
                };
                var json = JsonSerializer.Serialize(dto, new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(_stateFilePath, json);
                _logger.LogInformation("Đã cập nhật trạng thái Chatbot: IsEnabled={IsEnabled}, UpdatedBy={UpdatedBy}", _isEnabled, _updatedBy);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Lỗi khi ghi tệp trạng thái chatbot tại {Path}", _stateFilePath);
            }
        }
    }

    private class StateDto
    {
        public bool IsEnabled { get; set; }
        public string MaintenanceMessage { get; set; } = string.Empty;
        public DateTime? UpdatedAt { get; set; }
        public string? UpdatedBy { get; set; }
    }
}
