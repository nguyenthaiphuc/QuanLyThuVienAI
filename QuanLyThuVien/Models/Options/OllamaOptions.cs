namespace QuanLyThuVien.Models.Options;

/// <summary>
/// Cấu hình trạm phục vụ và mô hình nhúng cục bộ Ollama.
/// </summary>
public class OllamaOptions
{
    public const string SectionName = "Ollama";

    public string Endpoint { get; set; } = "http://127.0.0.1:11434";
    public string EmbeddingModel { get; set; } = "bge-m3";
}
