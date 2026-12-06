namespace QuanLyThuVien.Services.Ai;

/// <summary>
/// Trừu tượng hóa dịch vụ trích xuất văn bản, OCR và phân đoạn tài liệu PDF.
/// </summary>
public interface IPdfTextExtractor
{
    string TessdataPath { get; }
    Task<PdfExtractionResult> ExtractAndChunkPdfAsync(string fullPath, CancellationToken cancellationToken = default);
}
