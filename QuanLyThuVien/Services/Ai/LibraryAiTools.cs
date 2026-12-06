using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using QuanLyThuVien.Data;

namespace QuanLyThuVien.Services.Ai;

/// <summary>
/// Chứa các công cụ nghiệp vụ C# được cấp cho AI thông qua AIFunctionFactory (Scoped Lifetime).
/// Toàn bộ logic lọc ngôn ngữ tự nhiên được chuyển cho LLM; Backend chịu trách nhiệm truy vấn SQL Server,
/// tìm kiếm vector, kiểm tra quyền và đảm bảo tính chính xác của dữ liệu.
/// </summary>
public partial class LibraryAiTools
{
    private readonly ApplicationDbContext _db;
    private readonly IVectorStoreService _vectorStore;
    private readonly IEmbeddingGenerator<string, Embedding<float>>? _embeddingGen;
    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly ILogger<LibraryAiTools> _logger;

    protected sealed record CurrentReaderIdentity(
        bool IsAuthenticated,
        bool IsActive,
        string? UserId,
        string? UserName);

    public int? ContextBookId { get; private set; }
    public int? ContextPageNumber { get; private set; }

    public void SetCurrentReadingContext(int? bookId, int? pageNumber)
    {
        ContextBookId = bookId;
        ContextPageNumber = pageNumber;
    }

    public async Task<string?> GetPublishedBookTitleAsync(int bookId, CancellationToken cancellationToken = default)
    {
        if (bookId <= 0)
        {
            return null;
        }

        return await _db.Books
            .AsNoTracking()
            .Where(b => b.Id == bookId && b.Status == QuanLyThuVien.Models.BookStatus.Published)
            .Select(b => b.Title)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public LibraryAiTools(
        ApplicationDbContext db,
        IVectorStoreService vectorStore,
        IHttpContextAccessor httpContextAccessor,
        ILogger<LibraryAiTools> logger,
        IEmbeddingGenerator<string, Embedding<float>>? embeddingGen = null)
    {
        _db = db;
        _vectorStore = vectorStore;
        _httpContextAccessor = httpContextAccessor;
        _logger = logger;
        _embeddingGen = embeddingGen;
    }

    protected async Task<CurrentReaderIdentity> ResolveCurrentReaderAsync()
    {
        var user = _httpContextAccessor?.HttpContext?.User;
        if (user?.Identity?.IsAuthenticated != true)
        {
            return new CurrentReaderIdentity(false, false, null, null);
        }

        var userId = user.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrEmpty(userId))
        {
            return new CurrentReaderIdentity(false, false, null, user.Identity?.Name);
        }

        var appUser = await _db.Users
            .AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new { u.IsActive, u.UserName })
            .FirstOrDefaultAsync();

        if (appUser == null || !appUser.IsActive)
        {
            return new CurrentReaderIdentity(true, false, userId, user.Identity?.Name);
        }

        return new CurrentReaderIdentity(true, true, userId, user.Identity?.Name ?? appUser.UserName);
    }

    protected async Task<(bool Allowed, CurrentReaderIdentity Reader, string? ErrorCode, string? DenyMessage)> AuthorizeActiveReaderAsync(string actionPurpose)
    {
        var reader = await ResolveCurrentReaderAsync();
        if (!reader.IsAuthenticated || string.IsNullOrEmpty(reader.UserId))
        {
            return (
                false,
                reader,
                "AUTH_REQUIRED",
                $"Bạn đọc hiện chưa đăng nhập. Vui lòng [Đăng nhập](/Account/Login) để {actionPurpose}."
            );
        }

        if (!reader.IsActive)
        {
            return (
                false,
                reader,
                "ACCOUNT_LOCKED",
                "Tài khoản của bạn hiện đang bị khóa hoặc tạm ngưng hoạt động. Vui lòng liên hệ ban quản trị thư viện để được hỗ trợ."
            );
        }

        return (true, reader, null, null);
    }
}
