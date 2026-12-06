using Microsoft.Extensions.Options;
using QuanLyThuVien.Models.Options;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;
using Tesseract;

namespace QuanLyThuVien.Services.Ai;

public record ExtractedPdfChunk(
    int PageNumber,
    int ChunkIndex,
    string Text,
    int WordCount,
    bool IsOcr = false
);

public record PdfExtractionResult(
    bool Success,
    int TotalPages,
    List<ExtractedPdfChunk> Chunks,
    string? ErrorMessage = null,
    bool IsLikelyScanned = false,
    int OcrPagesCount = 0
);

/// <summary>
/// Dịch vụ bóc tách văn bản, OCR hình ảnh cục bộ (Tesseract 5.2) và phân đoạn (Chunking) từ tài liệu PDF.
/// Hỗ trợ PDF văn bản gốc, PDF scan và PDF kết hợp (hybrid).
/// </summary>
public class PdfExtractionService : IPdfTextExtractor
{
    private readonly ILogger<PdfExtractionService> _logger;
    private readonly string _tessdataPath;
    private readonly string _languages;
    private readonly bool _isTesseractAvailable;
    private readonly int _targetChunkWords;
    private readonly int _overlapWords;
    private readonly int _minTextWordsThreshold;

    public string TessdataPath => _tessdataPath;

    public PdfExtractionService(
        ILogger<PdfExtractionService> logger,
        IWebHostEnvironment? env = null,
        IConfiguration? config = null,
        IOptions<PdfIndexingOptions>? indexingOptions = null)
    {
        _logger = logger;
        var opts = indexingOptions?.Value ?? new PdfIndexingOptions();
        _targetChunkWords = Math.Max(50, opts.TargetChunkWords);
        _overlapWords = Math.Clamp(opts.OverlapWords, 0, _targetChunkWords - 1);
        _minTextWordsThreshold = Math.Max(1, opts.MinTextWordsThreshold);

        var contentRoot = env?.ContentRootPath ?? Directory.GetCurrentDirectory();
        var configuredPath = config?["Tesseract:DataPath"];
        _languages = config?["Tesseract:Languages"] ?? "vie+eng";

        // Tìm kiếm linh hoạt thư mục tessdata trên các môi trường chạy khác nhau (Web, Background worker, Test)
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            candidates.Add(Path.IsPathRooted(configuredPath) ? configuredPath : Path.Combine(contentRoot, configuredPath));
        }
        candidates.Add(Path.Combine(contentRoot, "Storage", "tessdata"));
        candidates.Add(Path.Combine(contentRoot, "QuanLyThuVien", "Storage", "tessdata"));
        candidates.Add(Path.Combine(AppContext.BaseDirectory, "Storage", "tessdata"));
        candidates.Add(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "Storage", "tessdata"));

        _tessdataPath = candidates.FirstOrDefault(p =>
            Directory.Exists(p) &&
            (File.Exists(Path.Combine(p, "vie.traineddata")) || File.Exists(Path.Combine(p, "eng.traineddata"))))
            ?? Path.Combine(contentRoot, "Storage", "tessdata");

        // Kiểm tra xem thư mục tessdata và ít nhất một file traineddata có tồn tại không
        _isTesseractAvailable = Directory.Exists(_tessdataPath) &&
                               (File.Exists(Path.Combine(_tessdataPath, "vie.traineddata")) ||
                                File.Exists(Path.Combine(_tessdataPath, "eng.traineddata")));

        if (_isTesseractAvailable)
        {
            _logger.LogInformation("Tesseract OCR đã sẵn sàng. TessdataPath: {Path}, Ngôn ngữ: {Lang}", _tessdataPath, _languages);
        }
        else
        {
            _logger.LogWarning("Tesseract OCR chưa sẵn sàng: Không tìm thấy thư mục hoặc file traineddata tại: {Path}", _tessdataPath);
        }
    }

    /// <summary>
    /// Đọc, bóc tách văn bản (kèm Tesseract OCR cục bộ cho trang scan) và phân đoạn tài liệu PDF.
    /// </summary>
    public async Task<PdfExtractionResult> ExtractAndChunkPdfAsync(string fullPath, CancellationToken cancellationToken = default)
    {
        if (!System.IO.File.Exists(fullPath))
        {
            return new PdfExtractionResult(false, 0, [], "Tệp PDF không tồn tại.");
        }

        return await Task.Run(() =>
        {
            try
            {
                using var document = PdfDocument.Open(fullPath);
                var totalPages = document.NumberOfPages;
                var chunks = new List<ExtractedPdfChunk>();
                int totalExtractedWords = 0;
                int ocrPagesCount = 0;
                int scannedCandidatePages = 0;

                // Khởi tạo TesseractEngine dùng chung cho toàn bộ tài liệu nếu có sẵn
                TesseractEngine? engine = null;
                if (_isTesseractAvailable)
                {
                    try
                    {
                        engine = new TesseractEngine(_tessdataPath, _languages, EngineMode.Default);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Không thể khởi tạo TesseractEngine tại đường dẫn {Path}.", _tessdataPath);
                    }
                }

                try
                {
                    for (int pageNum = 1; pageNum <= totalPages; pageNum++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();

                        var page = document.GetPage(pageNum);
                        var pageText = ContentOrderTextExtractor.GetText(page);

                        if (string.IsNullOrWhiteSpace(pageText))
                        {
                            pageText = page.Text;
                        }

                        pageText = NormalizeWhitespace(pageText ?? string.Empty);
                        var words = pageText.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                        bool isOcr = false;

                        // KIỂM TRA CHẤT LƯỢNG VĂN BẢN & KÍCH HOẠT TESSERACT OCR
                        // Nếu trang thiếu văn bản (dưới 30 từ), trích xuất ảnh scan để OCR cục bộ
                        if (words.Length < _minTextWordsThreshold)
                        {
                            scannedCandidatePages++;
                            var imageBytes = ExtractBestImageBytes(page);

                            if (imageBytes != null && engine != null)
                            {
                                try
                                {
                                    using var pix = Pix.LoadFromMemory(imageBytes);
                                    using var tesseractPage = engine.Process(pix);
                                    var ocrText = tesseractPage.GetText();

                                    if (!string.IsNullOrWhiteSpace(ocrText))
                                    {
                                        var normalizedOcr = NormalizeWhitespace(ocrText);
                                        var ocrWords = normalizedOcr.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

                                        if (ocrWords.Length > words.Length)
                                        {
                                            pageText = normalizedOcr;
                                            words = ocrWords;
                                            isOcr = true;
                                            ocrPagesCount++;
                                            _logger.LogInformation("Trang {Page}/{TotalPages}: Tesseract OCR thành công ({Words} từ, độ tin cậy {Conf:P0}).",
                                                pageNum, totalPages, words.Length, tesseractPage.GetMeanConfidence());
                                        }
                                    }
                                }
                                catch (Exception ex)
                                {
                                    _logger.LogWarning(ex, "Lỗi khi chạy Tesseract OCR cho trang {PageNumber}.", pageNum);
                                }
                            }
                        }

                        totalExtractedWords += words.Length;

                        if (words.Length == 0)
                        {
                            continue; // Bỏ qua trang hoàn toàn trống
                        }

                        // Nếu trang ngắn (dưới 1 chunk), lưu nguyên trang làm 1 chunk
                        if (words.Length <= _targetChunkWords)
                        {
                            chunks.Add(new ExtractedPdfChunk(
                                PageNumber: pageNum,
                                ChunkIndex: 0,
                                Text: pageText,
                                WordCount: words.Length,
                                IsOcr: isOcr
                            ));
                            continue;
                        }

                        // Chia đoạn theo cửa sổ trượt (Sliding Window with Overlap)
                        int startIndex = 0;
                        int chunkIndex = 0;

                        while (startIndex < words.Length)
                        {
                            int takeCount = Math.Min(_targetChunkWords, words.Length - startIndex);
                            var chunkWords = words.Skip(startIndex).Take(takeCount);
                            var chunkText = string.Join(' ', chunkWords);

                            chunks.Add(new ExtractedPdfChunk(
                                PageNumber: pageNum,
                                ChunkIndex: chunkIndex++,
                                Text: chunkText,
                                WordCount: takeCount,
                                IsOcr: isOcr
                            ));

                            if (startIndex + takeCount >= words.Length)
                            {
                                break;
                            }

                            startIndex += (_targetChunkWords - _overlapWords);
                        }
                    }
                }
                finally
                {
                    engine?.Dispose();
                }

                bool isScanned = totalPages > 1 && (scannedCandidatePages / (double)totalPages) > 0.7;

                _logger.LogInformation("Bóc tách PDF hoàn tất: {Path} ({TotalPages} trang, {OcrPages} trang Tesseract OCR, tổng {Chunks} chunks).",
                    fullPath, totalPages, ocrPagesCount, chunks.Count);

                return new PdfExtractionResult(
                    Success: true,
                    TotalPages: totalPages,
                    Chunks: chunks,
                    IsLikelyScanned: isScanned,
                    OcrPagesCount: ocrPagesCount
                );
            }
            catch (OperationCanceledException)
            {
                _logger.LogWarning("Tiến trình bóc tách PDF đã bị hủy: {Path}", fullPath);
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Lỗi trong quá trình trích xuất văn bản từ tệp PDF: {Path}", fullPath);
                return new PdfExtractionResult(false, 0, [], ex.Message);
            }
        }, cancellationToken);
    }


    private static byte[]? ExtractBestImageBytes(UglyToad.PdfPig.Content.Page page)
    {
        var images = page.GetImages().ToList();
        if (images.Count == 0) return null;

        // Ưu tiên chọn ảnh có độ phân giải/diện tích lớn nhất trên trang
        var bestImage = images
            .OrderByDescending(img => (long)img.WidthInSamples * img.HeightInSamples)
            .FirstOrDefault();

        if (bestImage == null) return null;

        // Bỏ qua các ảnh icon hoặc đường viền trang trí kích thước quá nhỏ (< 80x80)
        if (bestImage.WidthInSamples < 80 || bestImage.HeightInSamples < 80)
        {
            return null;
        }

        if (bestImage.TryGetPng(out var pngBytes) && pngBytes != null && pngBytes.Length > 0)
        {
            return pngBytes;
        }

        if (bestImage.RawBytes.Length > 0)
        {
            return bestImage.RawBytes.ToArray();
        }

        return null;
    }

    private static string NormalizeWhitespace(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) return string.Empty;

        // Chuẩn hóa dòng: giữ ranh giới đoạn văn (\n\n) nhưng loại bỏ khoảng trắng thừa
        var lines = input.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var cleanedLines = new List<string>(lines.Length);

        foreach (var line in lines)
        {
            var trimmed = string.Join(' ', line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            if (trimmed.Length > 0)
            {
                cleanedLines.Add(trimmed);
            }
            else if (cleanedLines.Count > 0 && cleanedLines[^1].Length > 0)
            {
                // Bảo toàn một dòng trống giữa các đoạn văn
                cleanedLines.Add(string.Empty);
            }
        }

        return string.Join("\n", cleanedLines);
    }
}
