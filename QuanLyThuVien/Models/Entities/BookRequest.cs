using System.ComponentModel.DataAnnotations;

namespace QuanLyThuVien.Models;

/// <summary>
/// Thực thể đề xuất bổ sung sách từ thành viên kèm tệp PDF đính kèm.
/// </summary>
public class BookRequest
{
    public int Id { get; set; }

    [Required]
    public string UserId { get; set; } = string.Empty;
    public ApplicationUser User { get; set; } = null!;

    [Required(ErrorMessage = "Tên sách không được để trống")]
    [StringLength(250)]
    public string Title { get; set; } = string.Empty;

    [StringLength(150)]
    public string? AuthorName { get; set; }

    [StringLength(1000)]
    public string? Note { get; set; }

    // Đường dẫn tương đối trong thư mục chờ xét duyệt Storage/requests/
    [Required]
    [StringLength(300)]
    public string PdfPath { get; set; } = string.Empty;

    [Required]
    [StringLength(255)]
    public string OriginalFileName { get; set; } = string.Empty;

    public long PdfSize { get; set; }

    // Trạng thái đề xuất: PENDING (chờ duyệt), APPROVED (đã duyệt), REJECTED (từ chối)
    [Required]
    [StringLength(20)]
    public string Status { get; set; } = RequestStatus.Pending;

    public string? ReviewedById { get; set; }
    public ApplicationUser? ReviewedBy { get; set; }

    public DateTime? ReviewedAt { get; set; }

    [StringLength(1000)]
    public string? AdminNote { get; set; }

    // Khóa ngoại nullable đến sách DRAFT được tạo khi đề xuất được duyệt thành công
    public int? CreatedBookId { get; set; }
    public Book? CreatedBook { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
