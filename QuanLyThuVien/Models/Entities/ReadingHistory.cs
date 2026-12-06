using System.ComponentModel.DataAnnotations;

namespace QuanLyThuVien.Models;

public class ReadingHistory
{
    public int Id { get; set; }

    [Required]
    public string UserId { get; set; } = string.Empty;
    public ApplicationUser User { get; set; } = null!;

    public int BookId { get; set; }
    public Book Book { get; set; } = null!;

    [Range(1, int.MaxValue)]
    public int LastPage { get; set; } = 1;

    public DateTime LastReadAt { get; set; } = DateTime.UtcNow;
}
