using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using QuanLyThuVien.Controllers;
using QuanLyThuVien.Data;
using QuanLyThuVien.Models;
using QuanLyThuVien.Models.ViewModels;
using QuanLyThuVien.Services.Infrastructure;
using QuanLyThuVien.Services.Library;
using Xunit;

namespace QuanLyThuVien.Tests;

public class CatalogSearchAndFilterTests : IDisposable
{
    private readonly ApplicationDbContext _db;
    private readonly BookReaderService _readerService;
    private readonly string _tempDir;

    public CatalogSearchAndFilterTests()
    {
        var dbOptions = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase($"CatalogSearchTests_{Guid.NewGuid()}")
            .Options;

        _db = new ApplicationDbContext(dbOptions);
        _tempDir = Path.Combine(Path.GetTempPath(), $"QltvCatalogTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);

        var env = new TestWebHostEnvironment
        {
            ContentRootPath = _tempDir,
            WebRootPath = Path.Combine(_tempDir, "wwwroot")
        };
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["FileStorage:RootPath"] = _tempDir })
            .Build();

        _readerService = new BookReaderService(_db, new FileStorageService(env, config), NullLogger<BookReaderService>.Instance);
        SeedCatalog();
    }

    private void SeedCatalog()
    {
        var catIt = new Category { Id = 1, Name = "Công nghệ thông tin" };
        var catLaw = new Category { Id = 2, Name = "Pháp luật & Chính sách" };
        var catEmpty = new Category { Id = 3, Name = "Văn học cổ điển" };
        _db.Categories.AddRange(catIt, catLaw, catEmpty);

        var auth1 = new Author { Id = 1, Name = "ThS. Nguyễn Đức Huy" };
        var auth2 = new Author { Id = 2, Name = "Steve Smith" };
        var auth3 = new Author { Id = 3, Name = "Quốc Hội Việt Nam" };
        _db.Authors.AddRange(auth1, auth2, auth3);

        var b1 = new Book
        {
            Id = 1,
            Title = "Thiết Kế Và Lập Trình Web",
            Description = "Hướng dẫn HTML, CSS và JavaScript căn bản",
            Publisher = "NXB ĐHQG",
            ISBN = "978-604-1234",
            Language = "Tiếng Việt",
            PublicationYear = 2021,
            AverageRating = 4.6,
            ReviewCount = 4,
            Status = BookStatus.Published,
            PdfPath = "books/web.pdf",
            CreatedAt = DateTime.UtcNow.AddDays(-5)
        };
        b1.BookCategories.Add(new BookCategory { CategoryId = 1 });
        b1.BookAuthors.Add(new BookAuthor { AuthorId = 1 });

        var b2 = new Book
        {
            Id = 2,
            Title = "ASP.NET Core Architecture",
            Description = "Tài liệu thiết kế web hiện đại với Clean Architecture",
            Publisher = "Microsoft Press",
            ISBN = "978-150-9999",
            Language = "Tiếng Anh",
            PublicationYear = 2024,
            AverageRating = 5.0,
            ReviewCount = 10,
            Status = BookStatus.Published,
            PdfPath = "books/aspnet.pdf",
            CreatedAt = DateTime.UtcNow.AddDays(-1)
        };
        b2.BookCategories.Add(new BookCategory { CategoryId = 1 });
        b2.BookAuthors.Add(new BookAuthor { AuthorId = 2 });

        var b3 = new Book
        {
            Id = 3,
            Title = "Lập Trình C#",
            Description = "Sách hướng dẫn C# từ cơ bản đến nâng cao",
            Publisher = "NXB Trẻ",
            Language = "Tiếng Việt",
            PublicationYear = 2023,
            AverageRating = 4.2,
            ReviewCount = 2,
            Status = BookStatus.Published,
            PdfPath = "books/csharp.pdf",
            CreatedAt = DateTime.UtcNow.AddDays(-10)
        };
        b3.BookCategories.Add(new BookCategory { CategoryId = 1 });
        b3.BookAuthors.Add(new BookAuthor { AuthorId = 1 });

        var b4 = new Book
        {
            Id = 4,
            Title = "Luật Đất Đai",
            Description = "Văn bản pháp luật về đất đai",
            Publisher = "Công báo",
            Language = "Tiếng Việt",
            PublicationYear = 2024,
            Status = BookStatus.Published,
            PdfPath = "books/law.pdf",
            CreatedAt = DateTime.UtcNow.AddDays(-2)
        };
        b4.BookCategories.Add(new BookCategory { CategoryId = 2 });
        b4.BookAuthors.Add(new BookAuthor { AuthorId = 3 });

        var draft = new Book
        {
            Id = 5,
            Title = "Lập Trình Bí Mật",
            Status = BookStatus.Draft,
            PdfPath = "books/secret.pdf",
            CreatedAt = DateTime.UtcNow
        };
        draft.BookCategories.Add(new BookCategory { CategoryId = 1 });

        _db.Books.AddRange(b1, b2, b3, b4, draft);
        _db.SaveChanges();
    }

    public void Dispose()
    {
        _db.Database.EnsureDeleted();
        _db.Dispose();
        try
        {
            if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true);
        }
        catch { }
    }

    [Fact]
    public async Task GetCatalogAsync_SupportsAccentInsensitiveMultiTokenAndCategorySearch()
    {
        // Accent-insensitive Vietnamese search across Title
        var resNoAccent = await _readerService.GetCatalogAsync(new BookFilterRequest { Search = "lap trinh" });
        Assert.Equal(2, resNoAccent.TotalItems);
        Assert.DoesNotContain(resNoAccent.Books, b => b.Id == 5); // Draft excluded

        // Multi-token search combining title + author
        var resMulti = await _readerService.GetCatalogAsync(new BookFilterRequest { Search = "architecture smith" });
        Assert.Single(resMulti.Books);
        Assert.Equal(2, resMulti.Books[0].Id);

        // Search by category name also finds matching books
        var resCategoryText = await _readerService.GetCatalogAsync(new BookFilterRequest { Search = "phap luat" });
        Assert.Single(resCategoryText.Books);
        Assert.Equal(4, resCategoryText.Books[0].Id);

        // Search by ISBN
        var resIsbn = await _readerService.GetCatalogAsync(new BookFilterRequest { Search = "978-604-1234" });
        Assert.Single(resIsbn.Books);
        Assert.Equal(1, resIsbn.Books[0].Id);
    }

    [Fact]
    public async Task GetCatalogAsync_RelevanceSort_RanksExactAndTitleMatchesAboveDescriptionMatches()
    {
        // "web" is in Title of Book 1 ("Thiết Kế Và Lập Trình Web") and only in Description of Book 2
        var result = await _readerService.GetCatalogAsync(new BookFilterRequest
        {
            Search = "web",
            SortBy = "relevance"
        });

        Assert.Equal(2, result.TotalItems);
        Assert.Equal(1, result.Books[0].Id); // Title match ranks first
        Assert.Equal(2, result.Books[1].Id); // Description match ranks second
    }

    [Fact]
    public async Task GetCatalogAsync_ComputesContextualFacetCountsAndExcludesEmptyTrendingCategories()
    {
        // Searching "luat" narrows CategoryCounts: Law=1, IT=0
        var searchResult = await _readerService.GetCatalogAsync(new BookFilterRequest { Search = "luat" });
        Assert.Equal(1, searchResult.CategoryCounts.GetValueOrDefault(2, 0));
        Assert.Equal(0, searchResult.CategoryCounts.GetValueOrDefault(1, 0));

        // Selecting Category 2 keeps Category 1's contextual count non-zero (3) so sibling options stay clear
        var catFilterResult = await _readerService.GetCatalogAsync(new BookFilterRequest { CategoryIds = [2] });
        Assert.Equal(1, catFilterResult.TotalItems);
        Assert.Equal(3, catFilterResult.CategoryCounts.GetValueOrDefault(1, 0));
        Assert.Equal(1, catFilterResult.CategoryCounts.GetValueOrDefault(2, 0));

        // TrendingCategories must exclude empty Category 3 ("Văn học cổ điển")
        Assert.DoesNotContain(catFilterResult.TrendingCategories, c => c.Id == 3);
        Assert.Equal(1, catFilterResult.TrendingCategories[0].Id);
        Assert.Equal(3, catFilterResult.TrendingCategories[0].BookCount);
    }

    [Fact]
    public async Task GetCatalogAsync_NormalizesInvertedYearRangeAndClampsOutOfRangePage()
    {
        var result = await _readerService.GetCatalogAsync(new BookFilterRequest
        {
            FromYear = 2024,
            ToYear = 2022,
            Page = 99
        });

        Assert.Equal(2022, result.FromYear);
        Assert.Equal(2024, result.ToYear);
        Assert.Equal(1, result.CurrentPage);
        Assert.Equal(3, result.TotalItems); // Books 2 (2024), 3 (2023), 4 (2024)
    }

    [Fact]
    public async Task BooksController_Results_ReturnsPartialCatalogResultsView()
    {
        var controller = new BooksController(
            _readerService,
            userManager: null!,
            tokenService: null!,
            NullLogger<BooksController>.Instance);

        var result = await controller.Results(new BookFilterRequest { CategoryIds = [1], Search = "lap trinh" });

        var partial = Assert.IsType<PartialViewResult>(result);
        Assert.Equal("_CatalogResults", partial.ViewName);
        var model = Assert.IsType<BookListViewModel>(partial.Model);
        Assert.Equal(2, model.TotalItems);
    }

    [Fact]
    public async Task HomeController_Index_ExcludesEmptyCategoriesAndPopulatesViewModel()
    {
        var controller = new HomeController(_db, NullLogger<HomeController>.Instance);

        var result = await controller.Index();

        var view = Assert.IsType<ViewResult>(result);
        var model = Assert.IsType<HomeIndexViewModel>(view.Model);
        Assert.Equal(4, model.LatestBooks.Count); // Published only (excludes draft #5)
        Assert.DoesNotContain(model.Categories, c => c.Id == 3); // Empty category excluded
        Assert.Equal(1, model.Categories[0].Id);
        Assert.Equal(3, model.Categories[0].BookCount);
    }
}
