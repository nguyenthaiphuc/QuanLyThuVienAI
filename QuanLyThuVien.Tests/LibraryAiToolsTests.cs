using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using QuanLyThuVien.Data;
using QuanLyThuVien.Models;
using QuanLyThuVien.Models.Options;
using QuanLyThuVien.Services.Ai;
using Xunit;

namespace QuanLyThuVien.Tests;

public class LibraryAiToolsTests : IDisposable
{
    private readonly ApplicationDbContext _db;
    private readonly IVectorStoreService _qdrant;
    private readonly DefaultHttpContext _httpContext;
    private readonly HttpContextAccessor _httpContextAccessor;

    public LibraryAiToolsTests()
    {
        var dbOptions = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(databaseName: $"LibraryAiTestDb_{Guid.NewGuid()}")
            .Options;

        _db = new ApplicationDbContext(dbOptions);

        _qdrant = new QdrantService(Options.Create(new QdrantOptions()), NullLogger<QdrantService>.Instance);

        _httpContext = new DefaultHttpContext();
        _httpContextAccessor = new HttpContextAccessor { HttpContext = _httpContext };

        SeedTestData();
    }

    public void Dispose()
    {
        _db.Database.EnsureDeleted();
        _db.Dispose();
    }

    private void SeedTestData()
    {
        var catIt = new Category { Id = 1, Name = "Công nghệ thông tin", Description = "Sách IT" };
        var catScience = new Category { Id = 2, Name = "Khoa học đời sống", Description = "Sách Khoa học" };
        _db.Categories.AddRange(catIt, catScience);

        var author1 = new Author { Id = 1, Name = "Nguyễn Văn A" };
        var author2 = new Author { Id = 2, Name = "Nick Arnold" };
        _db.Authors.AddRange(author1, author2);

        var userActive = new ApplicationUser
        {
            Id = "user-1",
            UserName = "reader@library.edu.vn",
            Email = "reader@library.edu.vn",
            FullName = "Bạn Đọc Chuẩn",
            IsActive = true
        };
        var userLocked = new ApplicationUser
        {
            Id = "user-locked",
            UserName = "locked@library.edu.vn",
            Email = "locked@library.edu.vn",
            FullName = "Tài Khoản Bị Khóa",
            IsActive = false
        };
        _db.Users.AddRange(userActive, userLocked);

        // 1. Sách IT 1: Published, rating 4.8
        var book1 = new Book
        {
            Id = 1,
            Title = "Lập trình C# 12 và .NET 8",
            Description = "Giáo trình lập trình C# căn bản và nâng cao",
            PublicationYear = 2024,
            Publisher = "NXB Đại học Quốc gia",
            Status = BookStatus.Published,
            PdfPath = "books/csharp.pdf",
            AverageRating = 4.8,
            ReviewCount = 10,
            CreatedAt = DateTime.UtcNow.AddDays(-10)
        };

        // 2. Sách IT 2: Published, rating 5.0
        var book2 = new Book
        {
            Id = 2,
            Title = "ASP.NET Core Architecture",
            Description = "Thiết kế kiến trúc sạch với ASP.NET Core",
            PublicationYear = 2024,
            Publisher = "NXB Đại học Quốc gia",
            Status = BookStatus.Published,
            PdfPath = "books/aspnet.pdf",
            AverageRating = 5.0,
            ReviewCount = 15,
            CreatedAt = DateTime.UtcNow.AddDays(-2)
        };

        // 3. Sách Khoa học: Published
        var book3 = new Book
        {
            Id = 3,
            Title = "Horrible Science - Vật Lý Câu Chuyện Kỳ Thú",
            Description = "Khoa học vui dành cho mọi lứa tuổi",
            PublicationYear = 2022,
            Publisher = "NXB Trẻ",
            Status = BookStatus.Published,
            PdfPath = "books/physics.pdf",
            AverageRating = 4.2,
            ReviewCount = 5,
            CreatedAt = DateTime.UtcNow.AddDays(-30)
        };

        // 4. Sách Nháp (Draft): KHÔNG ĐƯỢC PHÉP TRẢ VỀ CHO USER
        var bookDraft = new Book
        {
            Id = 4,
            Title = "Bản thảo chưa công bố",
            Description = "Tài liệu nội bộ",
            PublicationYear = 2025,
            Status = BookStatus.Draft,
            PdfPath = "books/draft.pdf",
            AverageRating = 0,
            ReviewCount = 0
        };

        // 5. Sách Bị Ẩn (Hidden): KHÔNG ĐƯỢC PHÉP TRẢ VỀ CHO USER
        var bookHidden = new Book
        {
            Id = 5,
            Title = "Sách tạm dừng phát hành",
            Description = "Đang kiểm duyệt",
            PublicationYear = 2023,
            Status = BookStatus.Hidden,
            PdfPath = "books/hidden.pdf",
            AverageRating = 3.0,
            ReviewCount = 2
        };

        _db.Books.AddRange(book1, book2, book3, bookDraft, bookHidden);

        _db.BookCategories.AddRange(
            new BookCategory { BookId = 1, CategoryId = 1, Book = book1, Category = catIt },
            new BookCategory { BookId = 2, CategoryId = 1, Book = book2, Category = catIt },
            new BookCategory { BookId = 3, CategoryId = 2, Book = book3, Category = catScience },
            new BookCategory { BookId = 4, CategoryId = 1, Book = bookDraft, Category = catIt },
            new BookCategory { BookId = 5, CategoryId = 2, Book = bookHidden, Category = catScience }
        );

        _db.BookAuthors.AddRange(
            new BookAuthor { BookId = 1, AuthorId = 1, Book = book1, Author = author1 },
            new BookAuthor { BookId = 2, AuthorId = 1, Book = book2, Author = author1 },
            new BookAuthor { BookId = 3, AuthorId = 2, Book = book3, Author = author2 }
        );

        _db.SaveChanges();
    }

    private LibraryAiTools CreateTools()
    {
        return new LibraryAiTools(
            _db,
            _qdrant,
            _httpContextAccessor,
            NullLogger<LibraryAiTools>.Instance,
            embeddingGen: null
        );
    }

    [Fact]
    public async Task GetLibraryStatisticsAsync_OverallQuery_ReturnsAccurateCountsFromSql()
    {
        var tools = CreateTools();

        var result = await tools.GetLibraryStatisticsAsync();

        Assert.False(result.FilterDescription?.StartsWith("Lỗi"), result.FilterDescription);
        Assert.Equal(3, result.TotalMatchingBooks);
        Assert.Equal(3, result.TotalPublishedInLibrary);
        Assert.Equal(5, result.TotalStoredInLibrary); // 3 Published + 1 Draft + 1 Hidden
        Assert.NotNull(result.CategoryBreakdown);
        Assert.Equal(2, result.CategoryBreakdown.Count);
        Assert.Equal("Công nghệ thông tin", result.CategoryBreakdown[0].CategoryName);
        Assert.Equal(2, result.CategoryBreakdown[0].BookCount);
        Assert.NotNull(result.TopAuthors);
        Assert.Equal("Nguyễn Văn A", result.TopAuthors[0].AuthorName);
        Assert.Equal(2, result.TopAuthors[0].BookCount);
    }

    [Fact]
    public async Task GetLibraryStatisticsAsync_FilterByCategory_ReturnsExactCategoryCount()
    {
        var tools = CreateTools();

        var result = await tools.GetLibraryStatisticsAsync(categoryName: "Công nghệ thông tin");

        Assert.Equal(2, result.TotalMatchingBooks);
        Assert.Contains("Thể loại", result.FilterDescription);
        Assert.All(result.SampleBooks!, b => Assert.Equal("Công nghệ thông tin", b.CategoryName));
    }

    [Fact]
    public async Task GetLibraryStatisticsAsync_FilterByAuthor_ReturnsExactAuthorCount()
    {
        var tools = CreateTools();

        var result = await tools.GetLibraryStatisticsAsync(authorName: "Nick Arnold");

        Assert.Equal(1, result.TotalMatchingBooks);
        Assert.Contains("Nick Arnold", result.FilterDescription);
    }

    [Fact]
    public async Task GetLibraryStatisticsAsync_MultiFilter_CombinesCategoryAuthorAndYear()
    {
        var tools = CreateTools();

        // CNTT + Nguyễn Văn A + Năm 2024 -> Book 1 và Book 2 đều thỏa mãn
        var result = await tools.GetLibraryStatisticsAsync(
            categoryName: "Công nghệ thông tin",
            authorName: "Nguyễn Văn A",
            publicationYear: 2024
        );

        Assert.Equal(2, result.TotalMatchingBooks);
        Assert.Contains("Thể loại", result.FilterDescription);
        Assert.Contains("Tác giả", result.FilterDescription);
        Assert.Contains("Năm xuất bản 2024", result.FilterDescription);

        // Năm 2022 -> Không có cuốn CNTT nào của Nguyễn Văn A năm 2022
        var resultMismatch = await tools.GetLibraryStatisticsAsync(
            categoryName: "Công nghệ thông tin",
            authorName: "Nguyễn Văn A",
            publicationYear: 2022
        );

        Assert.Equal(0, resultMismatch.TotalMatchingBooks);
    }

    [Fact]
    public async Task SearchBooksAsync_KeywordAndCategoryFilter_ReturnsPublishedBooksOnly()
    {
        var tools = CreateTools();

        var result = await tools.SearchBooksAsync(keyword: "C#", categoryName: "Công nghệ thông tin");

        Assert.Equal(1, result.TotalMatching);
        Assert.Single(result.Books);
        Assert.Equal("Lập trình C# 12 và .NET 8", result.Books[0].Title);
        Assert.Equal("/Books/Details/1", result.Books[0].DetailUrl);
        Assert.Equal("/Books/Read/1", result.Books[0].ReadOnlineUrl);
        Assert.True(result.Books[0].AllowDownload);
        Assert.Equal("/Books/Details/1", result.Books[0].DownloadUrl);
    }

    [Fact]
    public async Task SearchBooksAsync_SortingHighestRated_ReturnsCorrectOrder()
    {
        var tools = CreateTools();

        var result = await tools.SearchBooksAsync(sortBy: BookSortOrder.HighestRated, limit: 10);

        Assert.Equal(3, result.TotalMatching);
        Assert.Equal(BookSortOrder.HighestRated, result.SortOrderApplied);
        // Book 2 có rating 5.0, Book 1 có 4.8, Book 3 có 4.2
        Assert.Equal(2, result.Books[0].Id);
        Assert.Equal(5.0, result.Books[0].AverageRating);
        Assert.Equal(1, result.Books[1].Id);
        Assert.Equal(4.8, result.Books[1].AverageRating);
    }

    [Fact]
    public async Task SearchBooksAsync_NeverReturnsDraftOrHiddenBooks()
    {
        var tools = CreateTools();

        var result = await tools.SearchBooksAsync(limit: 10);

        Assert.DoesNotContain(result.Books, b => b.Id == 4); // Draft
        Assert.DoesNotContain(result.Books, b => b.Id == 5); // Hidden
    }

    [Fact]
    public async Task GetBookDetailsAsync_ExistingPublishedBook_ReturnsStructuredDetails()
    {
        var tools = CreateTools();

        var result = await tools.GetBookDetailsAsync(1);

        Assert.True(result.Found);
        Assert.Equal("Lập trình C# 12 và .NET 8", result.Title);
        Assert.Equal("Nguyễn Văn A", result.Authors);
        Assert.Equal("Công nghệ thông tin", result.Category);
        Assert.Equal(2024, result.PublicationYear);
        Assert.Equal("/Books/Details/1", result.DetailUrl);
        Assert.True(result.AllowDownload);
        Assert.Equal("/Books/Details/1", result.DownloadUrl);
    }

    [Fact]
    public async Task SearchAndDetails_WhenAllowDownloadIsFalse_ReturnsNullDownloadUrl()
    {
        var book = await _db.Books.FindAsync(2);
        book!.AllowDownload = false;
        await _db.SaveChangesAsync();

        var tools = CreateTools();

        var search = await tools.SearchBooksAsync(keyword: "ASP.NET");
        Assert.Single(search.Books);
        Assert.False(search.Books[0].AllowDownload);
        Assert.Null(search.Books[0].DownloadUrl);

        var details = await tools.GetBookDetailsAsync(2);
        Assert.True(details.Found);
        Assert.False(details.AllowDownload);
        Assert.Null(details.DownloadUrl);
    }

    [Fact]
    public async Task GetUserAccountInfoAsync_LockedAccount_RejectedAndUsesBookshelfUrls()
    {
        var tools = CreateTools();
        _httpContext.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "user-locked")], "TestAuth"));

        var result = await tools.GetUserAccountInfoAsync();

        Assert.True(result.IsAuthenticated);
        Assert.Contains("khóa hoặc tạm ngưng", result.Message);
        Assert.Equal("/Bookshelf?tab=reading", result.ReadingListUrl);
        Assert.Equal("/Bookshelf?tab=favorites", result.FavoritesUrl);
    }

    [Fact]
    public async Task RecommendBooksAsync_FiltersOutNonPublishedVectorHits()
    {
        var stubVectorStore = new StubRecommendationVectorStore(
        [
            new BookMetadataSearchResult(1, "Lập trình C# 12 và .NET 8", "Nguyễn Văn A", "CNTT", "Giáo trình", "/Books/Details/1", 0.95f),
            new BookMetadataSearchResult(4, "Bản thảo chưa công bố", "", "CNTT", "Nội bộ", "/Books/Details/4", 0.92f),
            new BookMetadataSearchResult(5, "Sách tạm dừng phát hành", "", "Khoa học", "Ẩn", "/Books/Details/5", 0.90f)
        ]);
        var stubEmbed = new StubEmbeddingGenerator();

        var tools = new LibraryAiTools(_db, stubVectorStore, _httpContextAccessor, NullLogger<LibraryAiTools>.Instance, stubEmbed);
        var result = await tools.RecommendBooksAsync("lập trình C#");

        Assert.Equal("VectorSemantic", result.Strategy);
        Assert.Single(result.RecommendedBooks);
        Assert.Equal(1, result.RecommendedBooks[0].Id);
    }

    [Fact]
    public async Task GetBookDetailsAsync_DraftOrNonExistentBook_ReturnsNotFound()
    {
        var tools = CreateTools();

        var resultNonExistent = await tools.GetBookDetailsAsync(999);
        Assert.False(resultNonExistent.Found);

        var resultDraft = await tools.GetBookDetailsAsync(4);
        Assert.False(resultDraft.Found);
    }

    [Fact]
    public async Task SearchPdfContentAsync_UnauthenticatedUser_RejectedByDrm()
    {
        var tools = CreateTools();
        // User chưa đăng nhập (ClaimsPrincipal rỗng)
        _httpContext.User = new ClaimsPrincipal();

        var result = await tools.SearchPdfContentAsync("Định nghĩa Delegate trong C#");

        Assert.False(result.Success);
        Assert.Equal("AUTH_REQUIRED", result.ErrorCode);
        Assert.Contains("QUY ĐỊNH BẢN QUYỀN SỐ", result.Message);
        Assert.Empty(result.Chunks);
    }

    [Fact]
    public async Task SearchPdfContentAsync_LockedAccount_RejectedBySecurityCheck()
    {
        var tools = CreateTools();
        var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "user-locked")], "TestAuth");
        _httpContext.User = new ClaimsPrincipal(identity);

        var result = await tools.SearchPdfContentAsync("Định nghĩa Delegate trong C#");

        Assert.False(result.Success);
        Assert.Equal("ACCOUNT_LOCKED", result.ErrorCode);
        Assert.Contains("khóa hoặc tạm ngưng", result.Message);
    }

    [Fact]
    public void AIFunctionFactory_GeneratesValidSchemaForToolCalling()
    {
        var tools = CreateTools();

        var statFunction = AIFunctionFactory.Create(tools.GetLibraryStatisticsAsync, "get_library_statistics", "Thống kê");
        var searchFunction = AIFunctionFactory.Create(tools.SearchBooksAsync, "search_books", "Tìm kiếm");

        Assert.Equal("get_library_statistics", statFunction.Name);
        Assert.Equal("search_books", searchFunction.Name);

        // Schema tham số được tự động sinh bởi Microsoft.Extensions.AI
        Assert.Equal(System.Text.Json.JsonValueKind.Object, statFunction.JsonSchema.ValueKind);
        Assert.Equal(System.Text.Json.JsonValueKind.Object, searchFunction.JsonSchema.ValueKind);
    }

    private sealed class StubEmbeddingGenerator : IEmbeddingGenerator<string, Embedding<float>>
    {
        public EmbeddingGeneratorMetadata Metadata => new("Stub");
        public void Dispose() { }
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(
            IEnumerable<string> values,
            EmbeddingGenerationOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            var list = values.Select(_ => new Embedding<float>(new float[] { 0.1f, 0.2f })).ToList();
            return Task.FromResult(new GeneratedEmbeddings<Embedding<float>>(list));
        }
    }

    private sealed class StubRecommendationVectorStore : IVectorStoreService
    {
        private readonly List<BookMetadataSearchResult> _hits;
        public StubRecommendationVectorStore(List<BookMetadataSearchResult> hits) => _hits = hits;

        public string BooksCollectionName => "books";
        public string ChunksCollectionName => "chunks";
        public ulong VectorDimensions => 1024;
        public bool IsConfigured => true;

        public Task EnsureCollectionsExistAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task UpsertBookMetadataAsync(int bookId, string title, string authors, string category, string description, string status, ReadOnlyMemory<float> vector, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task UpsertDocumentChunksAsync(int bookId, string bookTitle, List<(ExtractedPdfChunk Chunk, ReadOnlyMemory<float> Vector)> chunkVectors, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<List<BookMetadataSearchResult>> SearchBooksMetadataAsync(ReadOnlyMemory<float> queryVector, int limit = 5, CancellationToken cancellationToken = default) => Task.FromResult(_hits);
        public Task<List<DocumentChunkSearchResult>> SearchDocumentChunksAsync(ReadOnlyMemory<float> queryVector, int? specificBookId = null, int limit = 6, CancellationToken cancellationToken = default) => Task.FromResult(new List<DocumentChunkSearchResult>());
        public Task DeleteDocumentChunksByBookIdAsync(int bookId, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DeleteBookVectorsAsync(int bookId, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<List<DocumentChunkSearchResult>> GetChunksByPageAsync(int bookId, int pageNumber, CancellationToken cancellationToken = default) => Task.FromResult(new List<DocumentChunkSearchResult>());
        public Task<List<DocumentChunkSearchResult>> GetChunksByPageRangeAsync(int bookId, int fromPage, int toPage, CancellationToken cancellationToken = default) => Task.FromResult(new List<DocumentChunkSearchResult>());
        public Task<(int RemovedMetadataCount, int RemovedChunkBooksCount)> PruneStaleVectorsAsync(IReadOnlySet<int> validBookIds, CancellationToken cancellationToken = default) => Task.FromResult((0, 0));
        public Task<(bool IsHealthy, long LatencyMs, ulong ChunksCount, ulong BooksCount, string? ErrorMessage)> CheckHealthAsync(CancellationToken cancellationToken = default) => Task.FromResult<(bool, long, ulong, ulong, string?)>((true, 1, 0, 0, null));
    }
}
