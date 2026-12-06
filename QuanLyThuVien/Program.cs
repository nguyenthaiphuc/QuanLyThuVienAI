using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.Extensions.AI;
using QuanLyThuVien.Data;
using QuanLyThuVien.Models;
using QuanLyThuVien.Models.Options;
using QuanLyThuVien.Services.Ai;
using QuanLyThuVien.Services.Infrastructure;
using QuanLyThuVien.Services.Library;

var builder = WebApplication.CreateBuilder(args);

// Cấu hình kết nối SQL Server
var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException("Connection string 'DefaultConnection' not found.");

builder.Services.AddDbContext<ApplicationDbContext>(options =>
    options.UseSqlServer(connectionString));

// Cấu hình ASP.NET Core Identity
builder.Services.AddIdentity<ApplicationUser, IdentityRole>(options =>
{
    options.Password.RequireDigit = true;
    options.Password.RequireLowercase = true;
    options.Password.RequireUppercase = false;
    options.Password.RequireNonAlphanumeric = false;
    options.Password.RequiredLength = 6;
    options.User.RequireUniqueEmail = true;

    // Chống tấn công dò mật khẩu (Brute-force): Khóa 5 phút nếu nhập sai 5 lần liên tiếp
    options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(5);
    options.Lockout.MaxFailedAccessAttempts = 5;
    options.Lockout.AllowedForNewUsers = true;
})
.AddEntityFrameworkStores<ApplicationDbContext>()
.AddDefaultTokenProviders();

// Cấu hình Cookie Authentication & Thu hồi quyền khi tài khoản bị khóa
builder.Services.ConfigureApplicationCookie(options =>
{
    options.LoginPath = "/Account/Login";
    options.LogoutPath = "/Account/Logout";
    options.AccessDeniedPath = "/Account/AccessDenied";
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Lax;
    options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
    // Rút ngắn thời hạn phiên ghi nhớ từ 14 ngày xuống 24 giờ
    options.ExpireTimeSpan = TimeSpan.FromHours(24);
    options.SlidingExpiration = true;

    // Hủy phiên ngay lập tức nếu tài khoản bị Admin khóa, kể cả khi cookie trình duyệt còn hạn
    options.Events = new CookieAuthenticationEvents
    {
        OnValidatePrincipal = async context =>
        {
            var userManager = context.HttpContext.RequestServices.GetRequiredService<UserManager<ApplicationUser>>();
            var user = await userManager.GetUserAsync(context.Principal!);
            if (user == null || !user.IsActive)
            {
                context.RejectPrincipal();
                await context.HttpContext.SignOutAsync(IdentityConstants.ApplicationScheme);
            }
        }
    };
});

// Đăng ký dịch vụ lưu trữ file vật lý ngoài wwwroot và bảo mật tải file
builder.Services.AddMemoryCache();

// Lưu trữ DataProtection Keys cố định vào thư mục Storage/keys để bảo toàn khóa mã hóa khi restart server
var keysDirectory = Path.Combine(builder.Environment.ContentRootPath, "Storage", "keys");
Directory.CreateDirectory(keysDirectory);
builder.Services.AddDataProtection()
    .PersistKeysToFileSystem(new DirectoryInfo(keysDirectory))
    .SetApplicationName("QuanLyThuVien");

builder.Services.AddSingleton<IDownloadTokenService, DownloadTokenService>();
builder.Services.AddSingleton<FileStorageService>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddHttpClient();

// Cấu hình Rate Limiting phân vùng theo User/IP để bảo vệ Chatbot API
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("ChatStreamLimiter", httpContext =>
    {
        var userId = httpContext.User?.FindFirstValue(ClaimTypes.NameIdentifier);
        var partitionKey = !string.IsNullOrEmpty(userId)
            ? $"user:{userId}"
            : $"ip:{httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown"}";

        return RateLimitPartition.GetFixedWindowLimiter(
            partitionKey,
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 20,
                Window = TimeSpan.FromMinutes(1),
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                QueueLimit = 0
            });
    });

    options.AddPolicy("ChatTranscribeLimiter", httpContext =>
    {
        var userId = httpContext.User?.FindFirstValue(ClaimTypes.NameIdentifier);
        var partitionKey = !string.IsNullOrEmpty(userId)
            ? $"stt:user:{userId}"
            : $"stt:ip:{httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown"}";

        return RateLimitPartition.GetFixedWindowLimiter(
            partitionKey,
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 12,
                Window = TimeSpan.FromMinutes(1),
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                QueueLimit = 0
            });
    });
});

// Cấu hình Strongly-Typed Options
builder.Services.Configure<GeminiOptions>(builder.Configuration.GetSection(GeminiOptions.SectionName));
builder.Services.Configure<OllamaOptions>(builder.Configuration.GetSection(OllamaOptions.SectionName));
builder.Services.Configure<QdrantOptions>(builder.Configuration.GetSection(QdrantOptions.SectionName));
builder.Services.Configure<PdfIndexingOptions>(builder.Configuration.GetSection(PdfIndexingOptions.SectionName));

// Đăng ký các dịch vụ Chatbot AI, PDF Extraction và Vector Store chuẩn DIP
builder.Services.AddSingleton<IChatbotRuntimeState, ChatbotRuntimeState>();
builder.Services.AddSingleton<IIndexingQueue, IndexingQueue>();
builder.Services.AddSingleton<IPdfTextExtractor, PdfExtractionService>();
builder.Services.AddSingleton<IVectorStoreService, QdrantService>();
builder.Services.AddScoped<LibraryAiTools>();
builder.Services.AddScoped<IGeminiSpeechService, GeminiSpeechService>();
builder.Services.AddHostedService<BookIndexingBackgroundService>();

// Đăng ký Application/Domain Services chuẩn SOLID
builder.Services.AddScoped<IBookReaderService, BookReaderService>();
builder.Services.AddScoped<IBookAdminService, BookAdminService>();
builder.Services.AddScoped<IChatbotAdminService, ChatbotAdminService>();
builder.Services.AddScoped<IBookRequestService, BookRequestService>();

// Đăng ký Ollama Embedding Generator động (tự nạp lại khi cấu hình Options thay đổi)
builder.Services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>, DynamicOllamaEmbeddingGenerator>();

// Đăng ký Google GenAI & Microsoft.Extensions.AI động (hỗ trợ nạp lại khi cấu hình Options thay đổi)
builder.Services.AddSingleton<DynamicGeminiChatClient>();
builder.Services.AddChatClient(sp =>
    sp.GetRequiredService<DynamicGeminiChatClient>())
    .UseFunctionInvocation()
    .UseLogging();

builder.Services.AddControllersWithViews();

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    app.UseHsts();
}

app.UseStatusCodePagesWithReExecute("/Home/Error", "?statusCode={0}");

app.UseHttpsRedirection();
// PDF.js loads packed character maps, Type 1 fonts and color profiles on demand.
var staticContentTypes = new FileExtensionContentTypeProvider();
staticContentTypes.Mappings[".mjs"] = "text/javascript";
staticContentTypes.Mappings[".wasm"] = "application/wasm";
staticContentTypes.Mappings[".bcmap"] = "application/octet-stream";
staticContentTypes.Mappings[".pfb"] = "application/octet-stream";
staticContentTypes.Mappings[".icc"] = "application/vnd.iccprofile";
app.UseStaticFiles(new StaticFileOptions { ContentTypeProvider = staticContentTypes });

app.UseRouting();
app.UseRateLimiter();

app.UseAuthentication();
app.UseAuthorization();

// Route cho phân hệ Quản trị (Admin Area)
app.MapControllerRoute(
    name: "areas",
    pattern: "{area:exists}/{controller=Dashboard}/{action=Index}/{id?}");

// Route mặc định cho phân hệ công khai
app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}");

// Tự động áp dụng Migration và Seed dữ liệu khởi tạo (Admin, Roles, Danh mục)
using (var scope = app.Services.CreateScope())
{
    try
    {
        await DbInitializer.SeedAsync(scope.ServiceProvider, app.Configuration);
    }
    catch (Exception ex)
    {
        var logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
        logger.LogError(ex, "Lỗi xảy ra trong quá trình khởi tạo CSDL.");
    }
}

app.Run();
