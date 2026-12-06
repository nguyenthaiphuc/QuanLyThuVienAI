using System.ComponentModel.DataAnnotations;
using QuanLyThuVien.Models;

namespace QuanLyThuVien.Models.ViewModels;

public class AdminBookFormViewModel
{
    public int Id { get; set; }

    [Required(ErrorMessage = "Tiêu đề sách không được để trống")]
    [StringLength(250, ErrorMessage = "Tiêu đề sách không được vượt quá 250 ký tự")]
    public string Title { get; set; } = string.Empty;

    [StringLength(4000, ErrorMessage = "Mô tả sách không được vượt quá 4000 ký tự")]
    public string? Description { get; set; }

    public List<int> SelectedCategoryIds { get; set; } = new();

    [StringLength(100, ErrorMessage = "Tên thể loại mới không được vượt quá 100 ký tự")]
    public string? NewCategoryName { get; set; }

    public List<int> SelectedAuthorIds { get; set; } = new();

    [StringLength(150, ErrorMessage = "Tên tác giả mới không được vượt quá 150 ký tự")]
    public string? NewAuthorName { get; set; }

    [StringLength(50, ErrorMessage = "Mã ISBN không được vượt quá 50 ký tự")]
    public string? ISBN { get; set; }

    [StringLength(150, ErrorMessage = "Nhà xuất bản không được vượt quá 150 ký tự")]
    public string? Publisher { get; set; }

    [Range(1000, 2100, ErrorMessage = "Năm xuất bản phải nằm trong khoảng từ 1000 đến 2100")]
    public int? PublicationYear { get; set; }

    [StringLength(50, ErrorMessage = "Ngôn ngữ không được vượt quá 50 ký tự")]
    public string? Language { get; set; } = "Tiếng Việt";

    public string? ExistingCoverPath { get; set; }
    public IFormFile? CoverImage { get; set; }

    public string? ExistingPdfPath { get; set; }
    public IFormFile? PdfFile { get; set; }

    [StringLength(500, ErrorMessage = "Nguồn quyền phân phối không được vượt quá 500 ký tự")]
    public string? RightsSource { get; set; }

    public bool ConfirmRights { get; set; }
    public bool AllowDownload { get; set; } = true;
    public bool PublishNow { get; set; }

    public string Status { get; set; } = BookStatus.Draft;

    public List<Category> AvailableCategories { get; set; } = new();
    public List<Author> AvailableAuthors { get; set; } = new();
    public List<AdminBookReviewItemViewModel> Reviews { get; set; } = new();
}

public record AdminBookReviewItemViewModel(
    int Id,
    string ReviewerName,
    string ReviewerEmail,
    int Rating,
    string? Comment,
    DateTime CreatedAt,
    DateTime? UpdatedAt);

public class AdminUserListItemViewModel
{
    public string Id { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string FullName { get; set; } = string.Empty;
    public bool IsActive { get; set; }
    public DateTime CreatedAt { get; set; }
    public List<string> Roles { get; set; } = new();
}

public class CatalogTaxonomyItemViewModel
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Notes { get; set; }
    public int BookCount { get; set; }
}

public class CatalogTaxonomySnapshotViewModel
{
    public List<CatalogTaxonomyItemViewModel> Categories { get; set; } = new();
    public List<CatalogTaxonomyItemViewModel> Authors { get; set; } = new();
    public string ActiveTab { get; set; } = "categories";
    public string? SearchQuery { get; set; }
    public CatalogTaxonomyItemViewModel? EditingCategory { get; set; }
    public CatalogTaxonomyItemViewModel? EditingAuthor { get; set; }
}

public class AdminBookRequestDetailsViewModel
{
    public BookRequest Request { get; set; } = null!;
    public List<Category> AvailableCategories { get; set; } = new();
    public List<Author> AvailableAuthors { get; set; } = new();
    public List<int> PreselectedAuthorIds { get; set; } = new();
}

public class CatalogTagPickerViewModel
{
    public string Prefix { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public bool RequiredMarker { get; set; }
    public string ManagerButtonText { get; set; } = string.Empty;
    public string TaxonomyTab { get; set; } = string.Empty;
    public string SelectId { get; set; } = string.Empty;
    public string SelectName { get; set; } = string.Empty;
    public string? ValidationKey { get; set; }
    public string SearchPlaceholder { get; set; } = string.Empty;
    public string QuickAddToggleText { get; set; } = string.Empty;
    public string QuickAddPlaceholder { get; set; } = string.Empty;
    public string? QuickAddInitialValue { get; set; }
    public bool QuickAddExpanded { get; set; }
    public bool UseWhiteSurface { get; set; }
}

public class AdminBookListViewModel
{
    public List<Book> Books { get; set; } = new();
    public string? Search { get; set; }
    public string? Status { get; set; }
    public int CurrentPage { get; set; } = 1;
    public int TotalPages { get; set; }
    public int TotalBooks { get; set; }
}
