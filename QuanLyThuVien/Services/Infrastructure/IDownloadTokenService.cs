namespace QuanLyThuVien.Services.Infrastructure;

/// <summary>
/// Giao diện dịch vụ cấp và xác thực token tải sách có thời hạn dùng một lần (chống IDOR và cào dữ liệu).
/// </summary>
public interface IDownloadTokenService
{
    /// <summary>
    /// Tạo token ký số tạm thời (mặc định 60 giây) cho cuốn sách và người dùng cụ thể.
    /// </summary>
    string GenerateDownloadToken(int bookId, string userId, TimeSpan? lifetime = null);

    /// <summary>
    /// Giải mã, xác thực tính toàn vẹn, kiểm tra thời hạn và cơ chế dùng 1 lần (Nonce).
    /// Trả về true nếu hợp lệ và đánh dấu token đã được sử dụng.
    /// </summary>
    bool ValidateAndConsumeToken(int bookId, string userId, string? token);

    /// <summary>
    /// Tạo token ký số ngắn hạn dùng riêng cho phiên đọc trực tuyến (PDF.js gửi qua header X-Reader-Stream-Token).
    /// </summary>
    string GenerateReaderStreamToken(int bookId, string userId, TimeSpan? lifetime = null);

    /// <summary>
    /// Xác thực token stream trình đọc gắn với cặp (BookId, UserId) và thời hạn hợp lệ.
    /// </summary>
    bool ValidateReaderStreamToken(int bookId, string userId, string? token);
}
