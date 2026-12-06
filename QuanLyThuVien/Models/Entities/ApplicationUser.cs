using Microsoft.AspNetCore.Identity;

namespace QuanLyThuVien.Models;

public class ApplicationUser : IdentityUser
{
    public string FullName { get; set; } = string.Empty;
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public ICollection<Book> UploadedBooks { get; set; } = new List<Book>();
    public ICollection<Favorite> Favorites { get; set; } = new List<Favorite>();
    public ICollection<ReadingHistory> ReadingHistories { get; set; } = new List<ReadingHistory>();
    public ICollection<BookRequest> BookRequests { get; set; } = new List<BookRequest>();
    public ICollection<BookRequest> ReviewedRequests { get; set; } = new List<BookRequest>();
    public ICollection<BookReview> Reviews { get; set; } = new List<BookReview>();
}
