using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using QuanLyThuVien.Data;
using QuanLyThuVien.Models;
using QuanLyThuVien.Services.Infrastructure;
using QuanLyThuVien.Services.Library;
using Xunit;

namespace QuanLyThuVien.Tests;

public class TestWebHostEnvironment : IWebHostEnvironment
{
    public string EnvironmentName { get; set; } = "Testing";
    public string ApplicationName { get; set; } = "QuanLyThuVien";
    public string WebRootPath { get; set; } = string.Empty;
    public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
    public string ContentRootPath { get; set; } = string.Empty;
    public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
}

public class BookRequestServiceTests : IDisposable
{
    private readonly ApplicationDbContext _db;
    private readonly FileStorageService _storageService;
    private readonly BookRequestService _service;
    private readonly string _testTempDir;

    public BookRequestServiceTests()
    {
        var dbOptions = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(databaseName: $"BookRequestTestDb_{Guid.NewGuid()}")
            .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning))
            .Options;

        _db = new ApplicationDbContext(dbOptions);

        _testTempDir = Path.Combine(Path.GetTempPath(), $"QltvTest_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_testTempDir);
        Directory.CreateDirectory(Path.Combine(_testTempDir, "books"));
        Directory.CreateDirectory(Path.Combine(_testTempDir, "requests"));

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
        _service = new BookRequestService(_db, _storageService, NullLogger<BookRequestService>.Instance);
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
    public async Task ApproveRequestAsync_AssignsCorrectCategorySpecifiedByAdmin()
    {
        // Arrange
        var catIt = new Category { Id = 1, Name = "Công nghệ thông tin" };
        var catScience = new Category { Id = 2, Name = "Khoa học vũ trụ" };
        _db.Categories.AddRange(catIt, catScience);

        // Tạo file PDF giả lập trong requests
        var requestFileName = $"{Guid.NewGuid():N}.pdf";
        var requestFileFullPath = Path.Combine(_testTempDir, "requests", requestFileName);
        await File.WriteAllTextAsync(requestFileFullPath, "%PDF-fake-content");

        var request = new BookRequest
        {
            Id = 1,
            Title = "Lập trình Rust nâng cao",
            AuthorName = "Steve Klabnik",
            UserId = "user-test",
            PdfPath = $"requests/{requestFileName}",
            PdfSize = 1024,
            Status = RequestStatus.Pending,
            CreatedAt = DateTime.UtcNow
        };
        _db.BookRequests.Add(request);
        await _db.SaveChangesAsync();

        // Act: Admin duyệt và chọn Category 2 (Khoa học vũ trụ) thay vì Category 1 mặc định
        var result = await _service.ApproveRequestAsync(request.Id, "Duyệt nội dung tốt", "admin-1", categoryIds: [2], createBook: true);

        // Assert
        Assert.True(result.Success);
        Assert.NotNull(result.Data);

        var createdBook = await _db.Books.Include(b => b.BookCategories).FirstOrDefaultAsync(b => b.Id == result.Data!.Value);
        Assert.NotNull(createdBook);
        Assert.Contains(createdBook!.BookCategories, bc => bc.CategoryId == 2); // Phải chứa Category 2 mà Admin đã chọn!
        Assert.Equal(RequestStatus.Approved, request.Status);
    }

    [Fact]
    public async Task GetUserRequestsAsync_IncludesCreatedBook()
    {
        // Arrange
        var book = new Book
        {
            Id = 100,
            Title = "Sách đã tạo",
            PdfPath = "books/sample.pdf",
            Status = BookStatus.Published,
            CreatedAt = DateTime.UtcNow
        };
        book.BookCategories.Add(new BookCategory { CategoryId = 1 });
        _db.Books.Add(book);

        var request = new BookRequest
        {
            Id = 10,
            Title = "Đề xuất sách",
            UserId = "user-abc",
            PdfPath = "requests/sample.pdf",
            PdfSize = 100,
            Status = RequestStatus.Approved,
            CreatedBookId = 100,
            CreatedAt = DateTime.UtcNow
        };
        _db.BookRequests.Add(request);
        await _db.SaveChangesAsync();

        // Act
        var userRequests = await _service.GetUserRequestsAsync("user-abc");

        // Assert
        Assert.Single(userRequests);
        Assert.NotNull(userRequests[0].CreatedBook);
        Assert.Equal("Sách đã tạo", userRequests[0].CreatedBook!.Title);
    }

    [Fact]
    public async Task GetAdminRequestDetailsAsync_PreselectsMatchingAuthorAndApproveUsesExplicitAuthors()
    {
        var cat = new Category { Id = 3, Name = "Văn học" };
        var existingAuthor = new Author { Id = 5, Name = "Nguyễn Nhật Ánh" };
        var requester = new ApplicationUser { Id = "user-xyz", UserName = "user-xyz", FullName = "Độc giả Test" };
        _db.Categories.Add(cat);
        _db.Authors.Add(existingAuthor);
        _db.Users.Add(requester);

        var reqFileName = $"{Guid.NewGuid():N}.pdf";
        await File.WriteAllTextAsync(Path.Combine(_testTempDir, "requests", reqFileName), "%PDF-fake");

        var req = new BookRequest
        {
            Id = 20,
            Title = "Mắt Biếc",
            AuthorName = "  nguyễn nhật ánh ",
            UserId = "user-xyz",
            PdfPath = $"requests/{reqFileName}",
            PdfSize = 512,
            Status = RequestStatus.Pending,
            CreatedAt = DateTime.UtcNow
        };
        _db.BookRequests.Add(req);
        await _db.SaveChangesAsync();

        var details = await _service.GetAdminRequestDetailsAsync(20);
        Assert.NotNull(details);
        Assert.Contains(5, details!.PreselectedAuthorIds);

        var approve = await _service.ApproveRequestAsync(20, "OK", "admin-1", categoryIds: [3], authorIds: [5]);
        Assert.True(approve.Success);

        var created = await _db.Books.Include(b => b.BookAuthors).FirstOrDefaultAsync(b => b.Id == approve.Data!.Value);
        Assert.NotNull(created);
        Assert.Contains(created!.BookAuthors, ba => ba.AuthorId == 5);
    }

    [Fact]
    public async Task ApproveRequestAsync_RequiresAtLeastOneCategory_WhenCreatingBook()
    {
        var req = new BookRequest
        {
            Id = 21,
            UserId = "user-1",
            Title = "Sách thiếu thể loại",
            PdfPath = "requests/missing-cat.pdf",
            OriginalFileName = "missing-cat.pdf",
            PdfSize = 512,
            Status = RequestStatus.Pending,
            CreatedAt = DateTime.UtcNow
        };
        _db.BookRequests.Add(req);
        await _db.SaveChangesAsync();

        var result = await _service.ApproveRequestAsync(21, "Duyệt", "admin-1", categoryIds: [], createBook: true);

        Assert.False(result.Success);
        var updatedReq = await _db.BookRequests.FindAsync(21);
        Assert.Equal(RequestStatus.Pending, updatedReq!.Status);
        Assert.Null(updatedReq.CreatedBookId);
    }

    [Fact]
    public async Task ApproveRequestAsync_MovesPdfWithoutLeavingDuplicateCopyInRequestsFolder()
    {
        var reqPdfFullPath = Path.Combine(_testTempDir, "requests", "move-check.pdf");
        Directory.CreateDirectory(Path.GetDirectoryName(reqPdfFullPath)!);
        await File.WriteAllTextAsync(reqPdfFullPath, "%PDF-1.4\n%%EOF");

        var req = new BookRequest
        {
            Id = 22,
            UserId = "user-1",
            Title = "Sách kiểm tra move PDF",
            PdfPath = "requests/move-check.pdf",
            OriginalFileName = "move-check.pdf",
            PdfSize = 15,
            Status = RequestStatus.Pending,
            CreatedAt = DateTime.UtcNow
        };
        _db.BookRequests.Add(req);
        await _db.SaveChangesAsync();

        var result = await _service.ApproveRequestAsync(22, "OK", "admin-1", categoryIds: [2], createBook: true);

        Assert.True(result.Success);
        Assert.False(File.Exists(reqPdfFullPath));

        var createdBook = await _db.Books.FindAsync(result.Data!.Value);
        Assert.NotNull(createdBook);
        Assert.StartsWith("books/", createdBook!.PdfPath);

        var movedFullPath = _storageService.GetSafeStorageFullPath(createdBook.PdfPath);
        Assert.NotNull(movedFullPath);
        Assert.True(File.Exists(movedFullPath));

        var updatedReq = await _db.BookRequests.FindAsync(22);
        Assert.Equal(createdBook.PdfPath, updatedReq!.PdfPath);
    }

    [Fact]
    public void FileStorageService_RejectsSiblingPrefixTraversalPath()
    {
        var siblingDir = _testTempDir + "_other";
        Directory.CreateDirectory(siblingDir);
        try
        {
            var resolved = _storageService.GetSafeStorageFullPath($"../{Path.GetFileName(siblingDir)}/secret.pdf");
            Assert.Null(resolved);
        }
        finally
        {
            if (Directory.Exists(siblingDir)) Directory.Delete(siblingDir, recursive: true);
        }
    }
}
