using QuanLyThuVien.Common;
using QuanLyThuVien.Models;
using QuanLyThuVien.Models.ViewModels;

namespace QuanLyThuVien.Services.Library;

/// <summary>
/// Dịch vụ quản lý và xét duyệt đề xuất tài liệu sách từ phía độc giả.
/// Tuân thủ Single Responsibility Principle (SRP) và Interface Segregation Principle (ISP).
/// </summary>
public interface IBookRequestService
{
    Task<List<BookRequest>> GetUserRequestsAsync(string userId);
    Task<ServiceResult> CreateRequestAsync(CreateBookRequestViewModel model, string userId);
    Task<List<BookRequest>> GetAdminRequestsAsync(string? status);
    Task<AdminBookRequestDetailsViewModel?> GetAdminRequestDetailsAsync(int id);
    Task<ServiceResult<int?>> ApproveRequestAsync(int id, string? adminNote, string reviewerId, List<int>? categoryIds = null, int? categoryId = null, bool createBook = true, List<int>? authorIds = null);
    Task<ServiceResult> RejectRequestAsync(int id, string? adminNote, string reviewerId);
    Task<ServiceResult<FileStream>> GetRequestPdfStreamAsync(int id);
}
