using System.ComponentModel.DataAnnotations;

namespace QuanLyThuVien.Models;

/// <summary>
/// Thực thể tài liệu Sách trong thư viện điện tử.
/// </summary>
public class Book
{
    public int Id { get; set; }

    [Required(ErrorMessage = "Tiêu đề không được để trống")]
    [StringLength(250)]
    public string Title { get; set; } = string.Empty;

    public string? Description { get; set; }

    public string? UploadedById { get; set; }
    public ApplicationUser? UploadedBy { get; set; }

    [StringLength(50)]
    public string? ISBN { get; set; }

    [StringLength(150)]
    public string? Publisher { get; set; }

    public int? PublicationYear { get; set; }

    [StringLength(50)]
    public string? Language { get; set; }

    [StringLength(300)]
    public string? CoverPath { get; set; }

    // Đường dẫn lưu trữ tương đối do máy chủ quản lý, nằm ngoài wwwroot
    [Required]
    [StringLength(300)]
    public string PdfPath { get; set; } = string.Empty;

    public long PdfSize { get; set; }

    // Trạng thái sách: DRAFT (nháp), PUBLISHED (công bố), HIDDEN (ẩn)
    [Required]
    [StringLength(20)]
    public string Status { get; set; } = BookStatus.Draft;

    // Cơ sở / nguồn quyền phân phối tài liệu
    [StringLength(500)]
    public string? RightsSource { get; set; }

    // Thời điểm Admin xác nhận cơ sở quyền phân phối (điều kiện tiên quyết để công bố)
    public DateTime? RightsConfirmedAt { get; set; }

    // Chính sách bản quyền: cho phép bạn đọc tải tệp PDF về thiết bị hay chỉ đọc trực tuyến
    public bool AllowDownload { get; set; } = true;

    // Concurrency token bảo vệ cập nhật đồng thời
    [Timestamp]
    public byte[]? RowVersion { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }

    // Thời điểm lập chỉ mục Vector AI thành công gần nhất (null = chưa lập chỉ mục)
    public DateTime? LastIndexedAt { get; set; }

    // Đánh giá trung bình từ bạn đọc (1.0 - 5.0) và tổng số lượt đánh giá
    public double AverageRating { get; set; } = 0.0;
    public int ReviewCount { get; set; } = 0;

    public ICollection<BookAuthor> BookAuthors { get; set; } = new List<BookAuthor>();
    public ICollection<BookCategory> BookCategories { get; set; } = new List<BookCategory>();
    public ICollection<Favorite> Favorites { get; set; } = new List<Favorite>();
    public ICollection<ReadingHistory> ReadingHistories { get; set; } = new List<ReadingHistory>();
    public ICollection<BookReview> Reviews { get; set; } = new List<BookReview>();
    public BookRequest? BookRequest { get; set; }
}
