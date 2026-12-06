using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using QuanLyThuVien.Data;
using QuanLyThuVien.Models;
using QuanLyThuVien.Models.Options;
using QuanLyThuVien.Models.ViewModels;
using QuanLyThuVien.Services.Ai;
using QuanLyThuVien.Services.Infrastructure;
using QuanLyThuVien.Services.Library;
using Xunit;

namespace QuanLyThuVien.Tests;

public class BookMultiCategoryTests : IDisposable
{
    private readonly ApplicationDbContext _db;
    private readonly FileStorageService _storageService;
    private readonly BookAdminService _adminService;
    private readonly BookReaderService _readerService;
    private readonly string _testTempDir;

    public BookMultiCategoryTests()
    {
        var dbOptions = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(databaseName: $"BookMultiCatTestDb_{Guid.NewGuid()}")
            .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning))
            .Options;

        _db = new ApplicationDbContext(dbOptions);

        _testTempDir = Path.Combine(Path.GetTempPath(), $"QltvMultiCatTest_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_testTempDir);
        Directory.CreateDirectory(Path.Combine(_testTempDir, "books"));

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

        _storageService = new FileStorageService(env, config);
        var qdrant = new QdrantService(Options.Create(new QdrantOptions()), NullLogger<QdrantService>.Instance);
        var indexingQueue = new IndexingQueue();

        _adminService = new BookAdminService(_db, _storageService, qdrant, indexingQueue, NullLogger<BookAdminService>.Instance);
        _readerService = new BookReaderService(_db, _storageService, NullLogger<BookReaderService>.Instance);

        SeedTestData();
    }

    private void SeedTestData()
    {
        var cat1 = new Category { Id = 1, Name = "Công nghệ thông tin" };
        var cat2 = new Category { Id = 2, Name = "Khoa học vũ trụ" };
        var cat3 = new Category { Id = 3, Name = "Kinh tế & Quản trị" };
        _db.Categories.AddRange(cat1, cat2, cat3);

        var author1 = new Author { Id = 1, Name = "Tác Giả Một" };
        var author2 = new Author { Id = 2, Name = "Tác Giả Hai" };
        _db.Authors.AddRange(author1, author2);

        _db.SaveChanges();
    }

    public void Dispose()
    {
        _db.Database.EnsureDeleted();
        _db.Dispose();
        try
        {
            if (Directory.Exists(_testTempDir))
            {
                Directory.Delete(_testTempDir, recursive: true);
            }
        }
        catch { }
    }

    [Fact]
    public async Task CreateBook_WithMultipleCategoriesAndNewCategory_AssociatesAllCategories()
    {
        // Giả lập file PDF tạm thời
        var dummyPdf = Path.Combine(_testTempDir, "test.pdf");
        await File.WriteAllTextAsync(dummyPdf, "%PDF-1.4 test");

        using var stream = File.OpenRead(dummyPdf);
        var formFile = new Microsoft.AspNetCore.Http.FormFile(stream, 0, stream.Length, "PdfFile", "test.pdf")
        {
            Headers = new Microsoft.AspNetCore.Http.HeaderDictionary(),
            ContentType = "application/pdf"
        };

        var model = new AdminBookFormViewModel
        {
            Title = "Kỹ nghệ phần mềm và Quản trị dự án",
            SelectedCategoryIds = [1, 3], // IT và Kinh tế
            NewCategoryName = "Kỹ năng mềm", // Tự động tạo thêm thể loại mới
            SelectedAuthorIds = [1],
            RightsSource = "Bản quyền mở",
            PdfFile = formFile
        };

        var result = await _adminService.CreateBookAsync(model, "admin-1");

        Assert.True(result.Success);

        var createdBook = await _db.Books
            .Include(b => b.BookCategories)
            .ThenInclude(bc => bc.Category)
            .FirstOrDefaultAsync(b => b.Id == result.Data);

        Assert.NotNull(createdBook);
        Assert.Equal(3, createdBook!.BookCategories.Count);
        Assert.Contains(createdBook.BookCategories, bc => bc.Category.Name == "Công nghệ thông tin");
        Assert.Contains(createdBook.BookCategories, bc => bc.Category.Name == "Kinh tế & Quản trị");
        Assert.Contains(createdBook.BookCategories, bc => bc.Category.Name == "Kỹ năng mềm");
    }

    [Fact]
    public async Task UpdateBook_ChangesMultipleCategoriesSuccessfully()
    {
        // Tạo sách ban đầu thuộc Cat 1
        var book = new Book
        {
            Id = 10,
            Title = "Sách Thử Nghiệm",
            PdfPath = "books/test.pdf",
            Status = BookStatus.Published,
            RightsSource = "Giấy phép CC BY",
            UploadedById = "admin-1",
            CreatedAt = DateTime.UtcNow
        };
        book.BookCategories.Add(new BookCategory { CategoryId = 1 });
        book.BookAuthors.Add(new BookAuthor { AuthorId = 1 });
        _db.Books.Add(book);
        await _db.SaveChangesAsync();

        // Cập nhật: Đổi sang Cat 2 và Cat 3
        var updateModel = new AdminBookFormViewModel
        {
            Id = 10,
            Title = "Sách Thử Nghiệm Đã Sửa",
            SelectedCategoryIds = [2, 3],
            SelectedAuthorIds = [1],
            RightsSource = "Giấy phép CC BY"
        };

        var updateResult = await _adminService.UpdateBookAsync(updateModel);

        Assert.True(updateResult.Success);

        var updated = await _db.Books
            .Include(b => b.BookCategories)
            .FirstOrDefaultAsync(b => b.Id == 10);

        Assert.NotNull(updated);
        Assert.Equal(2, updated!.BookCategories.Count);
        Assert.DoesNotContain(updated.BookCategories, bc => bc.CategoryId == 1);
        Assert.Contains(updated.BookCategories, bc => bc.CategoryId == 2);
        Assert.Contains(updated.BookCategories, bc => bc.CategoryId == 3);
    }

    [Fact]
    public async Task FilterCatalog_ByAnyCategory_FindsMultiCategoryBook()
    {
        // Sách thuộc cả Cat 1 và Cat 2
        var book = new Book
        {
            Id = 20,
            Title = "Khoa học máy tính không gian",
            PdfPath = "books/space_cs.pdf",
            Status = BookStatus.Published,
            RightsSource = "Public Domain",
            UploadedById = "admin-1",
            CreatedAt = DateTime.UtcNow
        };
        book.BookCategories.Add(new BookCategory { CategoryId = 1 });
        book.BookCategories.Add(new BookCategory { CategoryId = 2 });
        book.BookAuthors.Add(new BookAuthor { AuthorId = 1 });
        _db.Books.Add(book);
        await _db.SaveChangesAsync();

        // Lọc theo Cat 1 (Công nghệ thông tin)
        var filterByCat1 = await _readerService.GetCatalogAsync(new BookFilterRequest { CategoryId = 1, Page = 1 });
        Assert.Contains(filterByCat1.Books, b => b.Id == 20);

        // Lọc theo Cat 2 (Khoa học vũ trụ)
        var filterByCat2 = await _readerService.GetCatalogAsync(new BookFilterRequest { CategoryId = 2, Page = 1 });
        Assert.Contains(filterByCat2.Books, b => b.Id == 20);

        // Lọc theo Cat 3 (Kinh tế & Quản trị) - Không được chứa sách này
        var filterByCat3 = await _readerService.GetCatalogAsync(new BookFilterRequest { CategoryId = 3, Page = 1 });
        Assert.DoesNotContain(filterByCat3.Books, b => b.Id == 20);
    }
}
