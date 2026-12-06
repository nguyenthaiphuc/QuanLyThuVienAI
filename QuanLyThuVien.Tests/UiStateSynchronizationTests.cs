using System.Security.Claims;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using QuanLyThuVien.Areas.Admin.Controllers;
using QuanLyThuVien.Controllers;
using QuanLyThuVien.Data;
using QuanLyThuVien.Models;
using QuanLyThuVien.Common;
using QuanLyThuVien.Models.Options;
using QuanLyThuVien.Models.ViewModels;
using QuanLyThuVien.Services.Ai;
using QuanLyThuVien.Services.Infrastructure;
using QuanLyThuVien.Services.Library;
using Xunit;

namespace QuanLyThuVien.Tests;

public class UiStateSynchronizationTests : IDisposable
{
    private readonly ApplicationDbContext _db;
    private readonly ChatbotRuntimeState _runtimeState;
    private readonly IndexingQueue _indexingQueue;
    private readonly string _testTempDir;

    public UiStateSynchronizationTests()
    {
        var dbOptions = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(databaseName: $"UiStateSyncTestDb_{Guid.NewGuid()}")
            .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning))
            .Options;

        _db = new ApplicationDbContext(dbOptions);

        _testTempDir = Path.Combine(Path.GetTempPath(), $"QltvUiSync_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_testTempDir);

        var env = new TestWebHostEnvironment
        {
            ContentRootPath = _testTempDir,
            WebRootPath = Path.Combine(_testTempDir, "wwwroot")
        };

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["FileStorage:RootPath"] = _testTempDir
            })
            .Build();

        _runtimeState = new ChatbotRuntimeState(env, config, NullLogger<ChatbotRuntimeState>.Instance);
        _indexingQueue = new IndexingQueue();
    }

    public void Dispose()
    {
        _db.Dispose();
        try
        {
            if (Directory.Exists(_testTempDir))
            {
                Directory.Delete(_testTempDir, true);
            }
        }
        catch { }
    }

    [Fact]
    public void ChatController_GetChatStatus_ReflectsKillSwitchAndAiAvailability()
    {
        // 1. Chatbot ban đầu đang BẬT
        var geminiOpts = Options.Create(new GeminiOptions { ApiKey = "fake-valid-key" });
        var dummyChatClient = new DummyChatClient();
        var tools = new LibraryAiTools(_db, null!, null!, NullLogger<LibraryAiTools>.Instance);

        var controller = new ChatController(
            tools,
            geminiOpts,
            NullLogger<ChatController>.Instance,
            dummyChatClient,
            _runtimeState);

        var result = controller.GetChatStatus() as OkObjectResult;
        Assert.NotNull(result);

        var json = System.Text.Json.JsonSerializer.Serialize(result.Value);
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        var root = doc.RootElement;

        Assert.True(root.GetProperty("isEnabled").GetBoolean());
        Assert.False(root.GetProperty("isKillSwitchOn").GetBoolean());

        // 2. Tắt Chatbot thông qua Kill Switch (mô phỏng Admin thao tác)
        _runtimeState.SetState(false, "Đang bảo trì hạ tầng", "AdminTester");

        var updatedResult = controller.GetChatStatus() as OkObjectResult;
        Assert.NotNull(updatedResult);

        var updatedJson = System.Text.Json.JsonSerializer.Serialize(updatedResult.Value);
        using var updatedDoc = System.Text.Json.JsonDocument.Parse(updatedJson);
        var updatedRoot = updatedDoc.RootElement;

        Assert.False(updatedRoot.GetProperty("isEnabled").GetBoolean());
        Assert.True(updatedRoot.GetProperty("isKillSwitchOn").GetBoolean());
        Assert.Equal("Đang bảo trì hạ tầng", updatedRoot.GetProperty("maintenanceMessage").GetString());
    }

    [Fact]
    public async Task ChatbotAdminService_GetLiveStatusAsync_ProvidesServicesAndRecentJobs()
    {
        var vectorStore = new StubVectorStoreService();
        var httpFactory = new SimpleHttpClientFactory(new MockHttpMessageHandler(System.Net.HttpStatusCode.OK));

        var geminiOpts = Options.Create(new GeminiOptions { ApiKey = "fake-key" });
        var ollamaOpts = Options.Create(new OllamaOptions { Endpoint = "http://127.0.0.1:11434", EmbeddingModel = "bge-m3" });

        var adminService = new ChatbotAdminService(
            _db,
            vectorStore,
            _indexingQueue,
            _runtimeState,
            httpFactory,
            geminiOpts,
            ollamaOpts,
            NullLogger<ChatbotAdminService>.Instance);

        await _indexingQueue.QueueBookAsync(101, "Sách Kiểm Thử Đồng Bộ");

        ChatbotLiveStatusDto liveStatus = await adminService.GetLiveStatusAsync(checkHealth: true);
        Assert.NotNull(liveStatus);
        Assert.Equal(1, liveStatus.PendingCount);
        Assert.True(liveStatus.Services.Ollama.IsOnline);
        Assert.True(liveStatus.Services.Qdrant.IsHealthy);
        Assert.Single(liveStatus.RecentJobs);
        Assert.Equal(101, liveStatus.RecentJobs[0].BookId);
        Assert.Equal("PENDING", liveStatus.RecentJobs[0].Status);

        var json = System.Text.Json.JsonSerializer.Serialize(liveStatus);
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        var root = doc.RootElement;

        Assert.Equal(1, root.GetProperty("pendingCount").GetInt32());
        Assert.True(root.TryGetProperty("services", out var servicesElem));
        Assert.True(servicesElem.TryGetProperty("ollama", out var ollamaElem));
        Assert.True(ollamaElem.GetProperty("isOnline").GetBoolean());

        var recentJobs = root.GetProperty("recentJobs");
        Assert.Equal(1, recentJobs.GetArrayLength());
        Assert.Equal(101, recentJobs[0].GetProperty("bookId").GetInt32());
        Assert.Equal("PENDING", recentJobs[0].GetProperty("status").GetString());
    }

    [Fact]
    public void ChatbotController_ToggleKillSwitch_ReturnsJsonForAjaxRequest()
    {
        var stubService = new StubChatbotAdminService();
        var controller = new ChatbotController(stubService, NullLogger<ChatbotController>.Instance);

        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers["X-Requested-With"] = "XMLHttpRequest";
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = httpContext
        };

        var result = controller.ToggleKillSwitch(false, "Đang bảo trì") as JsonResult;
        Assert.NotNull(result);

        var json = System.Text.Json.JsonSerializer.Serialize(result.Value);
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        var root = doc.RootElement;

        Assert.True(root.GetProperty("success").GetBoolean());
        Assert.False(root.GetProperty("isEnabled").GetBoolean());
        Assert.True(stubService.ToggleCalled);
    }

    [Fact]
    public async Task FavoritesController_Toggle_ReturnsJsonForAjaxRequest()
    {
        var user = new ApplicationUser { Id = "test-user-1", UserName = "tester", IsActive = true };
        var book = new Book { Id = 10, Title = "Cuốn Sách Hay", Status = BookStatus.Published };
        _db.Users.Add(user);
        _db.Books.Add(book);
        await _db.SaveChangesAsync();

        var userStore = new UserStore<ApplicationUser>(_db);
        var userManager = new UserManager<ApplicationUser>(
            userStore, null!, new PasswordHasher<ApplicationUser>(), null!, null!, null!, null!, null!, null!);

        var controller = new FavoritesController(_db, userManager, NullLogger<FavoritesController>.Instance);

        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers["X-Requested-With"] = "XMLHttpRequest";
        httpContext.User = new ClaimsPrincipal(new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.NameIdentifier, user.Id),
            new Claim(ClaimTypes.Name, user.UserName)
        }, "TestAuth"));

        controller.ControllerContext = new ControllerContext
        {
            HttpContext = httpContext
        };

        // Lần 1: Thêm vào yêu thích (toggle ON)
        var result1 = await controller.Toggle(10) as JsonResult;
        Assert.NotNull(result1);

        var json1 = System.Text.Json.JsonSerializer.Serialize(result1.Value);
        using var doc1 = System.Text.Json.JsonDocument.Parse(json1);
        Assert.True(doc1.RootElement.GetProperty("success").GetBoolean());
        Assert.True(doc1.RootElement.GetProperty("isFavorite").GetBoolean());

        // Lần 2: Bỏ khỏi yêu thích (toggle OFF)
        var result2 = await controller.Toggle(10) as JsonResult;
        Assert.NotNull(result2);

        var json2 = System.Text.Json.JsonSerializer.Serialize(result2.Value);
        using var doc2 = System.Text.Json.JsonDocument.Parse(json2);
        Assert.True(doc2.RootElement.GetProperty("success").GetBoolean());
        Assert.False(doc2.RootElement.GetProperty("isFavorite").GetBoolean());
    }

    [Fact]
    public async Task ChatbotAdminService_SyncMethods_ReconcileAndPruneOrphanQdrantVectors()
    {
        _db.Books.AddRange(
            new Book { Id = 1, Title = "Published 1", PdfPath = "books/1.pdf", PdfSize = 100, Status = BookStatus.Published, LastIndexedAt = DateTime.UtcNow, CreatedAt = DateTime.UtcNow },
            new Book { Id = 2, Title = "Hidden 2", PdfPath = "books/2.pdf", PdfSize = 100, Status = BookStatus.Hidden, CreatedAt = DateTime.UtcNow },
            new Book { Id = 3, Title = "Draft 3", PdfPath = "books/3.pdf", PdfSize = 100, Status = BookStatus.Draft, CreatedAt = DateTime.UtcNow }
        );
        await _db.SaveChangesAsync();

        var fakeVectorStore = new StubVectorStoreService();
        var adminService = new ChatbotAdminService(
            _db,
            fakeVectorStore,
            _indexingQueue,
            _runtimeState,
            new SimpleHttpClientFactory(new MockHttpMessageHandler(System.Net.HttpStatusCode.OK)),
            Options.Create(new GeminiOptions { ApiKey = "fake-key" }),
            Options.Create(new OllamaOptions { Endpoint = "http://127.0.0.1:11434", EmbeddingModel = "bge-m3" }),
            NullLogger<ChatbotAdminService>.Instance);

        var incResult = await adminService.SyncIncrementalAsync();
        Assert.True(incResult.Success);
        Assert.Contains("5 metadata", incResult.Message);
        Assert.Single(fakeVectorStore.LastValidBookIds!);
        Assert.Contains(1, fakeVectorStore.LastValidBookIds!);

        var forceResult = await adminService.SyncForceAllAsync(confirm: true);
        Assert.True(forceResult.Success);
        Assert.Equal(2, fakeVectorStore.PruneCallCount);
    }

    [Fact]
    public async Task BookAdminService_HideBookAsync_DeletesVectorsAndClearsLastIndexedAt()
    {
        var book = new Book
        {
            Id = 20,
            Title = "Published Book",
            PdfPath = "books/20.pdf",
            PdfSize = 100,
            Status = BookStatus.Published,
            LastIndexedAt = DateTime.UtcNow,
            CreatedAt = DateTime.UtcNow
        };
        _db.Books.Add(book);
        await _db.SaveChangesAsync();

        var fakeVectorStore = new StubVectorStoreService();
        var env = new TestWebHostEnvironment { ContentRootPath = Path.GetTempPath(), WebRootPath = Path.GetTempPath() };
        var storage = new FileStorageService(env, new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["FileStorage:RootPath"] = Path.Combine(Path.GetTempPath(), $"QltvHideTest_{Guid.NewGuid():N}") }).Build());
        var bookAdmin = new BookAdminService(_db, storage, fakeVectorStore, _indexingQueue, NullLogger<BookAdminService>.Instance);

        var res = await bookAdmin.HideBookAsync(20);
        Assert.True(res.Success);
        Assert.Contains(20, fakeVectorStore.DeletedBookIds);

        var updated = await _db.Books.FindAsync(20);
        Assert.Equal(BookStatus.Hidden, updated!.Status);
        Assert.Null(updated.LastIndexedAt);
    }

    [Fact]
    public async Task BookAdminService_HideBookAsync_FailsAndKeepsPublished_WhenVectorStoreThrows()
    {
        var book = new Book
        {
            Id = 21,
            Title = "Published Book 21",
            PdfPath = "books/21.pdf",
            PdfSize = 100,
            Status = BookStatus.Published,
            LastIndexedAt = DateTime.UtcNow,
            CreatedAt = DateTime.UtcNow
        };
        _db.Books.Add(book);
        await _db.SaveChangesAsync();

        var failingVectorStore = new StubVectorStoreService { ThrowOnDelete = true };
        var env = new TestWebHostEnvironment { ContentRootPath = Path.GetTempPath(), WebRootPath = Path.GetTempPath() };
        var storage = new FileStorageService(env, new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["FileStorage:RootPath"] = Path.Combine(Path.GetTempPath(), $"QltvHideFailTest_{Guid.NewGuid():N}") }).Build());
        var bookAdmin = new BookAdminService(_db, storage, failingVectorStore, _indexingQueue, NullLogger<BookAdminService>.Instance);

        var res = await bookAdmin.HideBookAsync(21);
        Assert.False(res.Success);

        var unchanged = await _db.Books.FindAsync(21);
        Assert.Equal(BookStatus.Published, unchanged!.Status);
        Assert.NotNull(unchanged.LastIndexedAt);
    }

    [Fact]
    public async Task ChatbotAdminService_SyncIncrementalAsync_Fails_WhenPruneThrows()
    {
        var failingVectorStore = new StubVectorStoreService { ThrowOnPrune = true };
        var adminService = new ChatbotAdminService(
            _db,
            failingVectorStore,
            _indexingQueue,
            _runtimeState,
            new SimpleHttpClientFactory(new MockHttpMessageHandler(System.Net.HttpStatusCode.OK)),
            Options.Create(new GeminiOptions { ApiKey = "fake-key" }),
            Options.Create(new OllamaOptions { Endpoint = "http://127.0.0.1:11434", EmbeddingModel = "bge-m3" }),
            NullLogger<ChatbotAdminService>.Instance);

        var result = await adminService.SyncIncrementalAsync();
        Assert.False(result.Success);
        Assert.Contains("Qdrant", result.ErrorMessage);
    }

    [Fact]
    public void ChatController_GetQuickReplies_MatchesSharedQuickReplyProvider()
    {
        var tools = new LibraryAiTools(_db, new StubVectorStoreService(), new HttpContextAccessor(), NullLogger<LibraryAiTools>.Instance);
        var controller = new ChatController(tools, Options.Create(new GeminiOptions()), NullLogger<ChatController>.Instance);

        var ok = controller.GetQuickReplies() as OkObjectResult;
        Assert.NotNull(ok);
        Assert.Same(ChatbotQuickReplies.Groups, ok.Value);
    }

    private sealed class StubVectorStoreService : IVectorStoreService
    {
        public string BooksCollectionName => "books";
        public string ChunksCollectionName => "chunks";
        public ulong VectorDimensions => 1024;
        public bool IsConfigured => true;

        public bool ThrowOnDelete { get; init; }
        public bool ThrowOnPrune { get; init; }
        public int PruneCallCount { get; private set; }
        public IReadOnlySet<int>? LastValidBookIds { get; private set; }
        public List<int> DeletedBookIds { get; } = [];

        public Task EnsureCollectionsExistAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task UpsertBookMetadataAsync(int bookId, string title, string authors, string category, string description, string status, ReadOnlyMemory<float> vector, CancellationToken cancellationToken = default)
            => Task.CompletedTask;

        public Task UpsertDocumentChunksAsync(int bookId, string bookTitle, List<(ExtractedPdfChunk Chunk, ReadOnlyMemory<float> Vector)> chunkVectors, CancellationToken cancellationToken = default)
            => Task.CompletedTask;

        public Task<List<BookMetadataSearchResult>> SearchBooksMetadataAsync(ReadOnlyMemory<float> queryVector, int limit = 5, CancellationToken cancellationToken = default)
            => Task.FromResult(new List<BookMetadataSearchResult>());

        public Task<List<DocumentChunkSearchResult>> SearchDocumentChunksAsync(ReadOnlyMemory<float> queryVector, int? specificBookId = null, int limit = 6, CancellationToken cancellationToken = default)
            => Task.FromResult(new List<DocumentChunkSearchResult>());

        public Task DeleteDocumentChunksByBookIdAsync(int bookId, CancellationToken cancellationToken = default)
            => ThrowOnDelete ? throw new InvalidOperationException("Qdrant unavailable") : Task.CompletedTask;

        public Task DeleteBookVectorsAsync(int bookId, CancellationToken cancellationToken = default)
        {
            if (ThrowOnDelete) throw new InvalidOperationException("Qdrant unavailable");
            DeletedBookIds.Add(bookId);
            return Task.CompletedTask;
        }

        public Task<List<DocumentChunkSearchResult>> GetChunksByPageAsync(int bookId, int pageNumber, CancellationToken cancellationToken = default)
            => Task.FromResult(new List<DocumentChunkSearchResult>());

        public Task<List<DocumentChunkSearchResult>> GetChunksByPageRangeAsync(int bookId, int fromPage, int toPage, CancellationToken cancellationToken = default)
            => Task.FromResult(new List<DocumentChunkSearchResult>());

        public Task<(int RemovedMetadataCount, int RemovedChunkBooksCount)> PruneStaleVectorsAsync(IReadOnlySet<int> validBookIds, CancellationToken cancellationToken = default)
        {
            if (ThrowOnPrune) throw new InvalidOperationException("Qdrant unavailable");
            PruneCallCount++;
            LastValidBookIds = validBookIds;
            return Task.FromResult((5, 2));
        }

        public Task<(bool IsHealthy, long LatencyMs, ulong ChunksCount, ulong BooksCount, string? ErrorMessage)> CheckHealthAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<(bool, long, ulong, ulong, string?)>((true, 10, 100, 1, null));
    }

    private class DummyChatClient : IChatClient
    {
        public ChatClientMetadata Metadata => new("Dummy");
        public void Dispose() { }
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
            => Task.FromResult(new ChatResponse([new ChatMessage(ChatRole.Assistant, "Dummy response")]));
        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            yield return new ChatResponseUpdate(ChatRole.Assistant, "Dummy stream");
            await Task.Yield();
        }
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
    }

    private class SimpleHttpClientFactory : IHttpClientFactory
    {
        private readonly HttpMessageHandler _handler;
        public SimpleHttpClientFactory(HttpMessageHandler handler) => _handler = handler;
        public HttpClient CreateClient(string name) => new(_handler, disposeHandler: false);
    }

    private class MockHttpMessageHandler : HttpMessageHandler
    {
        private readonly System.Net.HttpStatusCode _statusCode;
        public MockHttpMessageHandler(System.Net.HttpStatusCode statusCode) => _statusCode = statusCode;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(_statusCode));
    }

    private class StubChatbotAdminService : IChatbotAdminService
    {
        public bool ToggleCalled { get; private set; }
        public Task<ChatbotDashboardViewModel> GetDashboardViewModelAsync() => Task.FromResult(new ChatbotDashboardViewModel());
        public Task<ServiceResult> SyncIncrementalAsync() => Task.FromResult(ServiceResult.Ok());
        public Task<ServiceResult> SyncForceAllAsync(bool confirm) => Task.FromResult(ServiceResult.Ok());
        public Task<ServiceResult> SyncSingleBookAsync(int bookId) => Task.FromResult(ServiceResult.Ok());
        public ServiceResult CancelPendingJobs(bool cancelRunning) => ServiceResult.Ok();
        public Task<ChatbotLiveStatusDto> GetLiveStatusAsync(bool checkHealth = false) => Task.FromResult(new ChatbotLiveStatusDto());
        public void ToggleKillSwitch(bool isEnabled, string? maintenanceMessage, string? updatedBy)
        {
            ToggleCalled = true;
        }
        public Task<AiConnectionsTestReport> TestAiConnectionsAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(new AiConnectionsTestReport(
                new AiConnectionProbeResult(true, 1, "Gemini", "OK"),
                new AiConnectionProbeResult(true, 1, "Qdrant", "OK"),
                new AiConnectionProbeResult(true, 1, "Ollama", "OK")));
    }
}
