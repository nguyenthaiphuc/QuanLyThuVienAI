using System.Text.Json.Serialization;
using QuanLyThuVien.Services.Ai;

namespace QuanLyThuVien.Models.ViewModels;

public class QdrantHealthInfo
{
    [JsonPropertyName("isHealthy")]
    public bool IsHealthy { get; set; }

    [JsonPropertyName("latencyMs")]
    public long LatencyMs { get; set; }

    [JsonPropertyName("chunksCount")]
    public ulong ChunksCount { get; set; }

    [JsonPropertyName("booksCount")]
    public ulong BooksCount { get; set; }

    [JsonPropertyName("collectionName")]
    public string CollectionName { get; set; } = string.Empty;

    [JsonPropertyName("vectorDimensions")]
    public ulong VectorDimensions { get; set; } = 1024;

    [JsonPropertyName("errorMessage")]
    public string? ErrorMessage { get; set; }
}

public class OllamaHealthInfo
{
    [JsonPropertyName("isOnline")]
    public bool IsOnline { get; set; }

    [JsonPropertyName("endpoint")]
    public string Endpoint { get; set; } = string.Empty;

    [JsonPropertyName("model")]
    public string Model { get; set; } = string.Empty;

    [JsonPropertyName("dimensions")]
    public int Dimensions { get; set; } = 1024;

    [JsonPropertyName("errorMessage")]
    public string? ErrorMessage { get; set; }
}

public class GeminiHealthInfo
{
    public bool IsConfigured { get; set; }
    public string ChatModel { get; set; } = string.Empty;
    public string SpeechModel { get; set; } = string.Empty;
    public string EmbeddingModel { get; set; } = string.Empty;
    public string ApiKeyMasked { get; set; } = string.Empty;
}

public sealed record AiConnectionProbeResult(
    bool IsHealthy,
    long LatencyMs,
    string Target,
    string Message);

public sealed record AiConnectionsTestReport(
    AiConnectionProbeResult Gemini,
    AiConnectionProbeResult Qdrant,
    AiConnectionProbeResult Ollama);

public class TesseractHealthInfo
{
    public bool IsReady { get; set; }
    public long VieModelBytes { get; set; }
    public long EngModelBytes { get; set; }
    public string TessdataPath { get; set; } = string.Empty;
}

public class IndexingTaskItemViewModel
{
    public string JobId { get; set; } = string.Empty;
    public int BookId { get; set; }
    public string BookTitle { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string JobType { get; set; } = string.Empty;
    public int? TotalPages { get; set; }
    public int? ProcessedPages { get; set; }
    public int? TotalChunks { get; set; }
    public int RetryCount { get; set; }
    public string? ErrorMessage { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? StartedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
}

public class ChatbotDashboardViewModel
{
    public QdrantHealthInfo Qdrant { get; set; } = new();
    public OllamaHealthInfo Ollama { get; set; } = new();
    public GeminiHealthInfo Gemini { get; set; } = new();
    public TesseractHealthInfo Tesseract { get; set; } = new();

    public bool IsChatbotEnabled { get; set; }
    public string MaintenanceMessage { get; set; } = string.Empty;
    public DateTime? LastUpdatedTime { get; set; }
    public string? LastUpdatedBy { get; set; }

    public int TotalPublishedBooks { get; set; }
    public int TotalIndexedBooks { get; set; }
    public int PendingJobsCount { get; set; }
    public int ProcessingJobsCount { get; set; }
    public int FailedJobsCount { get; set; }

    public List<IndexingTaskItemViewModel> RecentJobs { get; set; } = [];
}

public class ChatbotServicesHealthDto
{
    [JsonPropertyName("ollama")]
    public OllamaHealthInfo Ollama { get; set; } = new();

    [JsonPropertyName("qdrant")]
    public QdrantHealthInfo Qdrant { get; set; } = new();
}

public class ProcessingJobProgressDto
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("bookId")]
    public int BookId { get; set; }

    [JsonPropertyName("bookTitle")]
    public string BookTitle { get; set; } = string.Empty;

    [JsonPropertyName("processedPages")]
    public int? ProcessedPages { get; set; }

    [JsonPropertyName("totalPages")]
    public int? TotalPages { get; set; }

    [JsonPropertyName("totalChunks")]
    public int? TotalChunks { get; set; }

    [JsonPropertyName("startedAt")]
    public DateTime? StartedAt { get; set; }
}

public class IndexingJobLiveItemDto
{
    [JsonPropertyName("jobId")]
    public string JobId { get; set; } = string.Empty;

    [JsonPropertyName("bookId")]
    public int BookId { get; set; }

    [JsonPropertyName("bookTitle")]
    public string BookTitle { get; set; } = string.Empty;

    [JsonPropertyName("jobType")]
    public string JobType { get; set; } = "FULLTEXT";

    [JsonPropertyName("status")]
    public string Status { get; set; } = string.Empty;

    [JsonPropertyName("totalPages")]
    public int? TotalPages { get; set; }

    [JsonPropertyName("processedPages")]
    public int? ProcessedPages { get; set; }

    [JsonPropertyName("totalChunks")]
    public int? TotalChunks { get; set; }

    [JsonPropertyName("retryCount")]
    public int RetryCount { get; set; }

    [JsonPropertyName("errorMessage")]
    public string? ErrorMessage { get; set; }

    [JsonPropertyName("time")]
    public string Time { get; set; } = string.Empty;

    [JsonPropertyName("date")]
    public string Date { get; set; } = string.Empty;
}

public class ChatbotLiveStatusDto
{
    [JsonPropertyName("isChatbotEnabled")]
    public bool IsChatbotEnabled { get; set; }

    [JsonPropertyName("maintenanceMessage")]
    public string MaintenanceMessage { get; set; } = string.Empty;

    [JsonPropertyName("pendingCount")]
    public int PendingCount { get; set; }

    [JsonPropertyName("processingJobsCount")]
    public int ProcessingJobsCount { get; set; }

    [JsonPropertyName("failedJobsCount")]
    public int FailedJobsCount { get; set; }

    [JsonPropertyName("publishedBooksCount")]
    public int PublishedBooksCount { get; set; }

    [JsonPropertyName("indexedBooksCount")]
    public int IndexedBooksCount { get; set; }

    [JsonPropertyName("currentlyRunningBookId")]
    public int? CurrentlyRunningBookId { get; set; }

    [JsonPropertyName("processingJob")]
    public ProcessingJobProgressDto? ProcessingJob { get; set; }

    [JsonPropertyName("recentJobs")]
    public List<IndexingJobLiveItemDto> RecentJobs { get; set; } = [];

    [JsonPropertyName("services")]
    public ChatbotServicesHealthDto Services { get; set; } = new();
}

public class ChatbotWidgetViewModel
{
    public bool IsEnabled { get; set; }
    public string MaintenanceMessage { get; set; } = string.Empty;
    public IReadOnlyList<QuickReplyGroup> QuickReplyGroups { get; set; } = [];
}
