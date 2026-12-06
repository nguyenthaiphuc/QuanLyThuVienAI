using System.ComponentModel.DataAnnotations;

namespace QuanLyThuVien.Models;

/// <summary>
/// Thực thể Đánh giá & Bình luận sách từ độc giả.
/// Mỗi độc giả chỉ có tối đa 1 bản ghi đánh giá cho một cuốn sách (Unique index trên UserId, BookId).
/// </summary>
public class BookReview
{
    public int Id { get; set; }

    public int BookId { get; set; }
    public Book Book { get; set; } = null!;

    [Required]
    public string UserId { get; set; } = string.Empty;
    public ApplicationUser User { get; set; } = null!;

    [Range(1, 5, ErrorMessage = "Điểm đánh giá phải từ 1 đến 5 sao.")]
    public int Rating { get; set; }

    [StringLength(2000, ErrorMessage = "Nhận xét không được vượt quá 2000 ký tự.")]
    public string? Comment { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
}
