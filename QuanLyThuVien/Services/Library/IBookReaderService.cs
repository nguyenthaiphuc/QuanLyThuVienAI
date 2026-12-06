using QuanLyThuVien.Common;
using QuanLyThuVien.Models.ViewModels;

namespace QuanLyThuVien.Services.Library;

/// <summary>
/// Dịch vụ nghiệp vụ tra cứu, đọc sách trực tuyến và đánh giá dành cho độc giả.
/// Tuân thủ Single Responsibility Principle (SRP) và Interface Segregation Principle (ISP).
/// </summary>
public interface IBookReaderService
{
    Task<BookListViewModel> GetCatalogAsync(BookFilterRequest request);
    Task<BookDetailsViewModel?> GetBookDetailsAsync(int id, string? currentUserId, bool isAdmin);
    Task<BookReaderViewModel?> GetReaderModelAsync(int id, int? targetPage, string userId, bool isAdmin);
    Task<ServiceResult<FileStream>> GetPdfStreamAsync(int id, bool isAdmin, string? currentUserId = null);
    Task<bool> CanDownloadBookAsync(int id, bool isAdmin, string? currentUserId = null);
    Task<ServiceResult<(FileStream Stream, string SafeFileName)>> GetDownloadStreamAsync(int id, bool isAdmin, string? currentUserId = null);
    Task<ServiceResult<int>> SaveReadingProgressAsync(int bookId, string userId, int page, bool isExplicit, bool isAdmin);
    Task<ServiceResult> AddOrUpdateReviewAsync(int bookId, string userId, int rating, string? comment);
    Task<ServiceResult<int>> DeleteReviewAsync(int reviewId, string userId, bool isAdmin);
    Task<PersonalBookshelfViewModel> GetPersonalShelfAsync(string userId, string activeTab = "reading");
}
