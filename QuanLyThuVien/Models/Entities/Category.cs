using System.ComponentModel.DataAnnotations;

namespace QuanLyThuVien.Models;

public class Category
{
    public int Id { get; set; }

    [Required(ErrorMessage = "Tên thể loại không được để trống")]
    [StringLength(100)]
    public string Name { get; set; } = string.Empty;

    [StringLength(500)]
    public string? Description { get; set; }

    public ICollection<BookCategory> BookCategories { get; set; } = new List<BookCategory>();
}
