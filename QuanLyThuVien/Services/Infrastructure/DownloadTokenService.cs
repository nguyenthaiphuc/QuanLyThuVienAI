using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Caching.Memory;

namespace QuanLyThuVien.Services.Infrastructure;

/// <summary>
/// Dịch vụ quản lý vé tải ký số tạm thời (One-Time Signed Download Token).
/// Bảo vệ các tệp PDF gốc khỏi tấn công đoán ID (IDOR), truy cập trái phép qua link tĩnh và cào dữ liệu tự động.
/// </summary>
public class DownloadTokenService : IDownloadTokenService
{
    private readonly IDataProtector _protector;
    private readonly IDataProtector _streamProtector;
    private readonly IMemoryCache _cache;
    private readonly ILogger<DownloadTokenService> _logger;

    public DownloadTokenService(
        IDataProtectionProvider protectionProvider,
        IMemoryCache cache,
        ILogger<DownloadTokenService> logger)
    {
        _protector = protectionProvider.CreateProtector("QuanLyThuVien.DownloadTokenProtection.v1");
        _streamProtector = protectionProvider.CreateProtector("QuanLyThuVien.PdfStreamToken.v1");
        _cache = cache;
        _logger = logger;
    }

    /// <inheritdoc />
    public string GenerateDownloadToken(int bookId, string userId, TimeSpan? lifetime = null)
    {
        return ProtectScopedToken(_protector, bookId, userId, lifetime ?? TimeSpan.FromSeconds(60));
    }

    /// <inheritdoc />
    public bool ValidateAndConsumeToken(int bookId, string userId, string? token)
    {
        if (!TryValidateScopedPayload(_protector, bookId, userId, token, "tải sách", out var nonce))
        {
            return false;
        }

        // 4. Kiểm tra giới hạn số lần tải của Nonce (Hỗ trợ trình duyệt Range/Chunk requests nhưng chống lạm dụng tải vô hạn)
        var cacheKey = $"download_nonce_hits_{nonce}";
        var currentHits = _cache.GetOrCreate(cacheKey, entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(120);
            return 0;
        });

        // Cho phép tối đa 20 chunk requests (phục vụ byte-range request của trình duyệt và resume download)
        const int maxAllowedChunks = 20;
        if (currentHits >= maxAllowedChunks)
        {
            _logger.LogWarning("Từ chối yêu cầu tải sách #{BookId}: Token đã vượt quá số lần tải cho phép ({Hits}/{Max}).", bookId, currentHits, maxAllowedChunks);
            return false;
        }

        _cache.Set(cacheKey, currentHits + 1, TimeSpan.FromSeconds(120));

        _logger.LogInformation("Xác thực Token tải sách #{BookId} cho người dùng {UserId} thành công (Chunk {ChunkIndex}).", bookId, userId, currentHits + 1);
        return true;
    }

    /// <inheritdoc />
    public string GenerateReaderStreamToken(int bookId, string userId, TimeSpan? lifetime = null)
    {
        return ProtectScopedToken(_streamProtector, bookId, userId, lifetime ?? TimeSpan.FromHours(2));
    }

    /// <inheritdoc />
    public bool ValidateReaderStreamToken(int bookId, string userId, string? token)
    {
        return TryValidateScopedPayload(_streamProtector, bookId, userId, token, "đọc trực tuyến", out _);
    }

    private static string ProtectScopedToken(IDataProtector protector, int bookId, string userId, TimeSpan validDuration)
    {
        var nonce = Guid.NewGuid().ToString("N");
        var expiresAtUnixMs = DateTimeOffset.UtcNow.Add(validDuration).ToUnixTimeMilliseconds();

        // Định dạng payload: {BookId}:{UserId}:{Nonce}:{ExpiresAtUnixMs}
        var rawPayload = $"{bookId}:{userId}:{nonce}:{expiresAtUnixMs}";
        return protector.Protect(rawPayload);
    }

    private bool TryValidateScopedPayload(
        IDataProtector protector,
        int bookId,
        string userId,
        string? token,
        string operationLabel,
        out string nonce)
    {
        nonce = string.Empty;
        if (string.IsNullOrWhiteSpace(token))
        {
            _logger.LogWarning("Từ chối yêu cầu {Operation} sách #{BookId}: Không có Token bảo vệ.", operationLabel, bookId);
            return false;
        }

        string rawPayload;
        try
        {
            rawPayload = protector.Unprotect(token);
        }
        catch (CryptographicException ex)
        {
            _logger.LogWarning(ex, "Từ chối yêu cầu {Operation} sách #{BookId}: Chữ ký Token không hợp lệ hoặc đã bị chỉnh sửa.", operationLabel, bookId);
            return false;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi khi giải mã Token {Operation} sách #{BookId}.", operationLabel, bookId);
            return false;
        }

        var parts = rawPayload.Split(':');
        if (parts.Length != 4)
        {
            _logger.LogWarning("Từ chối yêu cầu {Operation} sách #{BookId}: Cấu trúc Token không đúng định dạng.", operationLabel, bookId);
            return false;
        }

        var tokenBookIdStr = parts[0];
        var tokenUserId = parts[1];
        nonce = parts[2];
        var tokenExpiresAtStr = parts[3];

        // 1. Kiểm tra khớp BookId
        if (!int.TryParse(tokenBookIdStr, out var tokenBookId) || tokenBookId != bookId)
        {
            _logger.LogWarning("Phát hiện bất thường IDOR: Token {Operation} cho sách #{TokenBookId} được dùng cho sách #{BookId}.", operationLabel, tokenBookIdStr, bookId);
            return false;
        }

        // 2. Kiểm tra khớp UserId (chỉ chính chủ tài khoản tạo token mới được phép)
        if (!string.Equals(tokenUserId, userId, StringComparison.Ordinal))
        {
            _logger.LogWarning("Phát hiện bất thường: Người dùng {UserId} cố gắng dùng Token {Operation} của người dùng {TokenUserId}.", userId, operationLabel, tokenUserId);
            return false;
        }

        // 3. Kiểm tra thời hạn hiệu lực
        if (!long.TryParse(tokenExpiresAtStr, out var expiresAtUnixMs))
        {
            return false;
        }

        var nowUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (nowUnixMs > expiresAtUnixMs)
        {
            _logger.LogInformation("Từ chối yêu cầu {Operation} sách #{BookId}: Token đã hết hạn.", operationLabel, bookId);
            return false;
        }

        return true;
    }
}
