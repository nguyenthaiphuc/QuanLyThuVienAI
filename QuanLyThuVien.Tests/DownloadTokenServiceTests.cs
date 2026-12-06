using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using QuanLyThuVien.Services.Infrastructure;
using Xunit;

namespace QuanLyThuVien.Tests;

public class DownloadTokenServiceTests
{
    private readonly DownloadTokenService _service;

    public DownloadTokenServiceTests()
    {
        var dataProtectionProvider = new EphemeralDataProtectionProvider();
        var cache = new MemoryCache(new MemoryCacheOptions());
        var logger = NullLogger<DownloadTokenService>.Instance;

        _service = new DownloadTokenService(dataProtectionProvider, cache, logger);
    }

    [Fact]
    public void ValidToken_GeneratesAndValidatesSuccessfully()
    {
        // Arrange
        int bookId = 10;
        string userId = "user-123";

        // Act
        var token = _service.GenerateDownloadToken(bookId, userId, TimeSpan.FromSeconds(60));
        var isValid = _service.ValidateAndConsumeToken(bookId, userId, token);

        // Assert
        Assert.True(isValid);
    }

    [Fact]
    public void NullOrEmptyToken_ReturnsFalse()
    {
        Assert.False(_service.ValidateAndConsumeToken(10, "user-123", null));
        Assert.False(_service.ValidateAndConsumeToken(10, "user-123", ""));
        Assert.False(_service.ValidateAndConsumeToken(10, "user-123", "   "));
    }

    [Fact]
    public void TamperedOrInvalidToken_ReturnsFalse()
    {
        Assert.False(_service.ValidateAndConsumeToken(10, "user-123", "invalid-crypto-token-xyz"));
    }

    [Fact]
    public void IdorAttack_MismatchedBookId_ReturnsFalse()
    {
        // Token được tạo cho sách 10
        var token = _service.GenerateDownloadToken(10, "user-123");

        // Kẻ tấn công cố tình dùng token này để tải sách 11
        var isValid = _service.ValidateAndConsumeToken(11, "user-123", token);

        Assert.False(isValid);
    }

    [Fact]
    public void IdorAttack_MismatchedUserId_ReturnsFalse()
    {
        // Token được tạo cho user A
        var token = _service.GenerateDownloadToken(10, "user-A");

        // User B cố gắng dùng token này để tải
        var isValid = _service.ValidateAndConsumeToken(10, "user-B", token);

        Assert.False(isValid);
    }

    [Fact]
    public void ExpiredToken_ReturnsFalse()
    {
        // Token hết hạn ngay lập tức
        var token = _service.GenerateDownloadToken(10, "user-123", TimeSpan.FromMilliseconds(-1000));

        var isValid = _service.ValidateAndConsumeToken(10, "user-123", token);

        Assert.False(isValid);
    }

    [Fact]
    public void RangeRequests_AllowedWithinChunkLimit()
    {
        int bookId = 10;
        string userId = "user-123";
        var token = _service.GenerateDownloadToken(bookId, userId, TimeSpan.FromSeconds(60));

        // Hỗ trợ trình duyệt gửi nhiều range chunk requests liên tiếp trong phiên tải
        for (int i = 0; i < 5; i++)
        {
            Assert.True(_service.ValidateAndConsumeToken(bookId, userId, token));
        }
    }

    [Fact]
    public void ExcessiveChunks_ExceedingLimit_ReturnsFalse()
    {
        int bookId = 10;
        string userId = "user-123";
        var token = _service.GenerateDownloadToken(bookId, userId, TimeSpan.FromSeconds(60));

        // Dùng hết 20 lượt chunk tối đa
        for (int i = 0; i < 20; i++)
        {
            Assert.True(_service.ValidateAndConsumeToken(bookId, userId, token));
        }

        // Lượt thứ 21 (vượt quá hạn mức): Phải bị từ chối
        Assert.False(_service.ValidateAndConsumeToken(bookId, userId, token));
    }

    [Fact]
    public void ReaderStreamToken_ValidatesMatchingBookAndUser_WithoutChunkCap()
    {
        var token = _service.GenerateReaderStreamToken(6, "user-1", TimeSpan.FromMinutes(10));

        for (int i = 0; i < 30; i++)
        {
            Assert.True(_service.ValidateReaderStreamToken(6, "user-1", token));
        }
    }

    [Fact]
    public void ReaderStreamToken_RejectsWrongBookWrongUserExpiredOrDownloadToken()
    {
        var streamToken = _service.GenerateReaderStreamToken(6, "user-1", TimeSpan.FromMinutes(10));
        var expiredStreamToken = _service.GenerateReaderStreamToken(6, "user-1", TimeSpan.FromMilliseconds(-1000));
        var downloadToken = _service.GenerateDownloadToken(6, "user-1", TimeSpan.FromMinutes(10));

        Assert.False(_service.ValidateReaderStreamToken(7, "user-1", streamToken));
        Assert.False(_service.ValidateReaderStreamToken(6, "user-2", streamToken));
        Assert.False(_service.ValidateReaderStreamToken(6, "user-1", expiredStreamToken));
        Assert.False(_service.ValidateReaderStreamToken(6, "user-1", downloadToken));
        Assert.False(_service.ValidateAndConsumeToken(6, "user-1", streamToken));
    }
}
