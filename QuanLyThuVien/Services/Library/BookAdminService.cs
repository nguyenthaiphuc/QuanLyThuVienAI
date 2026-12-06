using Microsoft.EntityFrameworkCore;
using QuanLyThuVien.Common;
using QuanLyThuVien.Data;
using QuanLyThuVien.Models;
using QuanLyThuVien.Models.ViewModels;
using QuanLyThuVien.Services.Ai;
using QuanLyThuVien.Services.Infrastructure;

namespace QuanLyThuVien.Services.Library;

public class BookAdminService : IBookAdminService
{
    private readonly ApplicationDbContext _context;
    private readonly FileStorageService _storageService;
    private readonly IVectorStoreService _vectorStore;
    private readonly IIndexingQueue _indexingQueue;
    private readonly ILogger<BookAdminService> _logger;

    public BookAdminService(
        ApplicationDbContext context,
        FileStorageService storageService,
        IVectorStoreService vectorStore,
        IIndexingQueue indexingQueue,
        ILogger<BookAdminService> logger)
    {
        _context = context;
        _storageService = storageService;
        _vectorStore = vectorStore;
        _indexingQueue = indexingQueue;
        _logger = logger;
    }

    public async Task<(List<Book> Books, int TotalPages, int TotalItems)> GetPagedBooksAsync(string? search, string? status, int page, int pageSize = 15)
    {
        if (page < 1) page = 1;

        var query = _context.Books
            .AsNoTracking()
            .Include(b => b.BookCategories).ThenInclude(bc => bc.Category)
            .Include(b => b.BookAuthors).ThenInclude(ba => ba.Author)
            .AsQueryable();

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(b => b.Title.Contains(term) ||
                                     b.BookAuthors.Any(ba => ba.Author.Name.Contains(term)) ||
                                     (b.ISBN != null && b.ISBN.Contains(term)));
        }

        if (!string.IsNullOrWhiteSpace(status))
        {
            query = query.Where(b => b.Status == status);
        }

        var totalItems = await query.CountAsync();
        var totalPages = (int)Math.Ceiling(totalItems / (double)pageSize);

        var books = await query
            .OrderByDescending(b => b.CreatedAt)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync();

        return (books, totalPages, totalItems);
    }

    public async Task PopulateDropdownsAsync(AdminBookFormViewModel model)
    {
        model.AvailableCategories = await _context.Categories.AsNoTracking().OrderBy(c => c.Name).ToListAsync();
        model.AvailableAuthors = await _context.Authors.AsNoTracking().OrderBy(a => a.Name).ToListAsync();

        if (model.Id > 0)
        {
            model.Reviews = await _context.BookReviews
                .AsNoTracking()
                .Include(r => r.User)
                .Where(r => r.BookId == model.Id)
                .OrderByDescending(r => r.CreatedAt)
                .Select(r => new AdminBookReviewItemViewModel(
                    r.Id,
                    r.User.FullName ?? r.User.UserName ?? "Bạn đọc",
                    r.User.Email ?? string.Empty,
                    r.Rating,
                    r.Comment,
                    r.CreatedAt,
                    r.UpdatedAt))
                .ToListAsync();
        }
        else
        {
            model.Reviews = new List<AdminBookReviewItemViewModel>();
        }
    }

    public async Task<ServiceResult<int>> CreateBookAsync(AdminBookFormViewModel model, string? uploaderId)
    {
        var (isValidPdf, pdfError) = _storageService.ValidatePdf(model.PdfFile);
        if (!isValidPdf)
        {
            return ServiceResult<int>.Fail(pdfError ?? "Tệp PDF không hợp lệ.");
        }

        var selection = ValidateBookTaxonomySelections(model);
        if (!selection.IsValid)
        {
            return ServiceResult<int>.Fail(selection.ErrorMessage!);
        }

        if (model.PublishNow && (string.IsNullOrWhiteSpace(model.RightsSource) || !model.ConfirmRights))
        {
            return ServiceResult<int>.Fail("Để công bố ngay, vui lòng nhập cơ sở quyền phân phối và tích xác nhận bản quyền.");
        }

        string? pdfRelativePath = null;
        string? coverRelativePath = null;

        try
        {
            pdfRelativePath = await _storageService.SavePdfAsync(model.PdfFile!, "books");

            if (model.CoverImage != null && model.CoverImage.Length > 0)
            {
                coverRelativePath = await _storageService.SaveCoverImageAsync(model.CoverImage);
            }

            var book = new Book
            {
                UploadedById = uploaderId,
                CoverPath = coverRelativePath,
                PdfPath = pdfRelativePath,
                PdfSize = model.PdfFile!.Length,
                Status = model.PublishNow ? BookStatus.Published : BookStatus.Draft,
                CreatedAt = DateTime.UtcNow
            };

            ApplyBookMetadata(book, model);
            if (model.ConfirmRights && !string.IsNullOrWhiteSpace(book.RightsSource))
            {
                book.RightsConfirmedAt = DateTime.UtcNow;
            }

            await SyncBookTaxonomyAsync(book, selection.CategoryIds, selection.NewCategoryName, selection.AuthorIds, selection.NewAuthorName, clearExisting: false);

            _context.Books.Add(book);
            await _context.SaveChangesAsync();

            if (book.Status == BookStatus.Published)
            {
                await _indexingQueue.QueueBookAsync(book.Id, book.Title);
                return ServiceResult<int>.Ok(book.Id, $"Sách \"{book.Title}\" đã được biên mục và công bố thành công.");
            }

            return ServiceResult<int>.Ok(book.Id, $"Sách \"{book.Title}\" đã được lưu ở trạng thái Nháp.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi xảy ra trong quá trình tạo mới sách.");
            if (!string.IsNullOrEmpty(pdfRelativePath))
            {
                _storageService.DeleteStorageFile(pdfRelativePath);
            }
            if (!string.IsNullOrEmpty(coverRelativePath))
            {
                _storageService.DeleteCoverImage(coverRelativePath);
            }
            return ServiceResult<int>.Fail("Không thể lưu sách lúc này do sự cố hệ thống. Vui lòng thử lại sau.");
        }
    }

    public async Task<AdminBookFormViewModel?> GetBookForEditAsync(int id)
    {
        var book = await _context.Books
            .Include(b => b.BookCategories).ThenInclude(bc => bc.Category)
            .Include(b => b.BookAuthors).ThenInclude(ba => ba.Author)
            .FirstOrDefaultAsync(b => b.Id == id);

        if (book == null) return null;

        return new AdminBookFormViewModel
        {
            Id = book.Id,
            Title = book.Title,
            Description = book.Description,
            SelectedCategoryIds = book.BookCategories.Select(bc => bc.CategoryId).ToList(),
            ISBN = book.ISBN,
            Publisher = book.Publisher,
            PublicationYear = book.PublicationYear,
            Language = book.Language,
            RightsSource = book.RightsSource,
            ConfirmRights = book.RightsConfirmedAt.HasValue || (book.Status == BookStatus.Published && !string.IsNullOrWhiteSpace(book.RightsSource)),
            AllowDownload = book.AllowDownload,
            ExistingCoverPath = book.CoverPath,
            ExistingPdfPath = book.PdfPath,
            SelectedAuthorIds = book.BookAuthors.Select(ba => ba.AuthorId).ToList(),
            Status = book.Status
        };
    }

    public async Task<ServiceResult> UpdateBookAsync(AdminBookFormViewModel model)
    {
        var book = await _context.Books
            .Include(b => b.BookCategories)
            .Include(b => b.BookAuthors)
            .FirstOrDefaultAsync(b => b.Id == model.Id);

        if (book == null)
        {
            return ServiceResult.Fail("Không tìm thấy cuốn sách yêu cầu.");
        }

        var shouldPublishNow = model.PublishNow && book.Status != BookStatus.Published;
        if ((book.Status == BookStatus.Published || shouldPublishNow) && string.IsNullOrWhiteSpace(model.RightsSource))
        {
            return ServiceResult.Fail("Cần nhập cơ sở quyền phân phối (RightsSource) cho sách công bố.");
        }

        if (shouldPublishNow && !model.ConfirmRights)
        {
            return ServiceResult.Fail("Vui lòng tích xác nhận quyền phân phối hợp pháp trước khi công bố sách.");
        }

        var selection = ValidateBookTaxonomySelections(model);
        if (!selection.IsValid)
        {
            return ServiceResult.Fail(selection.ErrorMessage!);
        }

        if (model.PdfFile != null && model.PdfFile.Length > 0)
        {
            var (isValidPdf, pdfError) = _storageService.ValidatePdf(model.PdfFile);
            if (!isValidPdf)
            {
                return ServiceResult.Fail(pdfError ?? "Tệp PDF không hợp lệ.");
            }

            var oldPdfPath = book.PdfPath;
            book.PdfPath = await _storageService.SavePdfAsync(model.PdfFile, "books");
            book.PdfSize = model.PdfFile.Length;
            book.LastIndexedAt = null;
            _storageService.DeleteStorageFile(oldPdfPath);
        }

        if (model.CoverImage != null && model.CoverImage.Length > 0)
        {
            var newCoverPath = await _storageService.SaveCoverImageAsync(model.CoverImage);
            if (newCoverPath != null)
            {
                var oldCoverPath = book.CoverPath;
                book.CoverPath = newCoverPath;
                _storageService.DeleteCoverImage(oldCoverPath);
            }
        }

        ApplyBookMetadata(book, model);
        if (string.IsNullOrWhiteSpace(book.RightsSource))
        {
            book.RightsConfirmedAt = null;
        }
        else if (model.ConfirmRights)
        {
            book.RightsConfirmedAt ??= DateTime.UtcNow;
        }
        else if (!shouldPublishNow && book.Status != BookStatus.Published)
        {
            book.RightsConfirmedAt = null;
        }

        if (shouldPublishNow)
        {
            book.Status = BookStatus.Published;
            book.RightsConfirmedAt ??= DateTime.UtcNow;
        }

        book.UpdatedAt = DateTime.UtcNow;

        await SyncBookTaxonomyAsync(book, selection.CategoryIds, selection.NewCategoryName, selection.AuthorIds, selection.NewAuthorName, clearExisting: true);

        try
        {
            await _context.SaveChangesAsync();
        }
        catch (DbUpdateConcurrencyException)
        {
            return ServiceResult.Fail("Dữ liệu cuốn sách đã bị thay đổi bởi người khác trong lúc bạn đang thao tác. Vui lòng tải lại trang.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi xảy ra khi cập nhật sách ID {BookId}.", model.Id);
            return ServiceResult.Fail("Không thể cập nhật sách lúc này do sự cố hệ thống. Vui lòng thử lại sau.");
        }

        if (book.Status == BookStatus.Published)
        {
            await _indexingQueue.QueueBookAsync(book.Id, book.Title);
        }

        return ServiceResult.Ok(shouldPublishNow
            ? $"Đã lưu và công bố sách \"{book.Title}\" thành công."
            : $"Đã cập nhật thông tin sách \"{book.Title}\" thành công.");
    }

    public Task<ServiceResult> PublishBookAsync(int id)
        => ChangeBookStatusAsync(id, async book =>
        {
            if (string.IsNullOrWhiteSpace(book.RightsSource) || !book.RightsConfirmedAt.HasValue)
            {
                return ServiceResult.Fail("Không thể công bố sách khi chưa nhập cơ sở quyền phân phối (RightsSource) và tích xác nhận bản quyền.");
            }

            book.Status = BookStatus.Published;
            book.UpdatedAt = DateTime.UtcNow;
            await _context.SaveChangesAsync();
            await _indexingQueue.QueueBookAsync(book.Id, book.Title);
            return ServiceResult.Ok($"Sách \"{book.Title}\" đã được công bố thành công.");
        }, "công bố sách");

    public Task<ServiceResult> HideBookAsync(int id)
        => ChangeBookStatusAsync(id, async book =>
        {
            await _vectorStore.DeleteBookVectorsAsync(id);
            book.Status = BookStatus.Hidden;
            book.LastIndexedAt = null;
            book.UpdatedAt = DateTime.UtcNow;
            await _context.SaveChangesAsync();
            return ServiceResult.Ok($"Sách \"{book.Title}\" đã được chuyển sang trạng thái Ẩn.");
        }, "tạm ẩn sách");

    public async Task<ServiceResult> DeleteBookAsync(int id)
    {
        try
        {
            var book = await _context.Books.FindAsync(id);
            if (book == null)
            {
                return ServiceResult.Fail("Không tìm thấy cuốn sách cần xóa.");
            }

            await _vectorStore.DeleteBookVectorsAsync(id);
            _storageService.DeleteStorageFile(book.PdfPath);
            _storageService.DeleteCoverImage(book.CoverPath);

            _context.Books.Remove(book);
            await _context.SaveChangesAsync();

            return ServiceResult.Ok($"Đã xóa vĩnh viễn sách \"{book.Title}\" và dọn dẹp toàn bộ dữ liệu liên quan.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi xảy ra khi xóa sách ID {BookId}.", id);
            return ServiceResult.Fail("Không thể xóa sách lúc này do sự cố hệ thống hoặc ràng buộc dữ liệu.");
        }
    }

    public async Task<CatalogTaxonomySnapshotViewModel> GetTaxonomySnapshotAsync()
    {
        var categories = await _context.Categories
            .AsNoTracking()
            .OrderBy(c => c.Name)
            .Select(c => new CatalogTaxonomyItemViewModel
            {
                Id = c.Id,
                Name = c.Name,
                Notes = c.Description,
                BookCount = c.BookCategories.Count
            })
            .ToListAsync();

        var authors = await _context.Authors
            .AsNoTracking()
            .OrderBy(a => a.Name)
            .Select(a => new CatalogTaxonomyItemViewModel
            {
                Id = a.Id,
                Name = a.Name,
                Notes = a.Biography,
                BookCount = a.BookAuthors.Count
            })
            .ToListAsync();

        return new CatalogTaxonomySnapshotViewModel
        {
            Categories = categories,
            Authors = authors
        };
    }

    public Task<ServiceResult<CatalogTaxonomyItemViewModel>> SaveCategoryAsync(int? id, string name, string? description = null, bool reuseIfExists = false)
        => SaveTaxonomyEntityAsync(
            id,
            name,
            maxNameLength: 100,
            notes: description,
            maxNotesLength: 500,
            entityLabel: "thể loại",
            entityLabelTitle: "Thể loại",
            notesLabel: "Mô tả thể loại",
            reuseIfExists: reuseIfExists,
            findDuplicateAsync: (normalized, excludeId) => _context.Categories.AsNoTracking()
                .FirstOrDefaultAsync(c => c.Name.ToLower() == normalized && (!excludeId.HasValue || c.Id != excludeId.Value)),
            findByIdAsync: targetId => _context.Categories.FindAsync(targetId).AsTask(),
            countBooksAsync: targetId => _context.BookCategories.CountAsync(bc => bc.CategoryId == targetId),
            createEntity: (trimmed, trimmedNotes) =>
            {
                var entity = new Category { Name = trimmed, Description = trimmedNotes };
                _context.Categories.Add(entity);
                return entity;
            },
            updateEntity: (entity, trimmed, trimmedNotes) =>
            {
                entity.Name = trimmed;
                entity.Description = trimmedNotes;
            },
            readEntity: entity => (entity.Id, entity.Name, entity.Description));

    public Task<ServiceResult> DeleteCategoryAsync(int id)
        => DeleteTaxonomyEntityAsync(
            id,
            entityLabel: "thể loại",
            findByIdAsync: targetId => _context.Categories.FindAsync(targetId).AsTask(),
            countBooksAsync: targetId => _context.BookCategories.CountAsync(bc => bc.CategoryId == targetId),
            removeEntity: entity => _context.Categories.Remove(entity),
            getName: entity => entity.Name);

    public Task<ServiceResult<CatalogTaxonomyItemViewModel>> SaveAuthorAsync(int? id, string name, string? biography = null, bool reuseIfExists = false)
        => SaveTaxonomyEntityAsync(
            id,
            name,
            maxNameLength: 150,
            notes: biography,
            maxNotesLength: 2000,
            entityLabel: "tác giả",
            entityLabelTitle: "Tác giả",
            notesLabel: "Tiểu sử tác giả",
            reuseIfExists: reuseIfExists,
            findDuplicateAsync: (normalized, excludeId) => _context.Authors.AsNoTracking()
                .FirstOrDefaultAsync(a => a.Name.ToLower() == normalized && (!excludeId.HasValue || a.Id != excludeId.Value)),
            findByIdAsync: targetId => _context.Authors.FindAsync(targetId).AsTask(),
            countBooksAsync: targetId => _context.BookAuthors.CountAsync(ba => ba.AuthorId == targetId),
            createEntity: (trimmed, trimmedNotes) =>
            {
                var entity = new Author { Name = trimmed, Biography = trimmedNotes };
                _context.Authors.Add(entity);
                return entity;
            },
            updateEntity: (entity, trimmed, trimmedNotes) =>
            {
                entity.Name = trimmed;
                entity.Biography = trimmedNotes;
            },
            readEntity: entity => (entity.Id, entity.Name, entity.Biography));

    public Task<ServiceResult> DeleteAuthorAsync(int id)
        => DeleteTaxonomyEntityAsync(
            id,
            entityLabel: "tác giả",
            findByIdAsync: targetId => _context.Authors.FindAsync(targetId).AsTask(),
            countBooksAsync: targetId => _context.BookAuthors.CountAsync(ba => ba.AuthorId == targetId),
            removeEntity: entity => _context.Authors.Remove(entity),
            getName: entity => entity.Name);

    private static (bool IsValid, List<int> CategoryIds, string? NewCategoryName, List<int> AuthorIds, string? NewAuthorName, string? ErrorMessage)
        ValidateBookTaxonomySelections(AdminBookFormViewModel model)
    {
        var categoryIds = model.SelectedCategoryIds.Where(id => id > 0).Distinct().ToList();
        var newCategoryName = string.IsNullOrWhiteSpace(model.NewCategoryName) ? null : model.NewCategoryName.Trim();
        if (newCategoryName == null && !categoryIds.Any())
        {
            return (false, [], null, [], null, "Vui lòng chọn hoặc nhập ít nhất một thể loại cho sách.");
        }

        var authorIds = model.SelectedAuthorIds.Where(id => id > 0).Distinct().ToList();
        var newAuthorName = string.IsNullOrWhiteSpace(model.NewAuthorName) ? null : model.NewAuthorName.Trim();
        if (newAuthorName == null && !authorIds.Any())
        {
            return (false, [], null, [], null, "Vui lòng chọn hoặc nhập ít nhất một tác giả cho sách.");
        }

        return (true, categoryIds, newCategoryName, authorIds, newAuthorName, null);
    }

    private static void ApplyBookMetadata(Book book, AdminBookFormViewModel model)
    {
        book.Title = model.Title.Trim();
        book.Description = string.IsNullOrWhiteSpace(model.Description) ? null : model.Description.Trim();
        book.ISBN = string.IsNullOrWhiteSpace(model.ISBN) ? null : model.ISBN.Trim();
        book.Publisher = string.IsNullOrWhiteSpace(model.Publisher) ? null : model.Publisher.Trim();
        book.PublicationYear = model.PublicationYear;
        book.Language = string.IsNullOrWhiteSpace(model.Language) ? "Tiếng Việt" : model.Language.Trim();
        book.RightsSource = string.IsNullOrWhiteSpace(model.RightsSource) ? null : model.RightsSource.Trim();
        book.AllowDownload = model.AllowDownload;
    }

    private async Task SyncBookTaxonomyAsync(
        Book book,
        List<int> categoryIds,
        string? newCategoryName,
        List<int> authorIds,
        string? newAuthorName,
        bool clearExisting)
    {
        if (clearExisting)
        {
            book.BookCategories.Clear();
            book.BookAuthors.Clear();
        }

        foreach (var catId in categoryIds)
        {
            book.BookCategories.Add(new BookCategory { CategoryId = catId });
        }

        if (!string.IsNullOrWhiteSpace(newCategoryName))
        {
            var catResult = await SaveCategoryAsync(null, newCategoryName, reuseIfExists: true);
            if (catResult.Success && catResult.Data != null && !book.BookCategories.Any(bc => bc.CategoryId == catResult.Data.Id))
            {
                book.BookCategories.Add(new BookCategory { CategoryId = catResult.Data.Id });
            }
        }

        foreach (var authorId in authorIds)
        {
            book.BookAuthors.Add(new BookAuthor { AuthorId = authorId });
        }

        if (!string.IsNullOrWhiteSpace(newAuthorName))
        {
            var authorResult = await SaveAuthorAsync(null, newAuthorName, reuseIfExists: true);
            if (authorResult.Success && authorResult.Data != null && !book.BookAuthors.Any(ba => ba.AuthorId == authorResult.Data.Id))
            {
                book.BookAuthors.Add(new BookAuthor { AuthorId = authorResult.Data.Id });
            }
        }
    }

    private async Task<ServiceResult> ChangeBookStatusAsync(int id, Func<Book, Task<ServiceResult>> transitionAsync, string operationLabel)
    {
        try
        {
            var book = await _context.Books.FindAsync(id);
            if (book == null)
            {
                return ServiceResult.Fail("Không tìm thấy cuốn sách yêu cầu.");
            }

            return await transitionAsync(book);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi xảy ra khi {Operation} ID {BookId}.", operationLabel, id);
            return ServiceResult.Fail($"Không thể {operationLabel} lúc này do sự cố hệ thống. Vui lòng thử lại sau.");
        }
    }

    private async Task<ServiceResult<CatalogTaxonomyItemViewModel>> SaveTaxonomyEntityAsync<TEntity>(
        int? id,
        string name,
        int maxNameLength,
        string? notes,
        int maxNotesLength,
        string entityLabel,
        string entityLabelTitle,
        string notesLabel,
        bool reuseIfExists,
        Func<string, int?, Task<TEntity?>> findDuplicateAsync,
        Func<int, Task<TEntity?>> findByIdAsync,
        Func<int, Task<int>> countBooksAsync,
        Func<string, string?, TEntity> createEntity,
        Action<TEntity, string, string?> updateEntity,
        Func<TEntity, (int Id, string Name, string? Notes)> readEntity) where TEntity : class
    {
        var trimmed = (name ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return ServiceResult<CatalogTaxonomyItemViewModel>.Fail($"Tên {entityLabel} không được để trống.");
        }
        if (trimmed.Length > maxNameLength)
        {
            return ServiceResult<CatalogTaxonomyItemViewModel>.Fail($"Tên {entityLabel} không được vượt quá {maxNameLength} ký tự.");
        }

        var trimmedNotes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        if (trimmedNotes != null && trimmedNotes.Length > maxNotesLength)
        {
            return ServiceResult<CatalogTaxonomyItemViewModel>.Fail($"{notesLabel} không được vượt quá {maxNotesLength} ký tự.");
        }

        var normalized = trimmed.ToLower();
        var duplicate = await findDuplicateAsync(normalized, id);
        if (duplicate != null)
        {
            var dupData = readEntity(duplicate);
            if (reuseIfExists && (!id.HasValue || id.Value <= 0))
            {
                var dupCount = await countBooksAsync(dupData.Id);
                return ServiceResult<CatalogTaxonomyItemViewModel>.Ok(new CatalogTaxonomyItemViewModel
                {
                    Id = dupData.Id,
                    Name = dupData.Name,
                    Notes = dupData.Notes,
                    BookCount = dupCount
                }, $"Đã chọn {entityLabel} sẵn có \"{dupData.Name}\".");
            }

            return ServiceResult<CatalogTaxonomyItemViewModel>.Fail($"{entityLabelTitle} \"{trimmed}\" đã tồn tại.");
        }

        if (id.HasValue && id.Value > 0)
        {
            var existing = await findByIdAsync(id.Value);
            if (existing == null)
            {
                return ServiceResult<CatalogTaxonomyItemViewModel>.Fail($"Không tìm thấy {entityLabel} cần cập nhật.");
            }

            updateEntity(existing, trimmed, trimmedNotes);
            await _context.SaveChangesAsync();

            var data = readEntity(existing);
            var count = await countBooksAsync(data.Id);
            return ServiceResult<CatalogTaxonomyItemViewModel>.Ok(new CatalogTaxonomyItemViewModel
            {
                Id = data.Id,
                Name = data.Name,
                Notes = data.Notes,
                BookCount = count
            }, $"Đã cập nhật {entityLabel} \"{data.Name}\".");
        }

        var created = createEntity(trimmed, trimmedNotes);
        await _context.SaveChangesAsync();
        var createdData = readEntity(created);
        return ServiceResult<CatalogTaxonomyItemViewModel>.Ok(new CatalogTaxonomyItemViewModel
        {
            Id = createdData.Id,
            Name = createdData.Name,
            Notes = createdData.Notes,
            BookCount = 0
        }, $"Đã thêm {entityLabel} \"{createdData.Name}\".");
    }

    private async Task<ServiceResult> DeleteTaxonomyEntityAsync<TEntity>(
        int id,
        string entityLabel,
        Func<int, Task<TEntity?>> findByIdAsync,
        Func<int, Task<int>> countBooksAsync,
        Action<TEntity> removeEntity,
        Func<TEntity, string> getName) where TEntity : class
    {
        var entity = await findByIdAsync(id);
        if (entity == null)
        {
            return ServiceResult.Fail($"Không tìm thấy {entityLabel}.");
        }

        var usedCount = await countBooksAsync(id);
        var entityName = getName(entity);
        if (usedCount > 0)
        {
            return ServiceResult.Fail($"Không thể xóa {entityLabel} \"{entityName}\" vì vẫn còn {usedCount} đầu sách đang gắn {entityLabel} này.");
        }

        removeEntity(entity);
        await _context.SaveChangesAsync();
        return ServiceResult.Ok($"Đã xóa {entityLabel} \"{entityName}\".");
    }
}
