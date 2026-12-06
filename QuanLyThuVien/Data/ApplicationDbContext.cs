using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using QuanLyThuVien.Models;

namespace QuanLyThuVien.Data;

public class ApplicationDbContext : IdentityDbContext<ApplicationUser>
{
    public ApplicationDbContext(DbContextOptions<ApplicationDbContext> options)
        : base(options)
    {
    }

    public DbSet<Book> Books => Set<Book>();
    public DbSet<Author> Authors => Set<Author>();
    public DbSet<Category> Categories => Set<Category>();
    public DbSet<BookAuthor> BookAuthors => Set<BookAuthor>();
    public DbSet<BookCategory> BookCategories => Set<BookCategory>();
    public DbSet<Favorite> Favorites => Set<Favorite>();
    public DbSet<ReadingHistory> ReadingHistories => Set<ReadingHistory>();
    public DbSet<BookRequest> BookRequests => Set<BookRequest>();
    public DbSet<BookReview> BookReviews => Set<BookReview>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        // Cấu hình Thể loại: Tên duy nhất; Chặn xóa thể loại nếu còn sách liên kết
        builder.Entity<Category>(entity =>
        {
            entity.HasIndex(c => c.Name).IsUnique();
            entity.HasMany(c => c.BookCategories)
                  .WithOne(bc => bc.Category)
                  .HasForeignKey(bc => bc.CategoryId)
                  .OnDelete(DeleteBehavior.Restrict);
        });

        // Bảng liên kết nhiều-nhiều: Sách - Thể loại
        builder.Entity<BookCategory>(entity =>
        {
            entity.HasKey(bc => new { bc.BookId, bc.CategoryId });

            entity.HasOne(bc => bc.Book)
                  .WithMany(b => b.BookCategories)
                  .HasForeignKey(bc => bc.BookId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        // Cấu hình Tác giả: Tên duy nhất; Chặn xóa tác giả nếu còn sách liên kết
        builder.Entity<Author>(entity =>
        {
            entity.HasIndex(a => a.Name).IsUnique();
            entity.HasMany(a => a.BookAuthors)
                  .WithOne(ba => ba.Author)
                  .HasForeignKey(ba => ba.AuthorId)
                  .OnDelete(DeleteBehavior.Restrict);
        });

        // Cấu hình Sách: Index tìm kiếm, concurrency token và liên kết người tải lên
        builder.Entity<Book>(entity =>
        {
            entity.Property(b => b.AllowDownload).HasDefaultValue(true);
            entity.HasIndex(b => b.Status);
            entity.HasIndex(b => b.Title);

            entity.HasOne(b => b.UploadedBy)
                  .WithMany(u => u.UploadedBooks)
                  .HasForeignKey(b => b.UploadedById)
                  .OnDelete(DeleteBehavior.SetNull);

            entity.Property(b => b.RowVersion)
                  .IsRowVersion();
        });

        // Bảng liên kết nhiều-nhiều: Sách - Tác giả
        builder.Entity<BookAuthor>(entity =>
        {
            entity.HasKey(ba => new { ba.BookId, ba.AuthorId });

            entity.HasOne(ba => ba.Book)
                  .WithMany(b => b.BookAuthors)
                  .HasForeignKey(ba => ba.BookId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        // Bảng Yêu thích: Khóa chính kép (UserId, BookId) tránh trùng lặp
        builder.Entity<Favorite>(entity =>
        {
            entity.HasKey(f => new { f.UserId, f.BookId });

            entity.HasOne(f => f.User)
                  .WithMany(u => u.Favorites)
                  .HasForeignKey(f => f.UserId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(f => f.Book)
                  .WithMany(b => b.Favorites)
                  .HasForeignKey(f => f.BookId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        // Lịch sử đọc: Đảm bảo duy nhất một bản ghi tiến độ cho mỗi cặp (UserId, BookId)
        builder.Entity<ReadingHistory>(entity =>
        {
            entity.HasIndex(r => new { r.UserId, r.BookId }).IsUnique();

            entity.HasOne(r => r.User)
                  .WithMany(u => u.ReadingHistories)
                  .HasForeignKey(r => r.UserId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(r => r.Book)
                  .WithMany(b => b.ReadingHistories)
                  .HasForeignKey(r => r.BookId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        // Đề xuất sách: Khi sách bị xóa, gỡ liên kết CreatedBookId về NULL và giữ lại lịch sử đề xuất
        builder.Entity<BookRequest>(entity =>
        {
            entity.HasOne(r => r.User)
                  .WithMany(u => u.BookRequests)
                  .HasForeignKey(r => r.UserId)
                  .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(r => r.ReviewedBy)
                  .WithMany(u => u.ReviewedRequests)
                  .HasForeignKey(r => r.ReviewedById)
                  .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(r => r.CreatedBook)
                  .WithOne(b => b.BookRequest)
                  .HasForeignKey<BookRequest>(r => r.CreatedBookId)
                  .OnDelete(DeleteBehavior.SetNull);

            // Ràng buộc duy nhất khi khác NULL để một cuốn sách chỉ gắn với tối đa một đề xuất đã duyệt
            entity.HasIndex(r => r.CreatedBookId)
                  .IsUnique()
                  .HasFilter("[CreatedBookId] IS NOT NULL");
        });

        // Bảng Đánh giá & Bình luận: Khóa chính đơn, khóa ngoại kép UserId, BookId với Unique Index
        builder.Entity<BookReview>(entity =>
        {
            entity.HasIndex(r => new { r.UserId, r.BookId }).IsUnique();
            entity.HasIndex(r => r.BookId);

            entity.HasOne(r => r.Book)
                  .WithMany(b => b.Reviews)
                  .HasForeignKey(r => r.BookId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(r => r.User)
                  .WithMany(u => u.Reviews)
                  .HasForeignKey(r => r.UserId)
                  .OnDelete(DeleteBehavior.Cascade);
        });
    }
}
