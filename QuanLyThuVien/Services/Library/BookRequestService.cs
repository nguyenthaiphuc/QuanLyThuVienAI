using Microsoft.EntityFrameworkCore;
using QuanLyThuVien.Common;
using QuanLyThuVien.Data;
using QuanLyThuVien.Models;
using QuanLyThuVien.Models.ViewModels;
using QuanLyThuVien.Services.Infrastructure;

namespace QuanLyThuVien.Services.Library;

public class BookRequestService : IBookRequestService
{
    private readonly ApplicationDbContext _context;
    private readonly FileStorageService _storageService;
    private readonly ILogger<BookRequestService> _logger;

    public BookRequestService(
        ApplicationDbContext context,
        FileStorageService storageService,
        ILogger<BookRequestService> logger)
    {
        _context = context;
        _storageService = storageService;
        _logger = logger;
    }

    public async Task<List<BookRequest>> GetUserRequestsAsync(string userId)
    {
        return await _context.BookRequests
            .AsNoTracking()
            .Include(r => r.CreatedBook)
            .Where(r => r.UserId == userId)
            .OrderByDescending(r => r.CreatedAt)
            .ToListAsync();
    }

    public async Task<ServiceResult> CreateRequestAsync(CreateBookRequestViewModel model, string userId)
    {
        var (isValid, errorMessage) = _storageService.ValidatePdf(model.PdfFile);
        if (!isValid)
        {
            return ServiceResult.Fail(errorMessage ?? "Tệp PDF không hợp lệ.");
        }

        string? relativePath = null;
        try
        {
            relativePath = await _storageService.SavePdfAsync(model.PdfFile!, subFolder: "requests");

            var request = new BookRequest
            {
                UserId = userId,
                Title = model.Title.Trim(),
                AuthorName = model.AuthorName?.Trim(),
                Note = model.Note?.Trim(),
                PdfPath = relativePath,
                OriginalFileName = Path.GetFileName(model.PdfFile!.FileName),
                PdfSize = model.PdfFile.Length,
                Status = RequestStatus.Pending,
                CreatedAt = DateTime.UtcNow
            };

            _context.BookRequests.Add(request);
            await _context.SaveChangesAsync();

            return ServiceResult.Ok("Đề xuất sách và tệp PDF đã được gửi thành công. Quản trị viên sẽ sớm xem xét.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi xảy ra trong quá trình lưu đề xuất sách.");
            if (!string.IsNullOrEmpty(relativePath))
            {
                _storageService.DeleteStorageFile(relativePath);
            }
            return ServiceResult.Fail("Không thể lưu đề xuất lúc này do sự cố hệ thống. Vui lòng thử lại sau.");
        }
    }

    public async Task<List<BookRequest>> GetAdminRequestsAsync(string? status)
    {
        var query = _context.BookRequests
            .AsNoTracking()
            .Include(r => r.User)
            .Include(r => r.ReviewedBy)
            .Include(r => r.CreatedBook)
            .AsQueryable();

        if (!string.IsNullOrWhiteSpace(status) && RequestStatus.All.Contains(status))
        {
            query = query.Where(r => r.Status == status);
        }

        return await query
            .OrderByDescending(r => r.CreatedAt)
            .ToListAsync();
    }

    public async Task<AdminBookRequestDetailsViewModel?> GetAdminRequestDetailsAsync(int id)
    {
        var request = await _context.BookRequests
            .AsNoTracking()
            .Include(r => r.User)
            .Include(r => r.ReviewedBy)
            .Include(r => r.CreatedBook)
            .FirstOrDefaultAsync(r => r.Id == id);

        if (request == null) return null;

        var categories = await _context.Categories.AsNoTracking().OrderBy(c => c.Name).ToListAsync();
        var authors = await _context.Authors.AsNoTracking().OrderBy(a => a.Name).ToListAsync();

        var preselectedAuthorIds = new List<int>();
        if (!string.IsNullOrWhiteSpace(request.AuthorName))
        {
            var requestedAuthor = request.AuthorName.Trim().ToLower();
            var matched = authors.FirstOrDefault(a => a.Name.ToLower() == requestedAuthor);
            if (matched != null)
            {
                preselectedAuthorIds.Add(matched.Id);
            }
        }

        return new AdminBookRequestDetailsViewModel
        {
            Request = request,
            AvailableCategories = categories,
            AvailableAuthors = authors,
            PreselectedAuthorIds = preselectedAuthorIds
        };
    }

    public async Task<ServiceResult<int?>> ApproveRequestAsync(int id, string? adminNote, string reviewerId, List<int>? categoryIds = null, int? categoryId = null, bool createBook = true, List<int>? authorIds = null)
    {
        using var transaction = await _context.Database.BeginTransactionAsync();
        string? originalRequestPdfPath = null;
        string? movedBookPdfPath = null;
        try
        {
            var request = await _context.BookRequests.FirstOrDefaultAsync(r => r.Id == id);
            if (request == null)
            {
                return ServiceResult<int?>.Fail("Không tìm thấy đề xuất.");
            }

            if (request.Status != RequestStatus.Pending)
            {
                return ServiceResult<int?>.Fail("Đề xuất này đã được xử lý trước đó, không thể xét duyệt lại.");
            }

            request.ReviewedById = reviewerId;
            request.ReviewedAt = DateTime.UtcNow;
            request.AdminNote = adminNote?.Trim();

            int? createdBookId = null;

            if (createBook)
            {
                var targetCategoryIds = new List<int>();
                if (categoryIds != null && categoryIds.Any())
                {
                    targetCategoryIds = categoryIds.Where(c => c > 0).Distinct().ToList();
                }
                else if (categoryId.HasValue && categoryId.Value > 0)
                {
                    targetCategoryIds.Add(categoryId.Value);
                }

                if (!targetCategoryIds.Any())
                {
                    return ServiceResult<int?>.Fail("Vui lòng chọn ít nhất một thể loại cho sách trước khi phê duyệt.");
                }

                originalRequestPdfPath = request.PdfPath;
                movedBookPdfPath = _storageService.MoveRequestPdfToBooks(originalRequestPdfPath);
                request.PdfPath = movedBookPdfPath;

                var newBook = new Book
                {
                    Title = request.Title,
                    Description = string.IsNullOrWhiteSpace(request.Note) ? null : $"Được tạo từ đề xuất của bạn đọc. Ghi chú: {request.Note}",
                    UploadedById = request.UserId,
                    PdfPath = movedBookPdfPath,
                    PdfSize = request.PdfSize,
                    Status = BookStatus.Draft,
                    CreatedAt = DateTime.UtcNow
                };

                foreach (var catId in targetCategoryIds)
                {
                    newBook.BookCategories.Add(new BookCategory { CategoryId = catId });
                }

                var validAuthorIds = authorIds?.Where(a => a > 0).Distinct().ToList() ?? new List<int>();
                if (validAuthorIds.Any())
                {
                    foreach (var authId in validAuthorIds)
                    {
                        newBook.BookAuthors.Add(new BookAuthor { AuthorId = authId });
                    }
                }
                else if (!string.IsNullOrWhiteSpace(request.AuthorName))
                {
                    var authorName = request.AuthorName.Trim();
                    var author = await _context.Authors.FirstOrDefaultAsync(a => a.Name.ToLower() == authorName.ToLower());
                    if (author == null)
                    {
                        author = new Author { Name = authorName };
                        _context.Authors.Add(author);
                        await _context.SaveChangesAsync();
                    }
                    newBook.BookAuthors.Add(new BookAuthor { AuthorId = author.Id });
                }

                _context.Books.Add(newBook);
                await _context.SaveChangesAsync();

                request.CreatedBookId = newBook.Id;
                createdBookId = newBook.Id;
            }

            request.Status = RequestStatus.Approved;
            await _context.SaveChangesAsync();
            await transaction.CommitAsync();

            return ServiceResult<int?>.Ok(createdBookId, $"Đã phê duyệt đề xuất \"{request.Title}\" thành công.");
        }
        catch (Exception ex)
        {
            await transaction.RollbackAsync();
            if (!string.IsNullOrEmpty(movedBookPdfPath) && !string.IsNullOrEmpty(originalRequestPdfPath))
            {
                _storageService.TryRestoreMovedPdf(movedBookPdfPath, originalRequestPdfPath);
            }
            _logger.LogError(ex, "Lỗi khi xử lý phê duyệt đề xuất ID {RequestId}.", id);
            return ServiceResult<int?>.Fail("Không thể xử lý đề xuất lúc này do sự cố hệ thống.");
        }
    }

    public async Task<ServiceResult> RejectRequestAsync(int id, string? adminNote, string reviewerId)
    {
        var request = await _context.BookRequests.FirstOrDefaultAsync(r => r.Id == id);
        if (request == null)
        {
            return ServiceResult.Fail("Không tìm thấy đề xuất.");
        }

        if (request.Status != RequestStatus.Pending)
        {
            return ServiceResult.Fail("Đề xuất này đã được xử lý trước đó, không thể xét duyệt lại.");
        }

        request.ReviewedById = reviewerId;
        request.ReviewedAt = DateTime.UtcNow;
        request.AdminNote = adminNote?.Trim();
        request.Status = RequestStatus.Rejected;

        await _context.SaveChangesAsync();
        return ServiceResult.Ok($"Đã từ chối đề xuất \"{request.Title}\".");
    }

    public async Task<ServiceResult<FileStream>> GetRequestPdfStreamAsync(int id)
    {
        var request = await _context.BookRequests.FindAsync(id);
        if (request == null)
        {
            return ServiceResult<FileStream>.Fail("Không tìm thấy đề xuất.");
        }

        var fullPath = _storageService.GetSafeStorageFullPath(request.PdfPath);
        if (fullPath == null || !File.Exists(fullPath))
        {
            return ServiceResult<FileStream>.Fail("Không tìm thấy tệp PDF đính kèm của đề xuất.");
        }

        var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        return ServiceResult<FileStream>.Ok(stream);
    }
}
