namespace QuanLyThuVien.Models.Options;

/// <summary>
/// Cấu hình định danh và mô hình Google Gemini AI.
/// </summary>
public class GeminiOptions
{
    public const string SectionName = "Gemini";

    /// <summary>
    /// Khóa Gemini API được nạp qua ASP.NET Core Configuration (appsettings.Development.json, User Secrets hoặc biến môi trường).
    /// </summary>
    public string ApiKey { get; set; } = string.Empty;
    public string ChatModel { get; set; } = "gemini-3.5-flash-lite";
    public string SpeechModel { get; set; } = string.Empty;
    public int MaxAudioBytes { get; set; } = 8 * 1024 * 1024;
    public int SpeechTimeoutSeconds { get; set; } = 30;
    public string? CustomSystemPrompt { get; set; }
}
