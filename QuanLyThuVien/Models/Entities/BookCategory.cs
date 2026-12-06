namespace QuanLyThuVien.Models;

/// <summary>
/// Bảng liên kết nhiều - nhiều giữa Sách (Book) và Thể loại (Category).
/// Cho phép 1 cuốn sách thuộc về nhiều thể loại khác nhau và 1 thể loại chứa nhiều cuốn sách.
/// </summary>
public class BookCategory
{
    public int BookId { get; set; }
    public Book Book { get; set; } = null!;

    public int CategoryId { get; set; }
    public Category Category { get; set; } = null!;
}
