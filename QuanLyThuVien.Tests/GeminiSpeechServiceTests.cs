using System.Reflection;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using QuanLyThuVien.Controllers;
using QuanLyThuVien.Data;
using QuanLyThuVien.Models;
using QuanLyThuVien.Models.Options;
using QuanLyThuVien.Services.Ai;
using Xunit;

namespace QuanLyThuVien.Tests;

public class GeminiSpeechServiceTests : IDisposable
{
    private readonly ApplicationDbContext _db;
    private readonly ChatbotRuntimeState _runtimeState;
    private readonly string _tempDir;

    public GeminiSpeechServiceTests()
    {
        var dbOptions = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase($"GeminiSttTestDb_{Guid.NewGuid()}")
            .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning))
            .Options;
        _db = new ApplicationDbContext(dbOptions);

        _tempDir = Path.Combine(Path.GetTempPath(), $"QltvSttTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);

        var env = new StubEnv { ContentRootPath = _tempDir, WebRootPath = Path.Combine(_tempDir, "wwwroot") };
        var cfg = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["FileStorage:RootPath"] = _tempDir })
            .Build();
        _runtimeState = new ChatbotRuntimeState(env, cfg, NullLogger<ChatbotRuntimeState>.Instance);
    }

    public void Dispose()
    {
        _db.Dispose();
        try
        {
            if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true);
        }
        catch { }
    }

    [Theory]
    [InlineData("audio/webm;codecs=opus", "audio/webm")]
    [InlineData("audio/webm", "audio/webm")]
    [InlineData("AUDIO/MP4", "audio/mp4")]
    [InlineData("audio/x-m4a", "audio/mp4")]
    [InlineData("audio/x-wav", "audio/wav")]
    [InlineData("audio/ogg;codecs=opus", "audio/ogg")]
    [InlineData("audio/mp3", "audio/mp3")]
    [InlineData("audio/mpeg", "audio/mpeg")]
    [InlineData("video/mp4", null)]
    [InlineData("text/plain", null)]
    [InlineData("", null)]
    public void NormalizeAudioMimeType_HandlesCodecsAndRejectsInvalidTypes(string rawMime, string? expected)
    {
        Assert.Equal(expected, GeminiSpeechService.NormalizeAudioMimeType(rawMime));
    }

    [Fact]
    public void ResolveModelId_FallsBackToChatModelUnlessSpeechModelSet()
    {
        var fallbackSvc = new GeminiSpeechService(
            Options.Create(new GeminiOptions { ChatModel = "gemini-3.5-flash-lite", SpeechModel = "" }),
            NullLogger<GeminiSpeechService>.Instance);
        Assert.Equal("gemini-3.5-flash-lite", fallbackSvc.ResolveModelId());

        var overrideSvc = new GeminiSpeechService(
            Options.Create(new GeminiOptions { ChatModel = "gemini-3.5-flash-lite", SpeechModel = "gemini-3.5-transcribe" }),
            NullLogger<GeminiSpeechService>.Instance);
        Assert.Equal("gemini-3.5-transcribe", overrideSvc.ResolveModelId());
    }

    [Fact]
    public async Task TranscribeAsync_ReturnsExplicitValidationErrorsWithoutClientCall()
    {
        var unconfigured = new GeminiSpeechService(
            Options.Create(new GeminiOptions { ApiKey = "" }),
            NullLogger<GeminiSpeechService>.Instance,
            client: null);
        var noKeyRes = await unconfigured.TranscribeAsync([1, 2, 3], "audio/webm");
        Assert.False(noKeyRes.Success);
        Assert.Equal(503, noKeyRes.StatusCode);

        // Even with ApiKey string present, missing SDK Client reports 503 cleanly.
        var noClient = new GeminiSpeechService(
            Options.Create(new GeminiOptions { ApiKey = "test-key", MaxAudioBytes = 10 }),
            NullLogger<GeminiSpeechService>.Instance,
            client: null);
        var noClientRes = await noClient.TranscribeAsync([1, 2, 3], "audio/webm");
        Assert.Equal(503, noClientRes.StatusCode);

        // Real Client check against empty, oversized, and unsupported format before network call
        using var sdkClient = new Google.GenAI.Client(apiKey: "dummy-offline-key");
        var svc = new GeminiSpeechService(
            Options.Create(new GeminiOptions { ApiKey = "dummy-offline-key", MaxAudioBytes = 8 }),
            NullLogger<GeminiSpeechService>.Instance,
            sdkClient);

        var emptyRes = await svc.TranscribeAsync([], "audio/webm");
        Assert.Equal(400, emptyRes.StatusCode);
        Assert.Equal("EMPTY_AUDIO", emptyRes.ErrorCode);

        var tooLargeRes = await svc.TranscribeAsync(new byte[12], "audio/webm");
        Assert.Equal(413, tooLargeRes.StatusCode);
        Assert.Equal("AUDIO_TOO_LARGE", tooLargeRes.ErrorCode);

        var badMimeRes = await svc.TranscribeAsync(new byte[4], "image/png");
        Assert.Equal(400, badMimeRes.StatusCode);
        Assert.Equal("UNSUPPORTED_AUDIO_FORMAT", badMimeRes.ErrorCode);

        using var cancelledCts = new CancellationTokenSource();
        cancelledCts.Cancel();
        var cancelledRes = await svc.TranscribeAsync([1, 2, 3], "audio/wav", cancellationToken: cancelledCts.Token);
        Assert.False(cancelledRes.Success);
        Assert.Equal(499, cancelledRes.StatusCode);
        Assert.Equal("CLIENT_CANCELLED", cancelledRes.ErrorCode);
    }

    [Fact]
    public async Task TranscribeAudio_EnforcesKillSwitchRateLimitAndSizeBeforeCallingSpeechService()
    {
        var method = typeof(ChatController).GetMethod(nameof(ChatController.TranscribeAudio));
        Assert.NotNull(method);
        var rateAttr = method!.GetCustomAttribute<EnableRateLimitingAttribute>();
        Assert.Equal("ChatTranscribeLimiter", rateAttr?.PolicyName);
        var limitAttr = method.GetCustomAttribute<RequestSizeLimitAttribute>();
        Assert.NotNull(limitAttr);

        var stubSpeech = new RecordingStubSpeechService(new SpeechTranscriptionResult(true, "Xin chào"));
        var tools = new LibraryAiTools(_db, null!, null!, NullLogger<LibraryAiTools>.Instance);
        var opts = Options.Create(new GeminiOptions { ApiKey = "valid-key", MaxAudioBytes = 16 });
        var controller = new ChatController(tools, opts, NullLogger<ChatController>.Instance, null, _runtimeState, stubSpeech);

        // 1. Kill switch blocks transcription with 503
        _runtimeState.SetState(false, "Đang bảo trì STT", "Admin");
        var maintenanceRes = Assert.IsType<ObjectResult>(await controller.TranscribeAudio(MakeFormFile([1, 2, 3], "audio/webm")));
        Assert.Equal(503, maintenanceRes.StatusCode);
        Assert.Equal(0, stubSpeech.CallCount);

        // 2. Oversize payload blocked at controller boundary with 413
        _runtimeState.SetState(true, null, "Admin");
        var oversizeRes = Assert.IsType<ObjectResult>(await controller.TranscribeAudio(MakeFormFile(new byte[32], "audio/webm")));
        Assert.Equal(413, oversizeRes.StatusCode);
        Assert.Equal(0, stubSpeech.CallCount);

        // 3. Empty file rejected with 400
        var missingRes = Assert.IsType<BadRequestObjectResult>(await controller.TranscribeAudio(null));
        Assert.Equal(400, missingRes.StatusCode);
    }

    [Fact]
    public async Task TranscribeAudio_PassesOnlyPublishedBookTitleAndHandlesSuccessOrRateLimit()
    {
        _db.Books.AddRange(
            new Book
            {
                Id = 10,
                Title = "Kiến trúc Microservices thực chiến",
                Description = "Published book",
                Status = BookStatus.Published,
                PdfPath = "a.pdf"
            },
            new Book
            {
                Id = 11,
                Title = "Tài liệu nội bộ chưa duyệt",
                Description = "Draft",
                Status = BookStatus.Draft,
                PdfPath = "b.pdf"
            });
        await _db.SaveChangesAsync();

        var stubSpeech = new RecordingStubSpeechService(
            new SpeechTranscriptionResult(true, "Giải thích chương 2 giúp tôi"));
        var tools = new LibraryAiTools(_db, null!, null!, NullLogger<LibraryAiTools>.Instance);
        var opts = Options.Create(new GeminiOptions { ApiKey = "valid-key", MaxAudioBytes = 1024 });
        var controller = new ChatController(tools, opts, NullLogger<ChatController>.Instance, null, _runtimeState, stubSpeech);

        // Octet-stream fallback picks form mimeType & passes published book title
        var okObj = Assert.IsType<ObjectResult>(await controller.TranscribeAudio(
            MakeFormFile([10, 20, 30], "application/octet-stream"),
            bookId: 10,
            mimeType: "audio/webm;codecs=opus"));
        Assert.Equal(200, okObj.StatusCode);
        Assert.Equal("Kiến trúc Microservices thực chiến", stubSpeech.LastBookTitle);
        Assert.Equal("audio/webm;codecs=opus", stubSpeech.LastMimeType);

        using var okDoc = JsonDocument.Parse(JsonSerializer.Serialize(okObj.Value));
        Assert.True(okDoc.RootElement.GetProperty("success").GetBoolean());
        Assert.Equal("Giải thích chương 2 giúp tôi", okDoc.RootElement.GetProperty("text").GetString());

        // Unpublished bookId must NOT leak title into STT prompt context
        stubSpeech.NextResult = new SpeechTranscriptionResult(false, "", "GEMINI_RATE_LIMIT", "Quá giới hạn RPM", 429);
        var rateLimited = Assert.IsType<ObjectResult>(await controller.TranscribeAudio(
            MakeFormFile([10, 20, 30], "audio/mp4"),
            bookId: 11));
        Assert.Equal(429, rateLimited.StatusCode);
        Assert.Null(stubSpeech.LastBookTitle);

        // Client abort during in-flight transcription returns 499 cleanly without throwing OperationCanceledException
        var abortingController = new ChatController(
            tools,
            opts,
            NullLogger<ChatController>.Instance,
            null,
            _runtimeState,
            new ThrowingCancelSpeechService());
        var cancelObj = Assert.IsType<ObjectResult>(await abortingController.TranscribeAudio(
            MakeFormFile([10, 20, 30], "audio/webm")));
        Assert.Equal(499, cancelObj.StatusCode);
    }

    private sealed class ThrowingCancelSpeechService : IGeminiSpeechService
    {
        public Task<SpeechTranscriptionResult> TranscribeAsync(
            byte[] audioBytes,
            string? rawMimeType,
            string? bookContextTitle = null,
            CancellationToken cancellationToken = default)
        {
            throw new TaskCanceledException("Aborted by client");
        }
    }

    private static IFormFile MakeFormFile(byte[] bytes, string contentType)
    {
        var stream = new MemoryStream(bytes);
        return new FormFile(stream, 0, bytes.Length, "audio", "clip.webm")
        {
            Headers = new HeaderDictionary(),
            ContentType = contentType
        };
    }

    private sealed class RecordingStubSpeechService(SpeechTranscriptionResult nextResult) : IGeminiSpeechService
    {
        public SpeechTranscriptionResult NextResult { get; set; } = nextResult;
        public int CallCount { get; private set; }
        public string? LastMimeType { get; private set; }
        public string? LastBookTitle { get; private set; }

        public Task<SpeechTranscriptionResult> TranscribeAsync(
            byte[] audioBytes,
            string? rawMimeType,
            string? bookContextTitle = null,
            CancellationToken cancellationToken = default)
        {
            CallCount++;
            LastMimeType = rawMimeType;
            LastBookTitle = bookContextTitle;
            return Task.FromResult(NextResult);
        }
    }

    private sealed class StubEnv : IWebHostEnvironment
    {
        public string WebRootPath { get; set; } = string.Empty;
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string ApplicationName { get; set; } = "QuanLyThuVien";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public string ContentRootPath { get; set; } = string.Empty;
        public string EnvironmentName { get; set; } = "Testing";
    }
}
