using System.Diagnostics;
using Google.GenAI;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using QuanLyThuVien.Common;
using QuanLyThuVien.Data;
using QuanLyThuVien.Models;
using QuanLyThuVien.Models.Options;
using QuanLyThuVien.Models.ViewModels;

namespace QuanLyThuVien.Services.Ai;

public class ChatbotAdminService : IChatbotAdminService
{
    private const string HealthCacheKey = "ChatbotAdminService:ServicesHealth";

    private readonly ApplicationDbContext _context;
    private readonly IVectorStoreService _vectorStore;
    private readonly IIndexingQueue _indexingQueue;
    private readonly IChatbotRuntimeState _runtimeState;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly GeminiOptions _geminiOptions;
    private readonly OllamaOptions _ollamaOptions;
    private readonly IOptionsMonitor<GeminiOptions>? _geminiMonitor;
    private readonly IOptionsMonitor<OllamaOptions>? _ollamaMonitor;
    private readonly ILogger<ChatbotAdminService> _logger;
    private readonly IMemoryCache _memoryCache;
    private readonly IPdfTextExtractor? _pdfExtractor;
    private readonly SemaphoreSlim _healthCheckLock = new(1, 1);

    private GeminiOptions CurrentGeminiOptions => _geminiMonitor?.CurrentValue ?? _geminiOptions;
    private OllamaOptions CurrentOllamaOptions => _ollamaMonitor?.CurrentValue ?? _ollamaOptions;

    private sealed record CachedServicesHealth(ChatbotServicesHealthDto Payload, DateTime CachedAtUtc);

    public ChatbotAdminService(
        ApplicationDbContext context,
        IVectorStoreService vectorStore,
        IIndexingQueue indexingQueue,
        IChatbotRuntimeState runtimeState,
        IHttpClientFactory httpClientFactory,
        IOptions<GeminiOptions> geminiOptions,
        IOptions<OllamaOptions> ollamaOptions,
        ILogger<ChatbotAdminService> logger,
        IMemoryCache? memoryCache = null,
        IPdfTextExtractor? pdfExtractor = null,
        IOptionsMonitor<GeminiOptions>? geminiMonitor = null,
        IOptionsMonitor<OllamaOptions>? ollamaMonitor = null)
    {
        _context = context;
        _vectorStore = vectorStore;
        _indexingQueue = indexingQueue;
        _runtimeState = runtimeState;
        _httpClientFactory = httpClientFactory;
        _geminiOptions = geminiOptions.Value;
        _ollamaOptions = ollamaOptions.Value;
        _logger = logger;
        _memoryCache = memoryCache ?? new MemoryCache(new MemoryCacheOptions());
        _pdfExtractor = pdfExtractor;
        _geminiMonitor = geminiMonitor;
        _ollamaMonitor = ollamaMonitor;
    }

    private (string Endpoint, string EmbeddingModel) ResolveOllamaSettings()
    {
        var opts = CurrentOllamaOptions;
        var endpoint = string.IsNullOrWhiteSpace(opts.Endpoint) ? "http://127.0.0.1:11434" : opts.Endpoint.Trim().TrimEnd('/');
        var model = string.IsNullOrWhiteSpace(opts.EmbeddingModel) ? "bge-m3" : opts.EmbeddingModel.Trim();
        return (endpoint, model);
    }

    private async Task<(bool IsOnline, string? ErrorMessage)> PingOllamaAsync(TimeSpan timeout)
    {
        var (endpoint, _) = ResolveOllamaSettings();
        try
        {
            var pingUrl = endpoint.Replace("localhost", "127.0.0.1").TrimEnd('/');
            var http = _httpClientFactory.CreateClient();
            http.Timeout = timeout;
            var res = await http.GetAsync(pingUrl);
            if (res.IsSuccessStatusCode)
            {
                return (true, null);
            }

            return (false, $"Ollama phản hồi mã trạng thái {(int)res.StatusCode}.");
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Không thể kết nối kiểm tra Ollama tại {Endpoint}: {Error}", endpoint, ex.Message);
            return (false, "Chưa khởi động dịch vụ Ollama (không thể kết nối cổng 11434). Vui lòng chạy lệnh 'ollama serve' trên máy chủ.");
        }
    }

    public async Task<ChatbotDashboardViewModel> GetDashboardViewModelAsync()
    {
        var vm = new ChatbotDashboardViewModel();
        var (ollamaEndpoint, ollamaModel) = ResolveOllamaSettings();
        var geminiOpts = CurrentGeminiOptions;

        var (qdrantHealthy, qdrantLatency, chunksCount, booksCount, qdrantErr) = await _vectorStore.CheckHealthAsync();
        vm.Qdrant = new QdrantHealthInfo
        {
            IsHealthy = qdrantHealthy,
            LatencyMs = qdrantLatency,
            ChunksCount = chunksCount,
            BooksCount = booksCount,
            CollectionName = _vectorStore.ChunksCollectionName,
            VectorDimensions = _vectorStore.VectorDimensions,
            ErrorMessage = qdrantErr
        };

        var (isOllamaOnline, ollamaError) = await PingOllamaAsync(TimeSpan.FromSeconds(3));
        vm.Ollama = new OllamaHealthInfo
        {
            IsOnline = isOllamaOnline,
            Endpoint = ollamaEndpoint,
            Model = ollamaModel,
            Dimensions = (int)_vectorStore.VectorDimensions,
            ErrorMessage = ollamaError
        };

        var geminiKey = geminiOpts.ApiKey?.Trim() ?? string.Empty;
        var chatModel = string.IsNullOrWhiteSpace(geminiOpts.ChatModel) ? "gemini-3.5-flash-lite" : geminiOpts.ChatModel.Trim();
        var speechModel = string.IsNullOrWhiteSpace(geminiOpts.SpeechModel) ? chatModel : geminiOpts.SpeechModel.Trim();

        vm.Gemini = new GeminiHealthInfo
        {
            IsConfigured = !string.IsNullOrWhiteSpace(geminiKey),
            ChatModel = chatModel,
            SpeechModel = speechModel,
            EmbeddingModel = $"{ollamaModel} (Ollama Local)",
            ApiKeyMasked = MaskApiKey(geminiKey)
        };

        var tessdataPath = _pdfExtractor?.TessdataPath
            ?? Path.Combine(AppContext.BaseDirectory, "Storage", "tessdata");
        var viePath = Path.Combine(tessdataPath, "vie.traineddata");
        var engPath = Path.Combine(tessdataPath, "eng.traineddata");

        long vieBytes = File.Exists(viePath) ? new FileInfo(viePath).Length : 0;
        long engBytes = File.Exists(engPath) ? new FileInfo(engPath).Length : 0;

        vm.Tesseract = new TesseractHealthInfo
        {
            IsReady = vieBytes > 0 && engBytes > 0,
            VieModelBytes = vieBytes,
            EngModelBytes = engBytes,
            TessdataPath = tessdataPath
        };

        vm.IsChatbotEnabled = _runtimeState.IsEnabled;
        vm.MaintenanceMessage = _runtimeState.MaintenanceMessage;
        vm.LastUpdatedTime = _runtimeState.UpdatedAt;
        vm.LastUpdatedBy = _runtimeState.UpdatedBy;

        vm.TotalPublishedBooks = await _context.Books.CountAsync(b => b.Status == BookStatus.Published);
        vm.TotalIndexedBooks = await _context.Books.CountAsync(b => b.Status == BookStatus.Published && b.LastIndexedAt != null);

        vm.PendingJobsCount = _indexingQueue.PendingCount;
        vm.ProcessingJobsCount = _indexingQueue.CurrentlyRunningBookId != null ? 1 : 0;
        vm.FailedJobsCount = _indexingQueue.GetRecentHistory().Count(j => j.Status == "FAILED");

        var recentHistory = _indexingQueue.GetRecentHistory();
        vm.RecentJobs = recentHistory.Select(j => new IndexingTaskItemViewModel
        {
            JobId = j.Id,
            BookId = j.BookId,
            BookTitle = j.BookTitle,
            Status = j.Status,
            JobType = "FULLTEXT",
            TotalPages = j.TotalPages,
            ProcessedPages = j.ProcessedPages,
            TotalChunks = j.TotalChunks,
            RetryCount = j.RetryCount,
            ErrorMessage = j.ErrorMessage,
            CreatedAt = j.CreatedAt,
            StartedAt = j.StartedAt,
            CompletedAt = j.CompletedAt
        }).ToList();

        return vm;
    }

    private async Task<(bool IsReady, string? ErrorMessage)> CheckAiPrerequisitesAsync()
    {
        var (isOllamaOnline, _) = await PingOllamaAsync(TimeSpan.FromSeconds(3));
        if (!isOllamaOnline)
        {
            return (false, "Không thể bắt đầu lập chỉ mục: Dịch vụ AI Ollama (cổng 11434) chưa được khởi động. Vui lòng mở Ollama hoặc chạy lệnh 'ollama serve' trên máy chủ trước khi thực hiện.");
        }

        var (qdrantHealthy, _, _, _, _) = await _vectorStore.CheckHealthAsync();
        if (!qdrantHealthy)
        {
            return (false, "Không thể bắt đầu lập chỉ mục: Không thể kết nối đến cơ sở dữ liệu Vector Qdrant. Vui lòng kiểm tra kết nối mạng Internet hoặc cụm Qdrant Cloud trước.");
        }

        return (true, null);
    }

    private async Task<(int RemovedMetadataCount, int RemovedChunkBooksCount)> PruneOrphanQdrantVectorsAsync()
    {
        var publishedIds = (await _context.Books
            .AsNoTracking()
            .Where(b => b.Status == BookStatus.Published)
            .Select(b => b.Id)
            .ToListAsync())
            .ToHashSet();

        var pruned = await _vectorStore.PruneStaleVectorsAsync(publishedIds);
        if (pruned.RemovedMetadataCount > 0 || pruned.RemovedChunkBooksCount > 0)
        {
            _memoryCache.Remove(HealthCacheKey);
        }

        return pruned;
    }

    public async Task<ServiceResult> SyncIncrementalAsync()
    {
        var prereq = await CheckAiPrerequisitesAsync();
        if (!prereq.IsReady)
        {
            return ServiceResult.Fail(prereq.ErrorMessage!);
        }

        int removedMeta;
        int removedChunkBooks;
        try
        {
            (removedMeta, removedChunkBooks) = await PruneOrphanQdrantVectorsAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi khi đối soát và dọn vector mồ côi trên Qdrant trong SyncIncrementalAsync.");
            return ServiceResult.Fail("Không thể đối soát dữ liệu vector trên Qdrant lúc này. Vui lòng thử lại sau.");
        }

        var cleanedNote = (removedMeta > 0 || removedChunkBooks > 0)
            ? $" Đã tự động dọn {removedMeta} metadata và {removedChunkBooks} đầu sách chunks mồ côi trên Qdrant."
            : string.Empty;

        var booksToSync = await _context.Books
            .AsNoTracking()
            .Where(b => b.Status == BookStatus.Published &&
                       (b.LastIndexedAt == null || (b.UpdatedAt != null && b.UpdatedAt > b.LastIndexedAt)))
            .OrderBy(b => b.CreatedAt)
            .Select(b => new { b.Id, b.Title })
            .ToListAsync();

        var queuedCount = 0;
        var skippedCount = 0;

        foreach (var book in booksToSync)
        {
            if (await _indexingQueue.QueueBookAsync(book.Id, book.Title))
            {
                queuedCount++;
            }
            else
            {
                skippedCount++;
            }
        }

        var totalPublished = await _context.Books.CountAsync(b => b.Status == BookStatus.Published);

        if (queuedCount > 0)
        {
            return ServiceResult.Ok($"Đã phát hiện và nạp {queuedCount} cuốn sách có dữ liệu mới/thay đổi vào hàng đợi lập chỉ mục AI. (Đã bỏ qua {skippedCount} cuốn đang chờ trong hàng đợi).{cleanedNote}");
        }

        return ServiceResult.Ok($"Dữ liệu đã đồng bộ mới nhất! Toàn bộ {totalPublished} cuốn sách đã công bố đều đang ở trạng thái chuẩn, không phát hiện thay đổi nào.{cleanedNote}");
    }

    public async Task<ServiceResult> SyncForceAllAsync(bool confirm)
    {
        if (!confirm)
        {
            return ServiceResult.Fail("Vui lòng tích vào ô xác nhận trước khi thực hiện đồng bộ lại toàn bộ thư viện.");
        }

        var prereq = await CheckAiPrerequisitesAsync();
        if (!prereq.IsReady)
        {
            return ServiceResult.Fail(prereq.ErrorMessage!);
        }

        int removedMeta;
        int removedChunkBooks;
        try
        {
            (removedMeta, removedChunkBooks) = await PruneOrphanQdrantVectorsAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi khi đối soát và dọn vector mồ côi trên Qdrant trong SyncForceAllAsync.");
            return ServiceResult.Fail("Không thể đối soát dữ liệu vector trên Qdrant lúc này. Vui lòng thử lại sau.");
        }

        var cleanedNote = (removedMeta > 0 || removedChunkBooks > 0)
            ? $" Đã tự động dọn {removedMeta} metadata và {removedChunkBooks} đầu sách chunks mồ côi trên Qdrant."
            : string.Empty;

        var publishedBooks = await _context.Books
            .AsNoTracking()
            .Where(b => b.Status == BookStatus.Published)
            .OrderBy(b => b.CreatedAt)
            .Select(b => new { b.Id, b.Title })
            .ToListAsync();

        int queuedCount = 0;
        foreach (var book in publishedBooks)
        {
            if (await _indexingQueue.QueueBookAsync(book.Id, book.Title))
            {
                queuedCount++;
            }
        }

        return ServiceResult.Ok($"Đã nạp {queuedCount} cuốn sách vào hàng đợi lập chỉ mục toàn bộ.{cleanedNote}");
    }

    public async Task<ServiceResult> SyncSingleBookAsync(int bookId)
    {
        var prereq = await CheckAiPrerequisitesAsync();
        if (!prereq.IsReady)
        {
            return ServiceResult.Fail(prereq.ErrorMessage!);
        }

        var book = await _context.Books
            .AsNoTracking()
            .FirstOrDefaultAsync(b => b.Id == bookId);
        if (book == null)
        {
            return ServiceResult.Fail("Không tìm thấy cuốn sách yêu cầu.");
        }

        if (book.Status != BookStatus.Published)
        {
            return ServiceResult.Fail("Chỉ có thể lập chỉ mục AI cho sách đang ở trạng thái 'Công bố' (Published).");
        }

        if (!await _indexingQueue.QueueBookAsync(book.Id, book.Title))
        {
            return ServiceResult.Fail($"Cuốn sách \"{book.Title}\" hiện đã có tác vụ đang chờ hoặc đang xử lý trong hàng đợi.");
        }

        return ServiceResult.Ok($"Đã nạp cuốn sách \"{book.Title}\" vào hàng đợi lập chỉ mục AI.");
    }

    public ServiceResult CancelPendingJobs(bool cancelRunning)
    {
        var cancelledCount = _indexingQueue.CancelPending();

        bool runningCancelled = false;
        if (cancelRunning)
        {
            runningCancelled = _indexingQueue.CancelCurrentRunning();
        }

        var msg = $"Đã hủy {cancelledCount} tác vụ đang chờ trong hàng đợi.";
        if (runningCancelled)
        {
            msg += " Đã gửi tín hiệu dừng tác vụ đang chạy.";
        }

        return ServiceResult.Ok(msg);
    }

    private async Task<ChatbotServicesHealthDto> CheckServicesHealthAsync(bool forceRefresh = false)
    {
        if (!forceRefresh
            && _memoryCache.TryGetValue(HealthCacheKey, out CachedServicesHealth? cached)
            && cached != null
            && (DateTime.UtcNow - cached.CachedAtUtc).TotalSeconds < 4)
        {
            return cached.Payload;
        }

        await _healthCheckLock.WaitAsync();
        try
        {
            if (!forceRefresh
                && _memoryCache.TryGetValue(HealthCacheKey, out CachedServicesHealth? innerCached)
                && innerCached != null
                && (DateTime.UtcNow - innerCached.CachedAtUtc).TotalSeconds < 4)
            {
                return innerCached.Payload;
            }

            var (qdrantHealthy, qdrantLatency, chunksCount, booksCount, qdrantErr) = await _vectorStore.CheckHealthAsync();
            var (isOllamaOnline, ollamaError) = await PingOllamaAsync(TimeSpan.FromSeconds(2));
            var (ollamaEndpoint, ollamaModel) = ResolveOllamaSettings();

            var result = new ChatbotServicesHealthDto
            {
                Ollama = new OllamaHealthInfo
                {
                    IsOnline = isOllamaOnline,
                    Endpoint = ollamaEndpoint,
                    Model = ollamaModel,
                    Dimensions = (int)_vectorStore.VectorDimensions,
                    ErrorMessage = ollamaError
                },
                Qdrant = new QdrantHealthInfo
                {
                    IsHealthy = qdrantHealthy,
                    LatencyMs = qdrantLatency,
                    ChunksCount = chunksCount,
                    BooksCount = booksCount,
                    CollectionName = _vectorStore.ChunksCollectionName,
                    VectorDimensions = _vectorStore.VectorDimensions,
                    ErrorMessage = qdrantErr
                }
            };

            _memoryCache.Set(HealthCacheKey, new CachedServicesHealth(result, DateTime.UtcNow), TimeSpan.FromSeconds(10));
            return result;
        }
        finally
        {
            _healthCheckLock.Release();
        }
    }

    public async Task<ChatbotLiveStatusDto> GetLiveStatusAsync(bool checkHealth = false)
    {
        var history = _indexingQueue.GetRecentHistory();
        var running = history.FirstOrDefault(h => h.Status == "PROCESSING");

        ChatbotServicesHealthDto services;
        if (checkHealth
            || !_memoryCache.TryGetValue(HealthCacheKey, out CachedServicesHealth? cached)
            || cached == null
            || (DateTime.UtcNow - cached.CachedAtUtc).TotalSeconds > 8)
        {
            services = await CheckServicesHealthAsync(checkHealth);
        }
        else
        {
            services = cached.Payload;
        }

        var recentJobs = history.Take(20).Select(j => new IndexingJobLiveItemDto
        {
            JobId = j.Id,
            BookId = j.BookId,
            BookTitle = j.BookTitle,
            JobType = "FULLTEXT",
            Status = j.Status,
            TotalPages = j.TotalPages,
            ProcessedPages = j.ProcessedPages,
            TotalChunks = j.TotalChunks,
            RetryCount = j.RetryCount,
            ErrorMessage = j.ErrorMessage,
            Time = j.CreatedAt.ToLocalTime().ToString("HH:mm:ss"),
            Date = j.CreatedAt.ToLocalTime().ToString("dd/MM/yyyy")
        }).ToList();

        var publishedCount = await _context.Books.CountAsync(b => b.Status == BookStatus.Published);
        var indexedCount = await _context.Books.CountAsync(b => b.Status == BookStatus.Published && b.LastIndexedAt != null);
        var failedCount = history.Count(j => j.Status == "FAILED");

        return new ChatbotLiveStatusDto
        {
            IsChatbotEnabled = _runtimeState.IsEnabled,
            MaintenanceMessage = _runtimeState.MaintenanceMessage,
            PendingCount = _indexingQueue.PendingCount,
            ProcessingJobsCount = running != null ? 1 : 0,
            FailedJobsCount = failedCount,
            PublishedBooksCount = publishedCount,
            IndexedBooksCount = indexedCount,
            CurrentlyRunningBookId = _indexingQueue.CurrentlyRunningBookId,
            ProcessingJob = running == null ? null : new ProcessingJobProgressDto
            {
                Id = running.Id,
                BookId = running.BookId,
                BookTitle = running.BookTitle,
                ProcessedPages = running.ProcessedPages,
                TotalPages = running.TotalPages,
                TotalChunks = running.TotalChunks,
                StartedAt = running.StartedAt
            },
            RecentJobs = recentJobs,
            Services = services
        };
    }

    public void ToggleKillSwitch(bool isEnabled, string? maintenanceMessage, string? updatedBy)
    {
        _runtimeState.SetState(isEnabled, maintenanceMessage, updatedBy);
    }

    public async Task<AiConnectionsTestReport> TestAiConnectionsAsync(CancellationToken cancellationToken = default)
    {
        var geminiOpts = CurrentGeminiOptions;
        var geminiKey = geminiOpts.ApiKey?.Trim() ?? string.Empty;
        var chatModel = string.IsNullOrWhiteSpace(geminiOpts.ChatModel) ? "gemini-3.5-flash-lite" : geminiOpts.ChatModel.Trim();
        var (ollamaEndpoint, ollamaModel) = ResolveOllamaSettings();

        // 1. Kiểm tra Gemini Chat API
        AiConnectionProbeResult geminiProbe;
        if (string.IsNullOrWhiteSpace(geminiKey))
        {
            geminiProbe = new AiConnectionProbeResult(false, 0, chatModel, "Chưa cấu hình Gemini API Key.");
        }
        else
        {
            var gSw = Stopwatch.StartNew();
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                cts.CancelAfter(TimeSpan.FromSeconds(10));
                using var client = new Client(apiKey: geminiKey).AsIChatClient(chatModel);
                var resp = await client.GetResponseAsync(
                    [new ChatMessage(ChatRole.User, "Ping. Reply OK.")],
                    new ChatOptions { MaxOutputTokens = 8, Temperature = 0f },
                    cts.Token);
                gSw.Stop();
                geminiProbe = new AiConnectionProbeResult(true, gSw.ElapsedMilliseconds, chatModel, $"Kết nối thành công ({gSw.ElapsedMilliseconds} ms).");
            }
            catch (Exception ex)
            {
                gSw.Stop();
                _logger.LogWarning(ex, "Kiểm tra kết nối Gemini thất bại.");
                geminiProbe = new AiConnectionProbeResult(false, gSw.ElapsedMilliseconds, chatModel, $"Lỗi: {ex.Message}");
            }
        }

        // 2. Kiểm tra Qdrant Cloud
        var (qOk, qMs, qChunks, qBooks, qErr) = await _vectorStore.CheckHealthAsync(cancellationToken);
        var qdrantProbe = new AiConnectionProbeResult(
            qOk,
            qMs,
            _vectorStore.ChunksCollectionName,
            qOk ? $"Kết nối thành công ({qMs} ms) — {qBooks} metadata, {qChunks:N0} chunks." : (qErr ?? "Không thể kết nối Qdrant."));

        // 3. Kiểm tra Ollama Local
        var oSw = Stopwatch.StartNew();
        var (oOk, oErr) = await PingOllamaAsync(TimeSpan.FromSeconds(3));
        oSw.Stop();
        var ollamaProbe = new AiConnectionProbeResult(
            oOk,
            oSw.ElapsedMilliseconds,
            $"{ollamaModel} @ {ollamaEndpoint}",
            oOk ? $"Đang hoạt động ({oSw.ElapsedMilliseconds} ms)." : (oErr ?? "Ollama chưa chạy."));

        return new AiConnectionsTestReport(geminiProbe, qdrantProbe, ollamaProbe);
    }

    private static string MaskApiKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return "(Chưa cấu hình)";
        if (key.Length <= 8) return "********";
        return $"{key[..4]}...{key[^4..]}";
    }
}
