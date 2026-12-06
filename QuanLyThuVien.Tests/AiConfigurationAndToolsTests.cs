using System.Security.Claims;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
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

public class AiConfigurationAndToolsTests : IDisposable
{
    private readonly ServiceProvider _provider;
    private readonly IServiceScope _scope;
    private readonly ApplicationDbContext _db;
    private readonly string _tempDir;

    public AiConfigurationAndToolsTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"qltv-aiconfig-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);

        var dbName = $"AiConfigToolsTestDb_{Guid.NewGuid()}";
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddMemoryCache();
        services.AddDbContext<ApplicationDbContext>(opts => opts.UseInMemoryDatabase(dbName));

        _provider = services.BuildServiceProvider();
        _scope = _provider.CreateScope();
        _db = _scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        SeedData().GetAwaiter().GetResult();
    }

    private async Task SeedData()
    {
        var userActive = new ApplicationUser { Id = "reader-1", UserName = "reader1@local", Email = "reader1@local", FullName = "Độc Giả 1", IsActive = true };
        var userLocked = new ApplicationUser { Id = "reader-locked", UserName = "locked@local", Email = "locked@local", FullName = "Bị Khóa", IsActive = false };
        _db.Users.AddRange(userActive, userLocked);

        var catIt = new Category { Id = 1, Name = "Công nghệ thông tin", Description = "Lập trình & AI" };
        var catLaw = new Category { Id = 2, Name = "Pháp luật", Description = "Luật nhà nước" };
        _db.Categories.AddRange(catIt, catLaw);

        var auth1 = new Author { Id = 1, Name = "Tác Giả A" };
        var auth2 = new Author { Id = 2, Name = "Nick Arnold" };
        _db.Authors.AddRange(auth1, auth2);

        _db.Books.AddRange(
            new Book
            {
                Id = 1,
                Title = "Sách Công Nghệ Đã Công Bố",
                Publisher = "NXB Trẻ",
                Status = BookStatus.Published,
                AllowDownload = true,
                AverageRating = 4.5,
                ReviewCount = 2,
                PdfPath = "books/a.pdf",
                PdfSize = 100,
                CreatedAt = DateTime.UtcNow
            },
            new Book
            {
                Id = 2,
                Title = "Sách Nháp Chưa Công Bố",
                Publisher = "NXB Kim Đồng",
                Status = BookStatus.Draft,
                AllowDownload = false,
                PdfPath = "books/b.pdf",
                PdfSize = 100,
                CreatedAt = DateTime.UtcNow
            },
            new Book
            {
                Id = 3,
                Title = "Vật Lý Khủng Khiếp",
                Publisher = "Nhà xuất bản Kim Đồng",
                Status = BookStatus.Published,
                AllowDownload = true,
                PdfPath = "books/c.pdf",
                PdfSize = 100,
                CreatedAt = DateTime.UtcNow
            });

        _db.BookCategories.AddRange(
            new BookCategory { BookId = 1, CategoryId = 1 },
            new BookCategory { BookId = 2, CategoryId = 2 },
            new BookCategory { BookId = 3, CategoryId = 1 });
        _db.BookAuthors.AddRange(
            new BookAuthor { BookId = 1, AuthorId = 1 },
            new BookAuthor { BookId = 3, AuthorId = 2 });

        _db.BookReviews.AddRange(
            new BookReview { Id = 10, BookId = 1, UserId = "reader-1", Rating = 5, Comment = "Rất chi tiết", CreatedAt = DateTime.UtcNow.AddMinutes(-10) },
            new BookReview { Id = 11, BookId = 1, UserId = "reader-locked", Rating = 4, Comment = "Dễ đọc", CreatedAt = DateTime.UtcNow });

        _db.ReadingHistories.Add(new ReadingHistory { Id = 1, BookId = 1, UserId = "reader-1", LastPage = 27, LastReadAt = DateTime.UtcNow });
        _db.Favorites.Add(new Favorite { BookId = 1, UserId = "reader-1", CreatedAt = DateTime.UtcNow });

        _db.BookRequests.AddRange(
            new BookRequest
            {
                Id = 5,
                UserId = "reader-1",
                Title = "Giáo trình Mạng",
                AuthorName = "GV X",
                PdfPath = "requests/x.pdf",
                PdfSize = 500,
                Status = RequestStatus.Approved,
                AdminNote = "Đã duyệt",
                CreatedBookId = 1,
                CreatedAt = DateTime.UtcNow.AddDays(-1),
                ReviewedAt = DateTime.UtcNow
            },
            new BookRequest
            {
                Id = 6,
                UserId = "reader-locked",
                Title = "Yêu cầu của người khác",
                PdfPath = "requests/y.pdf",
                PdfSize = 500,
                Status = RequestStatus.Pending,
                CreatedAt = DateTime.UtcNow
            });

        await _db.SaveChangesAsync();
    }

    private LibraryAiTools CreateTools(string? userId, IVectorStoreService? vectorStore = null)
    {
        var accessor = new HttpContextAccessor();
        if (userId != null)
        {
            accessor.HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(
                [
                    new Claim(ClaimTypes.NameIdentifier, userId),
                    new Claim(ClaimTypes.Name, userId)
                ], "TestAuth"))
            };
        }

        return new LibraryAiTools(
            _db,
            vectorStore ?? new StubPagedVectorStore(),
            accessor,
            NullLogger<LibraryAiTools>.Instance);
    }

    [Fact]
    public void ChatbotRuntimeState_PersistsKillSwitchInLocalJsonFile()
    {
        var env = new StubEnv(_tempDir);
        var cfg = new ConfigurationBuilder().AddInMemoryCollection().Build();

        var state1 = new ChatbotRuntimeState(env, cfg, NullLogger<ChatbotRuntimeState>.Instance);
        state1.SetState(false, "Đang nâng cấp RAG Qdrant", "admin@thuvien.local");

        var state2 = new ChatbotRuntimeState(env, cfg, NullLogger<ChatbotRuntimeState>.Instance);
        Assert.False(state2.IsEnabled);
        Assert.Equal("Đang nâng cấp RAG Qdrant", state2.MaintenanceMessage);
        Assert.Equal("admin@thuvien.local", state2.UpdatedBy);
    }

    [Fact]
    public async Task SearchBooksAsync_FindsPublishedBooksByPublisherAndAuthorKeyword()
    {
        var tools = CreateTools(null);

        var byPublisher = await tools.SearchBooksAsync(keyword: "Kim Đồng");
        Assert.Single(byPublisher.Books);
        Assert.Equal(3, byPublisher.Books[0].Id);
        Assert.Equal("Vật Lý Khủng Khiếp", byPublisher.Books[0].Title);

        var byAuthor = await tools.SearchBooksAsync(keyword: "Nick Arnold");
        Assert.Single(byAuthor.Books);
        Assert.Equal(3, byAuthor.Books[0].Id);
    }

    [Fact]
    public async Task ChatController_StreamChat_ReturnsFriendly429Message_WhenQuotaExceeded()
    {
        var env = new StubEnv(_tempDir);
        var cfg = new ConfigurationBuilder().AddInMemoryCollection().Build();
        var runtimeState = new ChatbotRuntimeState(env, cfg, NullLogger<ChatbotRuntimeState>.Instance);
        var controller = new ChatController(
            CreateTools(null),
            Options.Create(new GeminiOptions { ApiKey = "test-key" }),
            NullLogger<ChatController>.Instance,
            new Throwing429ChatClient(),
            runtimeState);

        var ms = new MemoryStream();
        controller.ControllerContext = new Microsoft.AspNetCore.Mvc.ControllerContext
        {
            HttpContext = new DefaultHttpContext { Response = { Body = ms } }
        };

        await controller.StreamChat(
            new DeepChatRequest { Messages = [new DeepChatMessage { Role = "user", Text = "Xin chào" }] },
            CancellationToken.None);

        ms.Position = 0;
        var output = await new StreamReader(ms).ReadToEndAsync();
        Assert.Contains("429", output);
        Assert.Contains("isError\":true", output);
    }

    [Fact]
    public async Task NewLibraryTools_ReturnBookReviewsTaxonomiesShelfAndRequestsSafely()
    {
        var guestTools = CreateTools(null);
        var reviews = await guestTools.GetBookReviewsAsync(1);
        Assert.True(reviews.Found);
        Assert.Equal(2, reviews.TotalReviews);
        Assert.Equal(1, reviews.RatingBreakdown![5]);
        Assert.Equal(1, reviews.RatingBreakdown[4]);
        Assert.False((await guestTools.GetBookReviewsAsync(2)).Found); // Draft hidden

        var taxonomies = await guestTools.GetCatalogTaxonomiesAsync();
        Assert.Single(taxonomies.Categories); // Cat 2 only has Draft book
        Assert.Equal("/Books?CategoryId=1", taxonomies.Categories[0].CatalogFilterUrl);
        Assert.Equal(2, taxonomies.Authors.Count);
        Assert.Contains(taxonomies.Authors, a => a.CatalogFilterUrl == "/Books?AuthorIds=1");

        // Guest denied personal tools & page range
        Assert.Equal("AUTH_REQUIRED", (await guestTools.GetMyBookshelfAsync()).ErrorCode);
        Assert.Equal("AUTH_REQUIRED", (await guestTools.GetMyBookRequestsAsync()).ErrorCode);
        Assert.Equal("AUTH_REQUIRED", (await guestTools.GetBookPagesRangeAsync(1, 1, 3)).ErrorCode);

        // Locked user denied personal tools
        var lockedTools = CreateTools("reader-locked");
        Assert.Equal("ACCOUNT_LOCKED", (await lockedTools.GetMyBookshelfAsync()).ErrorCode);
        Assert.Equal("ACCOUNT_LOCKED", (await lockedTools.GetMyBookRequestsAsync()).ErrorCode);

        // Active authenticated reader succeeds
        var userTools = CreateTools("reader-1");
        var shelf = await userTools.GetMyBookshelfAsync();
        Assert.True(shelf.Success);
        Assert.Single(shelf.ReadingItems);
        Assert.Equal("/Books/Read/1?page=27", shelf.ReadingItems[0].ResumeReadUrl);
        Assert.Single(shelf.FavoriteItems);

        var reqs = await userTools.GetMyBookRequestsAsync();
        Assert.True(reqs.Success);
        Assert.Equal(1, reqs.TotalCount); // Does not see reader-locked's request
        Assert.Equal("/Books/Details/1", reqs.Requests[0].CreatedBookUrl);

        // Page range clamps max 5 pages and merges chunks per page
        var range = await userTools.GetBookPagesRangeAsync(1, 5, 20);
        Assert.True(range.Success);
        Assert.Equal(5, range.FromPage);
        Assert.Equal(9, range.ToPage); // Clamped to start + 4
        Assert.Equal(2, range.Pages.Count);
        Assert.Contains("Đoạn 1 trang 5", range.Pages[0].Text);
        Assert.Contains("Đoạn 2 trang 5", range.Pages[0].Text);
        Assert.Equal("/Books/Read/1?page=5", range.Pages[0].ReadPageUrl);
    }

    public void Dispose()
    {
        _db.Database.EnsureDeleted();
        _scope.Dispose();
        _provider.Dispose();
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    private sealed class StubEnv(string root) : IWebHostEnvironment
    {
        public string ApplicationName { get; set; } = "QuanLyThuVien";
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string WebRootPath { get; set; } = root;
        public string EnvironmentName { get; set; } = "Development";
        public string ContentRootPath { get; set; } = root;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private sealed class Throwing429ChatClient : IChatClient
    {
        public ChatClientMetadata Metadata => new("Throwing429");
        public void Dispose() { }
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("HTTP 429 RESOURCE_EXHAUSTED");
        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            throw new InvalidOperationException("HTTP 429 RESOURCE_EXHAUSTED: Quota exceeded");
#pragma warning disable CS0162
            yield break;
#pragma warning restore CS0162
        }
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
    }

    private sealed class StubPagedVectorStore : IVectorStoreService
    {
        public string BooksCollectionName => "books";
        public string ChunksCollectionName => "chunks";
        public ulong VectorDimensions => 1024;
        public bool IsConfigured => true;

        public Task EnsureCollectionsExistAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task UpsertBookMetadataAsync(int bookId, string title, string authors, string category, string description, string status, ReadOnlyMemory<float> vector, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task UpsertDocumentChunksAsync(int bookId, string bookTitle, List<(ExtractedPdfChunk Chunk, ReadOnlyMemory<float> Vector)> chunkVectors, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<List<BookMetadataSearchResult>> SearchBooksMetadataAsync(ReadOnlyMemory<float> queryVector, int limit = 5, CancellationToken cancellationToken = default) => Task.FromResult(new List<BookMetadataSearchResult>());
        public Task<List<DocumentChunkSearchResult>> SearchDocumentChunksAsync(ReadOnlyMemory<float> queryVector, int? specificBookId = null, int limit = 6, CancellationToken cancellationToken = default) => Task.FromResult(new List<DocumentChunkSearchResult>());
        public Task DeleteDocumentChunksByBookIdAsync(int bookId, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DeleteBookVectorsAsync(int bookId, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<List<DocumentChunkSearchResult>> GetChunksByPageAsync(int bookId, int pageNumber, CancellationToken cancellationToken = default) => Task.FromResult(new List<DocumentChunkSearchResult>());
        public Task<List<DocumentChunkSearchResult>> GetChunksByPageRangeAsync(int bookId, int fromPage, int toPage, CancellationToken cancellationToken = default)
            => Task.FromResult(new List<DocumentChunkSearchResult>
            {
                new(bookId, "Sách 1", fromPage, 0, $"Đoạn 1 trang {fromPage}.", $"/Books/Read/{bookId}?page={fromPage}", 1.0f),
                new(bookId, "Sách 1", fromPage, 1, $"Đoạn 2 trang {fromPage}.", $"/Books/Read/{bookId}?page={fromPage}", 1.0f),
                new(bookId, "Sách 1", fromPage + 1, 0, $"Nội dung trang {fromPage + 1}.", $"/Books/Read/{bookId}?page={fromPage + 1}", 1.0f)
            });
        public Task<(int RemovedMetadataCount, int RemovedChunkBooksCount)> PruneStaleVectorsAsync(IReadOnlySet<int> validBookIds, CancellationToken cancellationToken = default) => Task.FromResult((0, 0));
        public Task<(bool IsHealthy, long LatencyMs, ulong ChunksCount, ulong BooksCount, string? ErrorMessage)> CheckHealthAsync(CancellationToken cancellationToken = default) => Task.FromResult<(bool, long, ulong, ulong, string?)>((true, 5, 10, 1, null));
    }
}
