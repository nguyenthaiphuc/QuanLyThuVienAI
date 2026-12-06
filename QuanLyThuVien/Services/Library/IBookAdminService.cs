using QuanLyThuVien.Common;
using QuanLyThuVien.Models;
using QuanLyThuVien.Models.ViewModels;

namespace QuanLyThuVien.Services.Library;

/// <summary>
/// Dịch vụ quản trị vòng đời tài liệu sách dành cho Quản trị viên.
/// Tuân thủ Single Responsibility Principle (SRP) và Interface Segregation Principle (ISP).
/// </summary>
public interface IBookAdminService
{
    Task<(List<Book> Books, int TotalPages, int TotalItems)> GetPagedBooksAsync(string? search, string? status, int page, int pageSize = 15);
    Task PopulateDropdownsAsync(AdminBookFormViewModel model);
    Task<ServiceResult<int>> CreateBookAsync(AdminBookFormViewModel model, string? uploaderId);
    Task<AdminBookFormViewModel?> GetBookForEditAsync(int id);
    Task<ServiceResult> UpdateBookAsync(AdminBookFormViewModel model);
    Task<ServiceResult> PublishBookAsync(int id);
    Task<ServiceResult> HideBookAsync(int id);
    Task<ServiceResult> DeleteBookAsync(int id);
    Task<CatalogTaxonomySnapshotViewModel> GetTaxonomySnapshotAsync();
    Task<ServiceResult<CatalogTaxonomyItemViewModel>> SaveCategoryAsync(int? id, string name, string? description = null, bool reuseIfExists = false);
    Task<ServiceResult> DeleteCategoryAsync(int id);
    Task<ServiceResult<CatalogTaxonomyItemViewModel>> SaveAuthorAsync(int? id, string name, string? biography = null, bool reuseIfExists = false);
    Task<ServiceResult> DeleteAuthorAsync(int id);
}
