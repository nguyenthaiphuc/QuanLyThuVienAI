using System.ComponentModel.DataAnnotations;
using QuanLyThuVien.Models;

namespace QuanLyThuVien.Models.ViewModels;

public record CategoryFacetViewModel(int Id, string Name, int BookCount);

public class HomeIndexViewModel
{
    public List<Book> LatestBooks { get; set; } = [];
    public List<CategoryFacetViewModel> Categories { get; set; } = [];
    public List<CategoryFacetViewModel> PopularCategories { get; set; } = [];
}

public class BookFilterRequest
{
    [StringLength(200, ErrorMessage = "Từ khóa tìm kiếm không quá 200 ký tự")]
    public string? Search { get; set; }

    public int? CategoryId { get; set; }
    public List<int> CategoryIds { get; set; } = [];
    public List<int> AuthorIds { get; set; } = [];

    [Range(1000, 2100, ErrorMessage = "Năm xuất bản phải từ 1000 đến 2100")]
    public int? FromYear { get; set; }

    [Range(1000, 2100, ErrorMessage = "Năm xuất bản phải từ 1000 đến 2100")]
    public int? ToYear { get; set; }

    [StringLength(150, ErrorMessage = "Tên nhà xuất bản không quá 150 ký tự")]
    public string? Publisher { get; set; }

    [StringLength(50, ErrorMessage = "Tên ngôn ngữ không quá 50 ký tự")]
    public string? Language { get; set; }

    [StringLength(30)]
    public string SortBy { get; set; } = "relevance";

    [Range(1, int.MaxValue)]
    public int Page { get; set; } = 1;

    [Range(1, 100)]
    public int PageSize { get; set; } = 6;

    [StringLength(10)]
    public string ViewMode { get; set; } = "grid";
}

public class BookListViewModel
{
    public List<Book> Books { get; set; } = [];
    public List<Category> Categories { get; set; } = [];
    public List<Author> Authors { get; set; } = [];
    public string? Search { get; set; }
    public int? CategoryId { get; set; }
    public List<int> CategoryIds { get; set; } = [];
    public List<int> AuthorIds { get; set; } = [];
    public int? FromYear { get; set; }
    public int? ToYear { get; set; }
    public string? Publisher { get; set; }
    public string? Language { get; set; }
    public string SortBy { get; set; } = "relevance";
    public int CurrentPage { get; set; } = 1;
    public int PageSize { get; set; } = 6;
    public int TotalPages { get; set; } = 1;
    public int TotalItems { get; set; }
    public int TotalPublishedBooks { get; set; }
    public string ViewMode { get; set; } = "grid";

    public Dictionary<int, int> CategoryCounts { get; set; } = new();
    public Dictionary<int, int> AuthorCounts { get; set; } = new();
    public List<string> AvailablePublishers { get; set; } = [];
    public List<string> AvailableLanguages { get; set; } = [];
    public List<CategoryFacetViewModel> TrendingCategories { get; set; } = [];

    public int ActiveFilterCount =>
        (!string.IsNullOrWhiteSpace(Search) ? 1 : 0)
        + CategoryIds.Count
        + AuthorIds.Count
        + (FromYear.HasValue || ToYear.HasValue ? 1 : 0)
        + (!string.IsNullOrWhiteSpace(Publisher) ? 1 : 0)
        + (!string.IsNullOrWhiteSpace(Language) ? 1 : 0);

    public bool HasActiveFilters => ActiveFilterCount > 0;
}

public class BookDetailsViewModel
{
    public Book Book { get; set; } = null!;
    public bool IsFavorite { get; set; }
    public int? LastReadPage { get; set; }
    public BookReview? UserReview { get; set; }
    public List<BookReview> Reviews { get; set; } = [];
}

public class BookReaderViewModel
{
    public int BookId { get; set; }
    public string Title { get; set; } = string.Empty;
    public int InitialPage { get; set; } = 1;
    public bool AllowDownload { get; set; } = true;
    public string PdfStreamToken { get; set; } = string.Empty;
}

public class SaveProgressRequest
{
    public int BookId { get; set; }
    public int Page { get; set; }
    public bool IsExplicit { get; set; } = false;
}

public enum BookCardMode
{
    Catalog,
    ReadingProgress,
    Favorite
}

public class BookCardViewModel
{
    public Book Book { get; set; } = null!;
    public BookCardMode Mode { get; set; } = BookCardMode.Catalog;
    public int? LastPage { get; set; }
    public DateTime? LastReadAt { get; set; }
}

public class CreateBookRequestViewModel
{
    [Required(ErrorMessage = "Vui lòng nhập tên sách đề xuất")]
    [StringLength(250, ErrorMessage = "Tên sách không quá 250 ký tự")]
    public string Title { get; set; } = string.Empty;

    [StringLength(150, ErrorMessage = "Tên tác giả không quá 150 ký tự")]
    public string? AuthorName { get; set; }

    [StringLength(1000, ErrorMessage = "Ghi chú không quá 1000 ký tự")]
    public string? Note { get; set; }

    [Required(ErrorMessage = "Vui lòng đính kèm tệp tài liệu PDF")]
    public IFormFile? PdfFile { get; set; }
}

public class PersonalBookshelfViewModel
{
    public string ActiveTab { get; set; } = "reading";
    public List<ReadingHistory> ReadingHistories { get; set; } = [];
    public List<Favorite> Favorites { get; set; } = [];
    public List<BookRequest> BookRequests { get; set; } = [];
}
