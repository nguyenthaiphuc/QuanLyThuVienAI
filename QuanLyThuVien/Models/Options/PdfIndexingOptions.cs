namespace QuanLyThuVien.Models.Options;

/// <summary>
/// Cấu hình phân đoạn tài liệu PDF, ngưỡng OCR và tham số gọi embedding theo lô.
/// </summary>
public class PdfIndexingOptions
{
    public const string SectionName = "PdfIndexing";

    public int TargetChunkWords { get; set; } = 350;
    public int OverlapWords { get; set; } = 60;
    public int MinTextWordsThreshold { get; set; } = 30;
    public int EmbeddingBatchSize { get; set; } = 30;
    public int BatchDelayMs { get; set; } = 50;
    public int TransientRetryDelaySeconds { get; set; } = 5;
    public int MaxBatchRetries { get; set; } = 5;
}
