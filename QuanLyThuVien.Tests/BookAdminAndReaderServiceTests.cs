using Microsoft.AspNetCore.Hosting;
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

public class BookAdminAndReaderServiceTests : IDisposable
{
    private readonly ApplicationDbContext _db;
    private readonly FileStorageService _storageService;
    private readonly BookAdminService _adminService;
    private readonly BookReaderService _readerService;
    private readonly string _testTempDir;

    public BookAdminAndReaderServiceTests()
    {
        var dbOptions = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(databaseName: $"BookAdminReaderTestDb_{Guid.NewGuid()}")
            .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning))
            .Options;

        _db = new ApplicationDbContext(dbOptions);

        _testTempDir = Path.Combine(Path.GetTempPath(), $"QltvAdminTest_{Guid.NewGuid():N}");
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
        var cat = new Category { Id = 1, Name = "Công nghệ thông tin" };
        _db.Categories.Add(cat);

        var author1 = new Author { Id = 1, Name = "Nguyễn Văn A" };
        var author2 = new Author { Id = 2, Name = "Trần Thị B" };
        _db.Authors.AddRange(author1, author2);

        var publishedBook = new Book
        {
            Id = 1,
            Title = "Sách Đã Xuất Bản",
            PdfPath = "books/pub.pdf",
            Status = BookStatus.Published,
            RightsSource = "Giấy phép CC BY",
            UploadedById = "user-1",
            CreatedAt = DateTime.UtcNow
        };
        publishedBook.BookCategories.Add(new BookCategory { CategoryId = 1 });
        publishedBook.BookAuthors.Add(new BookAuthor { AuthorId = 1 });

        var draftBook = new Book
        {
            Id = 2,
            Title = "Sách Bản Nháp",
            PdfPath = "books/draft.pdf",
            Status = BookStatus.Draft,
            UploadedById = "uploader-99",
            CreatedAt = DateTime.UtcNow
        };
        draftBook.BookCategories.Add(new BookCategory { CategoryId = 1 });
        draftBook.BookAuthors.Add(new BookAuthor { AuthorId = 2 });

        _db.Books.AddRange(publishedBook, draftBook);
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
    public async Task UpdateBookAsync_Fails_WhenNoAuthorsProvided()
    {
        // Arrange
        var model = new AdminBookFormViewModel
        {
            Id = 1,
            Title = "Sách Cập Nhật Không Tác Giả",
            SelectedCategoryIds = [1],
            RightsSource = "Giấy phép CC BY",
            SelectedAuthorIds = [0], // Không có tác giả hợp lệ
            NewAuthorName = null
        };

        // Act
        var result = await _adminService.UpdateBookAsync(model);

        // Assert
        Assert.False(result.Success);
        Assert.Contains("ít nhất một tác giả", result.ErrorMessage);
    }

    [Fact]
    public async Task UpdateBookAsync_CombinesSelectedAndNewAuthors()
    {
        // Arrange
        var model = new AdminBookFormViewModel
        {
            Id = 1,
            Title = "Sách Cập Nhật Nhiều Tác Giả",
            SelectedCategoryIds = [1],
            RightsSource = "Giấy phép CC BY",
            SelectedAuthorIds = [1],
            NewAuthorName = "Tác Giả Mới Toanh"
        };

        // Act
        var result = await _adminService.UpdateBookAsync(model);

        // Assert
        Assert.True(result.Success);
        var updatedBook = await _db.Books.Include(b => b.BookAuthors).FirstOrDefaultAsync(b => b.Id == 1);
        Assert.NotNull(updatedBook);
        Assert.Equal(2, updatedBook!.BookAuthors.Count); // Cả tác giả cũ và mới đều được liên kết
    }

    [Fact]
    public async Task UpdateBookAsync_Fails_WhenClearingRightsSourceOnPublishedBook()
    {
        // Arrange
        var model = new AdminBookFormViewModel
        {
            Id = 1,
            Title = "Sách Đã Xuất Bản Bị Xóa Quyền",
            SelectedCategoryIds = [1],
            RightsSource = "   ", // Cố tình xóa RightsSource
            SelectedAuthorIds = [1]
        };

        // Act
        var result = await _adminService.UpdateBookAsync(model);

        // Assert
        Assert.False(result.Success);
        Assert.Contains("quyền phân phối", result.ErrorMessage);
    }

    [Fact]
    public async Task GetBookDetailsAsync_AllowsUploaderToViewDraftBook()
    {
        // Act: Người dùng uploader-99 xem bản nháp mà chính họ đã gửi
        var details = await _readerService.GetBookDetailsAsync(2, currentUserId: "uploader-99", isAdmin: false);

        // Assert: Uploader phải xem được sách của mình
        Assert.NotNull(details);
        Assert.Equal("Sách Bản Nháp", details!.Book.Title);

        // Khách hoặc người dùng khác không xem được
        var otherDetails = await _readerService.GetBookDetailsAsync(2, currentUserId: "other-user", isAdmin: false);
        Assert.Null(otherDetails);
    }

    [Fact]
    public async Task AddOrUpdateReviewAsync_RejectsCommentExceeding2000Chars()
    {
        // Arrange
        var longComment = new string('A', 2005);

        // Act
        var result = await _readerService.AddOrUpdateReviewAsync(1, "user-1", 5, longComment);

        // Assert
        Assert.False(result.Success);
        Assert.Contains("2000 ký tự", result.ErrorMessage);
    }

    [Fact]
    public async Task TaxonomyManagement_SavesRenamesAndProtectsReferencedItems()
    {
        // 1. Tạo mới & cập nhật thể loại
        var catCreate = await _adminService.SaveCategoryAsync(null, "Khoa học dữ liệu", "Sách về phân tích dữ liệu");
        Assert.True(catCreate.Success);
        Assert.NotNull(catCreate.Data);

        // 2. reuseIfExists chọn lại mục sẵn có thay vì báo trùng
        var catReuse = await _adminService.SaveCategoryAsync(null, "  khoa học dữ liệu ", reuseIfExists: true);
        Assert.True(catReuse.Success);
        Assert.Equal(catCreate.Data!.Id, catReuse.Data!.Id);

        // 3. Không được xóa thể loại đang gắn với sách (#1)
        var blockedCatDelete = await _adminService.DeleteCategoryAsync(1);
        Assert.False(blockedCatDelete.Success);
        Assert.Contains("đầu sách đang gắn", blockedCatDelete.ErrorMessage);

        // 4. Xóa được thể loại chưa gắn sách nào
        var deletedCat = await _adminService.DeleteCategoryAsync(catCreate.Data.Id);
        Assert.True(deletedCat.Success);

        // 5. Tạo, sửa tiểu sử tác giả & chặn xóa tác giả đang gắn sách
        var authorCreate = await _adminService.SaveAuthorAsync(null, "Lê Văn C", "Chuyên gia hệ thống");
        Assert.True(authorCreate.Success);
        var authorUpdate = await _adminService.SaveAuthorAsync(authorCreate.Data!.Id, "Lê Văn C (Updated)", "Tiểu sử mới");
        Assert.True(authorUpdate.Success);
        Assert.Equal("Lê Văn C (Updated)", authorUpdate.Data!.Name);

        var blockedAuthorDelete = await _adminService.DeleteAuthorAsync(1);
        Assert.False(blockedAuthorDelete.Success);
        Assert.Contains("đầu sách đang gắn", blockedAuthorDelete.ErrorMessage);

        var deletedAuthor = await _adminService.DeleteAuthorAsync(authorCreate.Data.Id);
        Assert.True(deletedAuthor.Success);

        var snapshot = await _adminService.GetTaxonomySnapshotAsync();
        Assert.Contains(snapshot.Categories, c => c.Id == 1 && c.BookCount == 2);
        Assert.DoesNotContain(snapshot.Authors, a => a.Id == authorCreate.Data.Id);
    }

    [Fact]
    public async Task GetPersonalShelfAsync_ReturnsReadingFavoritesAndRequestsInOneView()
    {
        _db.ReadingHistories.Add(new ReadingHistory { UserId = "user-1", BookId = 1, LastPage = 42, LastReadAt = DateTime.UtcNow });
        _db.Favorites.Add(new Favorite { UserId = "user-1", BookId = 1, CreatedAt = DateTime.UtcNow });
        _db.BookRequests.Add(new BookRequest { UserId = "user-1", Title = "Sách Đề Xuất", PdfPath = "requests/a.pdf", PdfSize = 100, Status = RequestStatus.Pending });
        await _db.SaveChangesAsync();

        var shelf = await _readerService.GetPersonalShelfAsync("user-1", "favorites");

        Assert.Equal("favorites", shelf.ActiveTab);
        Assert.Single(shelf.ReadingHistories);
        Assert.Equal(42, shelf.ReadingHistories[0].LastPage);
        Assert.Single(shelf.Favorites);
        Assert.Single(shelf.BookRequests);
    }

    [Fact]
    public async Task GetBookDetailsAsync_BlocksHiddenBookEvenForOriginalUploader()
    {
        var hiddenBook = new Book
        {
            Id = 50,
            Title = "Sách đã bị ẩn",
            PdfPath = "books/hidden.pdf",
            PdfSize = 100,
            Status = BookStatus.Hidden,
            UploadedById = "uploader-99",
            CreatedAt = DateTime.UtcNow
        };
        _db.Books.Add(hiddenBook);
        await _db.SaveChangesAsync();

        var uploaderDetails = await _readerService.GetBookDetailsAsync(50, "uploader-99", isAdmin: false);
        Assert.Null(uploaderDetails);

        var adminDetails = await _readerService.GetBookDetailsAsync(50, "admin-1", isAdmin: true);
        Assert.NotNull(adminDetails);
    }

    [Fact]
    public async Task DownloadControls_RespectAllowDownloadAndDraftState()
    {
        var readOnlyPdfFullPath = Path.Combine(_testTempDir, "books", "readonly.pdf");
        await File.WriteAllTextAsync(readOnlyPdfFullPath, "%PDF-1.4\n%%EOF");

        _db.Books.AddRange(
            new Book
            {
                Id = 51,
                Title = "Sách chỉ đọc",
                PdfPath = "books/readonly.pdf",
                PdfSize = 15,
                Status = BookStatus.Published,
                AllowDownload = false,
                RightsSource = "Nhà xuất bản",
                RightsConfirmedAt = DateTime.UtcNow,
                CreatedAt = DateTime.UtcNow
            },
            new Book
            {
                Id = 52,
                Title = "Bản nháp của contributor",
                PdfPath = "books/readonly.pdf",
                PdfSize = 15,
                Status = BookStatus.Draft,
                AllowDownload = true,
                UploadedById = "uploader-99",
                CreatedAt = DateTime.UtcNow
            });
        await _db.SaveChangesAsync();

        Assert.False(await _readerService.CanDownloadBookAsync(51, isAdmin: false, "user-1"));
        Assert.False(await _readerService.CanDownloadBookAsync(51, isAdmin: true, "admin-1"));
        Assert.False(await _readerService.CanDownloadBookAsync(52, isAdmin: false, "uploader-99"));
        Assert.True(await _readerService.CanDownloadBookAsync(52, isAdmin: true, "admin-1"));

        var blockedStream = await _readerService.GetDownloadStreamAsync(51, isAdmin: false, "user-1");
        Assert.False(blockedStream.Success);

        var blockedAdminStream = await _readerService.GetDownloadStreamAsync(51, isAdmin: true, "admin-1");
        Assert.False(blockedAdminStream.Success);
    }

    [Fact]
    public async Task PublishBookAsync_RequiresBothRightsSourceAndConfirmRights()
    {
        _db.Books.Add(new Book
        {
            Id = 53,
            Title = "Nháp chưa tích ConfirmRights",
            PdfPath = "books/draft.pdf",
            PdfSize = 100,
            Status = BookStatus.Draft,
            RightsSource = "Nguồn hợp lệ",
            RightsConfirmedAt = null,
            CreatedAt = DateTime.UtcNow
        });
        await _db.SaveChangesAsync();

        var blocked = await _adminService.PublishBookAsync(53);
        Assert.False(blocked.Success);

        var entity = await _db.Books.FindAsync(53);
        entity!.RightsConfirmedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();

        var published = await _adminService.PublishBookAsync(53);
        Assert.True(published.Success);
        Assert.Equal(BookStatus.Published, (await _db.Books.FindAsync(53))!.Status);
    }

    [Fact]
    public async Task CreateBookAsync_WithPublishNowAndConfirmedRights_PublishesImmediately()
    {
        await using var pdfStream = await OpenTestPdfStreamAsync("publish-now.pdf");
        var formFile = CreatePdfFormFile(pdfStream, "publish-now.pdf");

        var model = new AdminBookFormViewModel
        {
            Title = "Sách Công Bố Ngay",
            SelectedCategoryIds = [1],
            SelectedAuthorIds = [1],
            RightsSource = "Public Domain",
            ConfirmRights = true,
            AllowDownload = false,
            PublishNow = true,
            PdfFile = formFile
        };

        var result = await _adminService.CreateBookAsync(model, "admin-1");
        Assert.True(result.Success);

        var created = await _db.Books.FindAsync(result.Data);
        Assert.NotNull(created);
        Assert.Equal(BookStatus.Published, created!.Status);
        Assert.False(created.AllowDownload);
        Assert.NotNull(created.RightsConfirmedAt);
    }

    [Fact]
    public async Task UpdateBookAsync_WhenPdfReplaced_ClearsLastIndexedAt()
    {
        var book = await _db.Books.FindAsync(1);
        book!.LastIndexedAt = DateTime.UtcNow.AddDays(-1);
        await _db.SaveChangesAsync();

        await using var pdfStream = await OpenTestPdfStreamAsync("replacement.pdf");
        var model = new AdminBookFormViewModel
        {
            Id = 1,
            Title = book.Title,
            SelectedCategoryIds = [1],
            SelectedAuthorIds = [1],
            RightsSource = book.RightsSource,
            ConfirmRights = true,
            AllowDownload = true,
            PdfFile = CreatePdfFormFile(pdfStream, "replacement.pdf")
        };

        var result = await _adminService.UpdateBookAsync(model);
        Assert.True(result.Success);

        var updated = await _db.Books.FindAsync(1);
        Assert.Null(updated!.LastIndexedAt);
    }

    private async Task<FileStream> OpenTestPdfStreamAsync(string fileName)
    {
        var path = Path.Combine(_testTempDir, fileName);
        await File.WriteAllTextAsync(path, "%PDF-1.4\n%%EOF");
        return File.OpenRead(path);
    }

    private static Microsoft.AspNetCore.Http.FormFile CreatePdfFormFile(Stream stream, string fileName)
    {
        return new Microsoft.AspNetCore.Http.FormFile(stream, 0, stream.Length, "PdfFile", fileName)
        {
            Headers = new Microsoft.AspNetCore.Http.HeaderDictionary(),
            ContentType = "application/pdf"
        };
    }
}
