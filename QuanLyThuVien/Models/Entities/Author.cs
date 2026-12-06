using System.ComponentModel.DataAnnotations;

namespace QuanLyThuVien.Models;

public class Author
{
    public int Id { get; set; }

    [Required(ErrorMessage = "Tên tác giả không được để trống")]
    [StringLength(150)]
    public string Name { get; set; } = string.Empty;

    [StringLength(2000)]
    public string? Biography { get; set; }

    public ICollection<BookAuthor> BookAuthors { get; set; } = new List<BookAuthor>();
}
