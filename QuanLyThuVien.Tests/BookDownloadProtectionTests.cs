using System.Security.Claims;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using QuanLyThuVien.Common;
using QuanLyThuVien.Controllers;
using QuanLyThuVien.Data;
using QuanLyThuVien.Models;
using QuanLyThuVien.Models.ViewModels;
using QuanLyThuVien.Services.Infrastructure;
using QuanLyThuVien.Services.Library;
using Xunit;

namespace QuanLyThuVien.Tests;

public class BookDownloadProtectionTests : IDisposable
{
    private readonly ServiceProvider _provider;
    private readonly IServiceScope _scope;
    private readonly ApplicationDbContext _db;
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly IDownloadTokenService _tokenService;
    private readonly BookReaderService _readerService;
    private readonly string _tempDir;

    public BookDownloadProtectionTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"qltv-dl-prot-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(_tempDir, "books"));
        Directory.CreateDirectory(Path.Combine(_tempDir, "wwwroot"));

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDataProtection();
        services.AddMemoryCache();
        services.AddControllersWithViews();
        services.AddDbContext<ApplicationDbContext>(opts =>
            opts.UseInMemoryDatabase($"DownloadProtectionTestDb_{Guid.NewGuid()}"));

        services.AddIdentity<ApplicationUser, IdentityRole>()
            .AddEntityFrameworkStores<ApplicationDbContext>()
            .AddDefaultTokenProviders();

        _provider = services.BuildServiceProvider();
        _scope = _provider.CreateScope();
        var sp = _scope.ServiceProvider;

        _db = sp.GetRequiredService<ApplicationDbContext>();
        _userManager = sp.GetRequiredService<UserManager<ApplicationUser>>();
        var roleManager = sp.GetRequiredService<RoleManager<IdentityRole>>();

        foreach (var roleName in new[] { "Admin", "User" })
        {
            roleManager.CreateAsync(new IdentityRole(roleName)).GetAwaiter().GetResult();
        }

        _tokenService = new DownloadTokenService(
            sp.GetRequiredService<IDataProtectionProvider>(),
            sp.GetRequiredService<IMemoryCache>(),
            NullLogger<DownloadTokenService>.Instance);

        var env = new StubWebHostEnvironment(_tempDir, Path.Combine(_tempDir, "wwwroot"));
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["FileStorage:RootPath"] = _tempDir })
            .Build();
        var storage = new FileStorageService(env, config, NullLogger<FileStorageService>.Instance);
        _readerService = new BookReaderService(_db, storage, NullLogger<BookReaderService>.Instance);

        SeedData().GetAwaiter().GetResult();
    }

    private async Task SeedData()
    {
        var pdfFullPath = Path.Combine(_tempDir, "books", "sample.pdf");
        await File.WriteAllTextAsync(pdfFullPath, "%PDF-1.4\n1 0 obj\n<<>>\nendobj\n%%EOF");

        var reader = new ApplicationUser { Id = "user-1", UserName = "user1@local", Email = "user1@local", FullName = "Reader", IsActive = true };
        var admin = new ApplicationUser { Id = "admin-1", UserName = "admin@local", Email = "admin@local", FullName = "Admin", IsActive = true };
        await _userManager.CreateAsync(reader, "User@123456");
        await _userManager.AddToRoleAsync(reader, "User");
        await _userManager.CreateAsync(admin, "Admin@123456");
        await _userManager.AddToRoleAsync(admin, "Admin");

        _db.Books.AddRange(
            new Book
            {
                Id = 6,
                Title = "Tài liệu chỉ đọc",
                PdfPath = "books/sample.pdf",
                PdfSize = 35,
                Status = BookStatus.Published,
                AllowDownload = false,
                RightsSource = "Nội bộ",
                RightsConfirmedAt = DateTime.UtcNow,
                CreatedAt = DateTime.UtcNow
            },
            new Book
            {
                Id = 1,
                Title = "Tài liệu cho phép tải",
                PdfPath = "books/sample.pdf",
                PdfSize = 35,
                Status = BookStatus.Published,
                AllowDownload = true,
                RightsSource = "Công khai",
                RightsConfirmedAt = DateTime.UtcNow,
                CreatedAt = DateTime.UtcNow
            });
        await _db.SaveChangesAsync();
    }

    private BooksController CreateController(ApplicationUser user, string role, Dictionary<string, string>? headers = null)
    {
        var controller = new BooksController(_readerService, _userManager, _tokenService, NullLogger<BooksController>.Instance);
        var httpContext = new DefaultHttpContext { RequestServices = _scope.ServiceProvider };
        if (headers != null)
        {
            foreach (var kv in headers)
            {
                httpContext.Request.Headers[kv.Key] = kv.Value;
            }
        }

        var identity = new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.NameIdentifier, user.Id),
            new Claim(ClaimTypes.Name, user.Email ?? user.Id),
            new Claim(ClaimTypes.Role, role)
        }, "TestAuth");
        httpContext.User = new ClaimsPrincipal(identity);

        controller.ControllerContext = new ControllerContext
        {
            HttpContext = httpContext,
            RouteData = new RouteData(),
            ActionDescriptor = new ControllerActionDescriptor()
        };
        controller.Url = new StubUrlHelper();
        controller.TempData = new TempDataDictionary(httpContext, new StubTempDataProvider());
        return controller;
    }

    [Theory]
    [InlineData("user-1", "User")]
    [InlineData("admin-1", "Admin")]
    public async Task RequestDownload_And_Download_RejectDisallowedBook_ForAllRoles(string userId, string role)
    {
        var user = (await _userManager.FindByIdAsync(userId))!;
        var controller = CreateController(user, role);

        var requestResult = await controller.RequestDownload(6);
        Assert.IsType<NotFoundObjectResult>(requestResult);

        var forgedBook1Token = _tokenService.GenerateDownloadToken(1, user.Id);
        var idorResult = await controller.Download(6, forgedBook1Token);
        Assert.IsType<ForbidResult>(idorResult);

        var validTokenIfGrantedEarlier = _tokenService.GenerateDownloadToken(6, user.Id);
        var disallowedDownload = await controller.Download(6, validTokenIfGrantedEarlier);
        Assert.IsType<NotFoundObjectResult>(disallowedDownload);
    }

    [Fact]
    public async Task StreamPdf_BlocksDirectDownloadEmbedsAndMissingOrWrongTokens()
    {
        var user = (await _userManager.FindByIdAsync("user-1"))!;

        // 1. Direct URL navigation -> Redirect to Read
        var docController = CreateController(user, "User", new() { ["Sec-Fetch-Dest"] = "document" });
        var redirectResult = Assert.IsType<RedirectToActionResult>(await docController.StreamPdf(6));
        Assert.Equal("Read", redirectResult.ActionName);

        // 2. Embedded iframe / embed / object -> 403 Forbidden
        foreach (var dest in new[] { "iframe", "embed", "object", "frame", "fencedframe" })
        {
            var embedController = CreateController(user, "User", new() { ["Sec-Fetch-Dest"] = dest });
            var forbidden = Assert.IsType<StatusCodeResult>(await embedController.StreamPdf(6));
            Assert.Equal(StatusCodes.Status403Forbidden, forbidden.StatusCode);
        }

        // 3. Direct fetch/IDM without stream token -> 403 Forbidden
        var noTokenController = CreateController(user, "User");
        var missingResult = Assert.IsType<StatusCodeResult>(await noTokenController.StreamPdf(6));
        Assert.Equal(StatusCodes.Status403Forbidden, missingResult.StatusCode);

        // 4. Download token replayed as stream header -> 403 Forbidden
        var dlToken = _tokenService.GenerateDownloadToken(1, user.Id);
        var replayController = CreateController(user, "User", new() { [BooksController.ReaderStreamTokenHeader] = dlToken });
        Assert.Equal(StatusCodes.Status403Forbidden, Assert.IsType<StatusCodeResult>(await replayController.StreamPdf(1)).StatusCode);

        // 5. Stream token scoped to Book 1 cannot stream Book 6 -> 403 Forbidden
        var book1StreamToken = _tokenService.GenerateReaderStreamToken(1, user.Id);
        var wrongBookController = CreateController(user, "User", new() { [BooksController.ReaderStreamTokenHeader] = book1StreamToken });
        Assert.Equal(StatusCodes.Status403Forbidden, Assert.IsType<StatusCodeResult>(await wrongBookController.StreamPdf(6)).StatusCode);
    }

    [Fact]
    public async Task Read_IssuesStreamToken_And_StreamPdfSetsNoStoreInlineHeadersForReadOnlyBooks()
    {
        var user = (await _userManager.FindByIdAsync("user-1"))!;
        var readController = CreateController(user, "User");
        var viewResult = Assert.IsType<ViewResult>(await readController.Read(6));
        var model = Assert.IsType<BookReaderViewModel>(viewResult.Model);

        Assert.False(model.AllowDownload);
        Assert.False(string.IsNullOrWhiteSpace(model.PdfStreamToken));

        var streamController = CreateController(user, "User", new()
        {
            ["Sec-Fetch-Dest"] = "empty",
            [BooksController.ReaderStreamTokenHeader] = model.PdfStreamToken
        });
        var fileResult = Assert.IsType<FileStreamResult>(await streamController.StreamPdf(6));
        await using (fileResult.FileStream)
        {
            Assert.Equal("application/pdf", fileResult.ContentType);
            Assert.Equal("inline", streamController.Response.Headers["Content-Disposition"].ToString());
            Assert.Equal("no-store, no-cache, must-revalidate", streamController.Response.Headers["Cache-Control"].ToString());
            Assert.Equal("nosniff", streamController.Response.Headers["X-Content-Type-Options"].ToString());
        }
    }

    [Fact]
    public async Task PublicBooksController_EnforcesEqualRulesForAdminAndUser_WhileAdminAreaRetainsModerationAndPreview()
    {
        _db.Books.AddRange(
            new Book
            {
                Id = 77,
                Title = "Tài liệu đã ẩn",
                PdfPath = "books/sample.pdf",
                PdfSize = 35,
                Status = BookStatus.Hidden,
                AllowDownload = true,
                RightsSource = "Nội bộ",
                RightsConfirmedAt = DateTime.UtcNow,
                CreatedAt = DateTime.UtcNow
            },
            new Book
            {
                Id = 78,
                Title = "Bản nháp của bạn đọc khác",
                PdfPath = "books/sample.pdf",
                PdfSize = 35,
                Status = BookStatus.Draft,
                AllowDownload = true,
                UploadedById = "user-1",
                CreatedAt = DateTime.UtcNow
            });
        _db.BookReviews.Add(new BookReview
        {
            Id = 900,
            BookId = 1,
            UserId = "user-1",
            Rating = 4,
            Comment = "Nhận xét kiểm thử phân quyền",
            CreatedAt = DateTime.UtcNow
        });
        await _db.SaveChangesAsync();

        var admin = (await _userManager.FindByIdAsync("admin-1"))!;
        var adminPublic = CreateController(admin, "Admin");

        // Trang công khai: Admin KHÔNG được phép xem/đọc/tải/lưu tiến độ sách Hidden hoặc Draft của người khác
        Assert.IsType<NotFoundResult>(await adminPublic.Details(77));
        Assert.IsType<NotFoundResult>(await adminPublic.Read(77));
        Assert.IsType<NotFoundObjectResult>(await adminPublic.RequestDownload(77));
        Assert.IsType<BadRequestObjectResult>(await adminPublic.SaveProgress(new SaveProgressRequest { BookId = 77, Page = 1, IsExplicit = true }));

        Assert.IsType<NotFoundResult>(await adminPublic.Details(78));
        Assert.IsType<NotFoundResult>(await adminPublic.Read(78));
        Assert.IsType<NotFoundObjectResult>(await adminPublic.RequestDownload(78));

        // Trang công khai: Admin KHÔNG thể dùng endpoint công khai để xóa bình luận của người khác
        var publicDeleteResult = Assert.IsType<RedirectToActionResult>(await adminPublic.DeleteReview(900, 1));
        Assert.Equal("Details", publicDeleteResult.ActionName);
        Assert.True(await _db.BookReviews.AnyAsync(r => r.Id == 900));

        // Khu vực Admin (/Admin/Books/...): Admin vẫn PreviewPdf sách Hidden và kiểm duyệt xóa đánh giá vi phạm
        var adminAreaController = new QuanLyThuVien.Areas.Admin.Controllers.BooksController(
            new StubBookAdminService(),
            _readerService,
            NullLogger<QuanLyThuVien.Areas.Admin.Controllers.BooksController>.Instance);
        var adminHttp = new DefaultHttpContext
        {
            User = adminPublic.ControllerContext.HttpContext.User
        };
        adminAreaController.ControllerContext = new ControllerContext { HttpContext = adminHttp };
        adminAreaController.TempData = new TempDataDictionary(adminHttp, new StubTempDataProvider());

        var previewResult = Assert.IsType<FileStreamResult>(await adminAreaController.PreviewPdf(77));
        await using (previewResult.FileStream)
        {
            Assert.Equal("application/pdf", previewResult.ContentType);
        }

        var adminDeleteResult = Assert.IsType<RedirectToActionResult>(await adminAreaController.DeleteReview(900, 1));
        Assert.Equal("Edit", adminDeleteResult.ActionName);
        Assert.False(await _db.BookReviews.AnyAsync(r => r.Id == 900));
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

    private sealed class StubWebHostEnvironment(string contentRootPath, string webRootPath) : IWebHostEnvironment
    {
        public string ApplicationName { get; set; } = "QuanLyThuVien";
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string WebRootPath { get; set; } = webRootPath;
        public string EnvironmentName { get; set; } = "Development";
        public string ContentRootPath { get; set; } = contentRootPath;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private sealed class StubUrlHelper : IUrlHelper
    {
        public ActionContext ActionContext { get; } = new();
        public string? Action(UrlActionContext actionContext) => $"/{actionContext.Controller}/{actionContext.Action}";
        public string? Content(string? contentPath) => contentPath;
        public bool IsLocalUrl(string? url) => true;
        public string? Link(string? routeName, object? values) => null;
        public string? RouteUrl(UrlRouteContext routeContext) => null;
    }

    private sealed class StubTempDataProvider : ITempDataProvider
    {
        public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();
        public void SaveTempData(HttpContext context, IDictionary<string, object> values) { }
    }

    private sealed class StubBookAdminService : IBookAdminService
    {
        public Task<(List<Book> Books, int TotalPages, int TotalItems)> GetPagedBooksAsync(string? search, string? status, int page, int pageSize = 15)
            => Task.FromResult((new List<Book>(), 0, 0));
        public Task PopulateDropdownsAsync(AdminBookFormViewModel model) => Task.CompletedTask;
        public Task<ServiceResult<int>> CreateBookAsync(AdminBookFormViewModel model, string? uploaderId)
            => Task.FromResult(ServiceResult<int>.Fail("Stub"));
        public Task<AdminBookFormViewModel?> GetBookForEditAsync(int id) => Task.FromResult<AdminBookFormViewModel?>(null);
        public Task<ServiceResult> UpdateBookAsync(AdminBookFormViewModel model) => Task.FromResult(ServiceResult.Ok());
        public Task<ServiceResult> PublishBookAsync(int id) => Task.FromResult(ServiceResult.Ok());
        public Task<ServiceResult> HideBookAsync(int id) => Task.FromResult(ServiceResult.Ok());
        public Task<ServiceResult> DeleteBookAsync(int id) => Task.FromResult(ServiceResult.Ok());
        public Task<CatalogTaxonomySnapshotViewModel> GetTaxonomySnapshotAsync() => Task.FromResult(new CatalogTaxonomySnapshotViewModel());
        public Task<ServiceResult<CatalogTaxonomyItemViewModel>> SaveCategoryAsync(int? id, string name, string? description = null, bool reuseIfExists = false)
            => Task.FromResult(ServiceResult<CatalogTaxonomyItemViewModel>.Fail("Stub"));
        public Task<ServiceResult> DeleteCategoryAsync(int id) => Task.FromResult(ServiceResult.Ok());
        public Task<ServiceResult<CatalogTaxonomyItemViewModel>> SaveAuthorAsync(int? id, string name, string? biography = null, bool reuseIfExists = false)
            => Task.FromResult(ServiceResult<CatalogTaxonomyItemViewModel>.Fail("Stub"));
        public Task<ServiceResult> DeleteAuthorAsync(int id) => Task.FromResult(ServiceResult.Ok());
    }
}
