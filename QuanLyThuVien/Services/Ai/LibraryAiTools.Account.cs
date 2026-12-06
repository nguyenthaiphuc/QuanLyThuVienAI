using Microsoft.EntityFrameworkCore;

namespace QuanLyThuVien.Services.Ai;

public partial class LibraryAiTools
{
    /// <summary>
    /// Kiểm tra trạng thái tài khoản của người dùng hiện tại (số sách yêu thích, số sách đang đọc).
    /// </summary>
    public async Task<UserAccountInfoResult> GetUserAccountInfoAsync()
    {
        var reader = await ResolveCurrentReaderAsync();
        if (!reader.IsAuthenticated || string.IsNullOrEmpty(reader.UserId))
        {
            return new UserAccountInfoResult(
                IsAuthenticated: false,
                UserName: null,
                ReadingCount: 0,
                FavoriteCount: 0,
                ReadingListUrl: "/Bookshelf?tab=reading",
                FavoritesUrl: "/Bookshelf?tab=favorites",
                Message: "Bạn hiện đang là Khách vãng lai (chưa đăng nhập). Bạn có thể xem danh mục sách và tìm kiếm thông tin, nhưng cần đăng nhập để đọc trực tuyến, tải PDF hoặc lưu sách yêu thích."
            );
        }

        if (!reader.IsActive)
        {
            return new UserAccountInfoResult(
                IsAuthenticated: true,
                UserName: reader.UserName,
                ReadingCount: 0,
                FavoriteCount: 0,
                ReadingListUrl: "/Bookshelf?tab=reading",
                FavoritesUrl: "/Bookshelf?tab=favorites",
                Message: "Tài khoản của bạn hiện đang bị khóa hoặc tạm ngưng hoạt động. Vui lòng liên hệ ban quản trị thư viện để được hỗ trợ."
            );
        }

        var favCount = await _db.Favorites.CountAsync(f => f.UserId == reader.UserId && f.Book.Status == QuanLyThuVien.Models.BookStatus.Published);
        var readCount = await _db.ReadingHistories.CountAsync(r => r.UserId == reader.UserId && r.Book.Status == QuanLyThuVien.Models.BookStatus.Published);

        return new UserAccountInfoResult(
            IsAuthenticated: true,
            UserName: reader.UserName,
            ReadingCount: readCount,
            FavoriteCount: favCount,
            ReadingListUrl: "/Bookshelf?tab=reading",
            FavoritesUrl: "/Bookshelf?tab=favorites",
            Message: $"Tài khoản {reader.UserName}: đang đọc dở {readCount} cuốn, lưu yêu thích {favCount} cuốn."
        );
    }
}
