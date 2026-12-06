using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using QuanLyThuVien.Data;
using QuanLyThuVien.Models;
using QuanLyThuVien.Models.Options;
using QuanLyThuVien.Services.Infrastructure;

namespace QuanLyThuVien.Services.Ai;

/// <summary>
/// Dịch vụ nền tự động lập chỉ mục Vector cho sách và tài liệu PDF thông qua Channel hàng đợi.
/// </summary>
public class BookIndexingBackgroundService : BackgroundService
{
    private readonly IServiceProvider _serviceProvider;
    private readonly IIndexingQueue _queue;
    private readonly PdfIndexingOptions _indexingOptions;
    private readonly ILogger<BookIndexingBackgroundService> _logger;

    public BookIndexingBackgroundService(
        IServiceProvider serviceProvider,
        IIndexingQueue queue,
        IOptions<PdfIndexingOptions> indexingOptions,
        ILogger<BookIndexingBackgroundService> logger)
    {
        _serviceProvider = serviceProvider;
        _queue = queue;
        _indexingOptions = indexingOptions.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("BookIndexingBackgroundService (Event-Driven Channel) đã khởi động.");

        await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);

        await EnsureVectorCollectionsAsync(stoppingToken);
        await EnqueueUnindexedPublishedBooksAsync(stoppingToken);

        _logger.LogInformation("Background Worker đang ở trạng thái chờ sự kiện từ Channel...");

        try
        {
            await foreach (var bookId in _queue.ReadAllAsync(stoppingToken))
            {
                try
                {
                    await ProcessSingleBookAsync(bookId, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Lỗi ngoài ý muốn khi xử lý lập chỉ mục sách ID {BookId}.", bookId);
                }
            }
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("BookIndexingBackgroundService đang dừng theo tín hiệu tắt ứng dụng.");
        }
    }

    private async Task EnsureVectorCollectionsAsync(CancellationToken stoppingToken)
    {
        try
        {
            using var scope = _serviceProvider.CreateScope();
            var vectorStore = scope.ServiceProvider.GetRequiredService<IVectorStoreService>();
            if (vectorStore.IsConfigured)
            {
                await vectorStore.EnsureCollectionsExistAsync(stoppingToken);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Chưa thể kết nối tới Qdrant Cloud khi khởi động ứng dụng, sẽ tự động thử lại khi có yêu cầu.");
        }
    }

    private async Task EnqueueUnindexedPublishedBooksAsync(CancellationToken stoppingToken)
    {
        try
        {
            using var scope = _serviceProvider.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

            var unindexedBooks = await db.Books
                .AsNoTracking()
                .Where(b => b.Status == BookStatus.Published && b.LastIndexedAt == null)
                .OrderBy(b => b.CreatedAt)
                .Select(b => new { b.Id, b.Title })
                .ToListAsync(stoppingToken);

            foreach (var b in unindexedBooks)
            {
                await _queue.QueueBookAsync(b.Id, b.Title, stoppingToken);
            }

            if (unindexedBooks.Count > 0)
            {
                _logger.LogInformation("Đã tự động nạp {Count} cuốn sách Published chưa lập chỉ mục vào hàng đợi Channel.", unindexedBooks.Count);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Lỗi xảy ra trong quá trình nạp sách tồn đọng lúc khởi động.");
        }
    }

    private async Task ProcessSingleBookAsync(int bookId, CancellationToken stoppingToken)
    {
        using var scope = _serviceProvider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var vectorStore = scope.ServiceProvider.GetRequiredService<IVectorStoreService>();
        var pdfExtractor = scope.ServiceProvider.GetRequiredService<IPdfTextExtractor>();
        var fileStorage = scope.ServiceProvider.GetRequiredService<FileStorageService>();
        var embeddingGen = scope.ServiceProvider.GetService<IEmbeddingGenerator<string, Embedding<float>>>();

        if (!vectorStore.IsConfigured || embeddingGen == null)
        {
            _logger.LogWarning("Bỏ qua lập chỉ mục sách ID {BookId} vì Vector Store hoặc Embedding Generator chưa được cấu hình.", bookId);
            _queue.FailRunning(bookId, "Hạ tầng Vector DB hoặc Embedding Generator chưa được cấu hình.");
            return;
        }

        var book = await db.Books
            .Include(b => b.BookCategories).ThenInclude(bc => bc.Category)
            .Include(b => b.BookAuthors).ThenInclude(ba => ba.Author)
            .FirstOrDefaultAsync(b => b.Id == bookId, stoppingToken);

        if (book == null)
        {
            _logger.LogWarning("Bỏ qua sách ID {BookId} vì không tồn tại trong CSDL. Dọn vector còn sót (nếu có).", bookId);
            try { await vectorStore.DeleteBookVectorsAsync(bookId, stoppingToken); } catch { /* Best-effort orphan cleanup */ }
            _queue.FailRunning(bookId, "Sách không tồn tại trong CSDL.");
            return;
        }

        if (book.Status != BookStatus.Published)
        {
            _logger.LogInformation("Bỏ qua sách ID {BookId} (\"{Title}\") vì không ở trạng thái Công bố ({Status}).", bookId, book.Title, book.Status);
            try { await vectorStore.DeleteBookVectorsAsync(bookId, stoppingToken); } catch { /* Best-effort cleanup */ }
            _queue.FailRunning(bookId, $"Sách chưa công bố (trạng thái: {book.Status}).");
            return;
        }

        using var bookCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var jobToken = bookCts.Token;
        _queue.SetRunning(book.Id, book.Title, bookCts);

        int totalPages = 0;
        int totalChunks = 0;

        try
        {
            var authors = string.Join(", ", book.BookAuthors.Select(ba => ba.Author.Name));
            var category = book.BookCategories.Any()
                ? string.Join(", ", book.BookCategories.Select(bc => bc.Category.Name))
                : "Không phân loại";

            // Pha 1: Trích xuất PDF và tính toàn bộ embedding trong RAM (tránh ghi nửa vời)
            List<(ExtractedPdfChunk Chunk, ReadOnlyMemory<float> Vector)>? chunkVectors = null;
            if (!string.IsNullOrWhiteSpace(book.PdfPath))
            {
                var (ready, pages, vectors, failReason) = await ExtractAndEmbedPdfAsync(
                    book, pdfExtractor, fileStorage, embeddingGen, jobToken);
                totalPages = pages;
                if (!ready)
                {
                    _queue.FailRunning(book.Id, failReason ?? "Không thể trích xuất PDF.");
                    return;
                }
                chunkVectors = vectors;
            }

            var metaSummary = $"Tiêu đề: {book.Title}. Tác giả: {authors}. Thể loại: {category}. Mô tả: {book.Description}";
            var metaEmbedding = await embeddingGen.GenerateAsync([metaSummary], cancellationToken: jobToken);
            var metaVector = metaEmbedding[0].Vector;

            // Pha 2: Ghi đồng bộ lên Vector Store
            await vectorStore.UpsertBookMetadataAsync(
                bookId: book.Id,
                title: book.Title,
                authors: authors,
                category: category,
                description: book.Description ?? string.Empty,
                status: book.Status,
                vector: metaVector,
                cancellationToken: jobToken
            );

            await vectorStore.DeleteDocumentChunksByBookIdAsync(book.Id, jobToken);
            if (chunkVectors is { Count: > 0 })
            {
                await vectorStore.UpsertDocumentChunksAsync(
                    bookId: book.Id,
                    bookTitle: book.Title,
                    chunkVectors: chunkVectors,
                    cancellationToken: jobToken
                );
                totalChunks = chunkVectors.Count;
            }

            book.LastIndexedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(CancellationToken.None);

            _queue.CompleteRunning(book.Id, totalPages, totalChunks);
            _logger.LogInformation("Hoàn tất lập chỉ mục cho sách \"{Title}\" (ID {BookId}) thành công.", book.Title, book.Id);
        }
        catch (OperationCanceledException)
        {
            var reason = stoppingToken.IsCancellationRequested ? "ứng dụng đang tắt" : "quản trị viên";
            _logger.LogInformation("Tác vụ lập chỉ mục sách ID {BookId} bị dừng bởi {Reason}.", book.Id, reason);
            _queue.CancelRunning(book.Id);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi xảy ra khi xử lý lập chỉ mục cho sách \"{Title}\" (ID {BookId}).", book.Title, book.Id);
            _queue.FailRunning(book.Id, SanitizeErrorMessage(ex));
        }
    }

    private async Task<(bool Ready, int TotalPages, List<(ExtractedPdfChunk Chunk, ReadOnlyMemory<float> Vector)> Vectors, string? FailReason)>
        ExtractAndEmbedPdfAsync(
            Book book,
            IPdfTextExtractor pdfExtractor,
            FileStorageService fileStorage,
            IEmbeddingGenerator<string, Embedding<float>> embeddingGen,
            CancellationToken jobToken)
    {
        var fullPdfPath = fileStorage.GetSafeStorageFullPath(book.PdfPath!);
        if (fullPdfPath == null || !File.Exists(fullPdfPath))
        {
            var msg = $"Không tìm thấy tệp PDF vật lý trên máy chủ tại: {book.PdfPath}";
            _logger.LogError("Sách ID {BookId}: {Message}", book.Id, msg);
            return (false, 0, [], msg);
        }

        var extractResult = await pdfExtractor.ExtractAndChunkPdfAsync(fullPdfPath, jobToken);
        if (!extractResult.Success)
        {
            var msg = $"Lỗi xử lý tài liệu PDF: {extractResult.ErrorMessage}";
            _logger.LogError("Sách ID {BookId}: Không thể bóc tách PDF. Lỗi: {Error}", book.Id, extractResult.ErrorMessage);
            return (false, extractResult.TotalPages, [], msg);
        }

        if (extractResult.Chunks.Count == 0)
        {
            _logger.LogWarning("Sách ID {BookId}: Không có text chunk nào sau bóc tách & OCR. Sẽ xóa các chunk cũ (nếu có).", book.Id);
            return (true, extractResult.TotalPages, [], null);
        }

        if (extractResult.OcrPagesCount > 0)
        {
            _logger.LogInformation("Sách ID {BookId}: Đã bóc tách thành công {OcrPages} trang qua OCR (tổng {TotalPages} trang, {TotalChunks} chunks).",
                book.Id, extractResult.OcrPagesCount, extractResult.TotalPages, extractResult.Chunks.Count);
        }

        _queue.UpdateRunningProgress(0, extractResult.TotalPages, extractResult.Chunks.Count);

        var batchSize = Math.Max(1, _indexingOptions.EmbeddingBatchSize);
        var batchDelayMs = Math.Max(0, _indexingOptions.BatchDelayMs);
        var retryDelaySec = Math.Max(1, _indexingOptions.TransientRetryDelaySeconds);
        var maxRetries = Math.Max(1, _indexingOptions.MaxBatchRetries);

        var chunkVectors = new List<(ExtractedPdfChunk Chunk, ReadOnlyMemory<float> Vector)>(extractResult.Chunks.Count);

        for (int i = 0; i < extractResult.Chunks.Count; i += batchSize)
        {
            jobToken.ThrowIfCancellationRequested();

            var chunkBatch = extractResult.Chunks.Skip(i).Take(batchSize).ToList();
            var texts = chunkBatch.Select(c => $"Sách: {book.Title} (Trang {c.PageNumber}): {c.Text}").ToList();

            int retryAttempts = 0;
            while (true)
            {
                try
                {
                    var embeddings = await embeddingGen.GenerateAsync(texts, cancellationToken: jobToken);
                    for (int k = 0; k < chunkBatch.Count; k++)
                    {
                        chunkVectors.Add((chunkBatch[k], embeddings[k].Vector));
                    }
                    break;
                }
                catch (Exception ex) when (IsTransientError(ex) && retryAttempts < maxRetries)
                {
                    retryAttempts++;
                    _logger.LogWarning("Embedding Generator gặp sự cố tạm thời ({Msg}), tạm dừng {Sec}s trước khi thử lại lô chunks #{Batch} (lần {Retry}/{Max})...",
                        ex.Message, retryDelaySec, (i / batchSize) + 1, retryAttempts, maxRetries);
                    await Task.Delay(TimeSpan.FromSeconds(retryDelaySec), jobToken);
                }
            }

            var processedPages = Math.Min(
                extractResult.TotalPages,
                (int)((double)(i + chunkBatch.Count) / extractResult.Chunks.Count * extractResult.TotalPages));
            _queue.UpdateRunningProgress(processedPages, extractResult.TotalPages, chunkVectors.Count);

            if (batchDelayMs > 0 && i + batchSize < extractResult.Chunks.Count)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(batchDelayMs), jobToken);
            }
        }

        if (chunkVectors.Count != extractResult.Chunks.Count)
        {
            throw new InvalidOperationException($"Số lượng vector không khớp: mong đợi {extractResult.Chunks.Count}, thực tế {chunkVectors.Count}. Hủy cập nhật Qdrant.");
        }

        return (true, extractResult.TotalPages, chunkVectors, null);
    }

    private static string SanitizeErrorMessage(Exception ex)
    {
        var lower = ex.ToString().ToLowerInvariant();

        if (lower.Contains("actively refused it") || lower.Contains("11434") || lower.Contains("connection refused") || lower.Contains("wsaeconnrefused"))
        {
            return "Không thể kết nối dịch vụ AI Ollama (cổng 11434). Vui lòng kiểm tra và khởi động ứng dụng Ollama trên máy chủ.";
        }

        if (lower.Contains("qdrant") || lower.Contains("6333") || lower.Contains("6334") || lower.Contains("grpc"))
        {
            return "Mất kết nối đến cơ sở dữ liệu Vector Qdrant. Vui lòng kiểm tra kết nối mạng Internet hoặc cấu hình Qdrant.";
        }

        if (lower.Contains("pdf") || lower.Contains("corrupted") || lower.Contains("password"))
        {
            return "Tệp tài liệu PDF bị lỗi cấu trúc hoặc được đặt mật khẩu bảo vệ, không thể trích xuất văn bản.";
        }

        if (lower.Contains("timeout") || lower.Contains("taskcanceledexception"))
        {
            return "Hết thời gian chờ phản hồi từ dịch vụ AI (Timeout). Hệ thống đã hủy tác vụ để tránh treo tiến trình.";
        }

        if (ex.Message.Length < 120 && !ex.Message.Contains("SocketException") && !ex.Message.Contains("127.0.0.1"))
        {
            return ex.Message;
        }

        return "Phát sinh sự cố kỹ thuật trong quá trình xử lý tài liệu. Vui lòng kiểm tra log hệ thống.";
    }

    private static bool IsTransientError(Exception ex)
    {
        var msg = ex.Message.ToLowerInvariant();
        return msg.Contains("timeout") ||
               msg.Contains("temporarily unavailable") ||
               msg.Contains("503") ||
               msg.Contains("500") ||
               ex is HttpRequestException ||
               ex is TimeoutException;
    }
}
