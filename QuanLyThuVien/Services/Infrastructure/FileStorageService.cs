namespace QuanLyThuVien.Services.Infrastructure;

/// <summary>
/// Quản lý lưu trữ tệp vật lý cho hệ thống thư viện.
/// Toàn bộ tệp PDF được lưu ngoài wwwroot để ngăn chặn truy cập trực tiếp qua URL.
/// </summary>
public class FileStorageService
{
    private readonly string _storageRoot;
    private readonly string _storageRootWithSeparator;
    private readonly string _wwwrootPath;
    private readonly ILogger<FileStorageService>? _logger;

    // Giới hạn dung lượng PDF tối đa 50 MiB = 52,428,800 bytes
    public const long MaxPdfSizeBytes = 50 * 1024 * 1024;

    // Chữ ký nhị phân bắt buộc của định dạng PDF ("%PDF-")
    private static readonly byte[] PdfHeader = [0x25, 0x50, 0x44, 0x46, 0x2D];

    public FileStorageService(IWebHostEnvironment env, IConfiguration config, ILogger<FileStorageService>? logger = null)
    {
        _logger = logger;
        _wwwrootPath = env.WebRootPath ?? Path.Combine(env.ContentRootPath, "wwwroot");
        var configuredPath = config["FileStorage:RootPath"];

        _storageRoot = !string.IsNullOrWhiteSpace(configuredPath)
            ? (Path.IsPathRooted(configuredPath)
                ? Path.GetFullPath(configuredPath)
                : Path.GetFullPath(Path.Combine(env.ContentRootPath, configuredPath)))
            : Path.Combine(env.ContentRootPath, "Storage");
        _storageRootWithSeparator = Path.EndsInDirectorySeparator(_storageRoot)
            ? _storageRoot
            : _storageRoot + Path.DirectorySeparatorChar;

        // Khởi tạo các thư mục lưu trữ an toàn nếu chưa tồn tại
        Directory.CreateDirectory(Path.Combine(_storageRoot, "books"));
        Directory.CreateDirectory(Path.Combine(_storageRoot, "requests"));
        Directory.CreateDirectory(Path.Combine(_storageRoot, "tessdata"));
        Directory.CreateDirectory(Path.Combine(_wwwrootPath, "uploads", "covers"));
    }

    /// <summary>
    /// Xác thực tệp PDF: Kiểm tra kích thước, phần mở rộng và chữ ký nhị phân %PDF-.
    /// </summary>
    public (bool IsValid, string? ErrorMessage) ValidatePdf(IFormFile? file)
    {
        if (file == null || file.Length == 0)
        {
            return (false, "Vui lòng chọn tệp PDF.");
        }

        if (file.Length > MaxPdfSizeBytes)
        {
            return (false, "Tệp PDF không được vượt quá 50 MiB.");
        }

        var extension = Path.GetExtension(file.FileName);
        if (!string.Equals(extension, ".pdf", StringComparison.OrdinalIgnoreCase))
        {
            return (false, "Tệp phải có định dạng .pdf.");
        }

        using var stream = file.OpenReadStream();
        Span<byte> header = stackalloc byte[5];
        var bytesRead = stream.Read(header);
        if (bytesRead < 5 || !header.SequenceEqual(PdfHeader))
        {
            return (false, "Tệp không phải là định dạng PDF hợp lệ (thiếu chữ ký %PDF-).");
        }

        return (true, null);
    }

    /// <summary>
    /// Lưu tệp PDF an toàn với GUID ngẫu nhiên ra thư mục ngoài wwwroot.
    /// </summary>
    public async Task<string> SavePdfAsync(IFormFile file, string subFolder = "books")
    {
        var safeFileName = $"{Guid.NewGuid():N}.pdf";
        var relativePath = Path.Combine(subFolder, safeFileName).Replace('\\', '/');
        var fullPath = Path.Combine(_storageRoot, subFolder, safeFileName);

        using (var destStream = new FileStream(fullPath, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            await file.CopyToAsync(destStream);
        }

        return relativePath;
    }

    /// <summary>
    /// Di chuyển PDF từ khu vực đề xuất (requests/) sang kho sách chính (books/) khi Admin duyệt,
    /// tránh lưu trùng bản sao trên đĩa.
    /// </summary>
    public string MoveRequestPdfToBooks(string requestRelativePath)
    {
        var sourceFullPath = GetSafeStorageFullPath(requestRelativePath);
        if (sourceFullPath == null || !File.Exists(sourceFullPath))
        {
            throw new FileNotFoundException("Không tìm thấy tệp PDF của đề xuất.");
        }

        var newFileName = $"{Guid.NewGuid():N}.pdf";
        var newRelativePath = Path.Combine("books", newFileName).Replace('\\', '/');
        var destFullPath = Path.Combine(_storageRoot, "books", newFileName);

        File.Move(sourceFullPath, destFullPath, overwrite: true);
        return newRelativePath;
    }

    /// <summary>
    /// Hoàn tác di chuyển PDF về lại vị trí đề xuất ban đầu khi giao dịch duyệt bị lỗi.
    /// </summary>
    public void TryRestoreMovedPdf(string? movedRelativePath, string? originalRelativePath)
    {
        if (string.IsNullOrWhiteSpace(movedRelativePath) || string.IsNullOrWhiteSpace(originalRelativePath)) return;

        var movedFullPath = GetSafeStorageFullPath(movedRelativePath);
        var originalFullPath = GetSafeStorageFullPath(originalRelativePath);
        if (movedFullPath == null || originalFullPath == null || !File.Exists(movedFullPath)) return;

        try
        {
            var parent = Path.GetDirectoryName(originalFullPath);
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
            File.Move(movedFullPath, originalFullPath, overwrite: true);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Không thể hoàn tác tệp PDF từ {Moved} về {Original}.", movedRelativePath, originalRelativePath);
        }
    }

    /// <summary>
    /// Chuyển đổi đường dẫn tương đối sang tuyệt đối, bảo vệ chống tấn công Path Traversal.
    /// </summary>
    public string? GetSafeStorageFullPath(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath)) return null;

        var normalized = relativePath.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
        if (Path.IsPathRooted(normalized))
        {
            return null;
        }

        var fullPath = Path.GetFullPath(Path.Combine(_storageRoot, normalized));

        // Ngăn chặn truy cập ngoài phạm vi thư mục gốc _storageRoot (bao gồm tiền tố trùng tên thư mục)
        if (!fullPath.StartsWith(_storageRootWithSeparator, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return fullPath;
    }

    /// <summary>
    /// Lưu ảnh bìa sách vào wwwroot/uploads/covers để hiển thị trực tiếp trên trình duyệt.
    /// </summary>
    public async Task<string?> SaveCoverImageAsync(IFormFile? file)
    {
        if (file == null || file.Length == 0) return null;

        var allowedExtensions = new[] { ".jpg", ".jpeg", ".png", ".webp" };
        var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
        if (!allowedExtensions.Contains(ext)) return null;

        if (file.Length > 5 * 1024 * 1024) return null;

        var safeFileName = $"{Guid.NewGuid():N}{ext}";
        var fullPath = Path.Combine(_wwwrootPath, "uploads", "covers", safeFileName);

        using (var stream = new FileStream(fullPath, FileMode.Create))
        {
            await file.CopyToAsync(stream);
        }

        return $"/uploads/covers/{safeFileName}";
    }

    /// <summary>
    /// Xóa tệp PDF vật lý an toàn khỏi hệ thống khi sách bị xóa vĩnh viễn.
    /// </summary>
    public void DeleteStorageFile(string? relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath)) return;
        var fullPath = GetSafeStorageFullPath(relativePath);
        if (fullPath != null && File.Exists(fullPath))
        {
            try { File.Delete(fullPath); }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Không thể xóa tệp lưu trữ tại {Path}.", relativePath);
            }
        }
    }

    /// <summary>
    /// Xóa tệp ảnh bìa khỏi wwwroot/uploads/covers khi cập nhật ảnh mới hoặc xóa sách.
    /// </summary>
    public void DeleteCoverImage(string? coverPath)
    {
        if (string.IsNullOrWhiteSpace(coverPath)) return;

        var fileName = Path.GetFileName(coverPath);
        if (string.IsNullOrWhiteSpace(fileName)) return;

        var fullPath = Path.Combine(_wwwrootPath, "uploads", "covers", fileName);
        if (File.Exists(fullPath))
        {
            try { File.Delete(fullPath); }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Không thể xóa ảnh bìa tại {Path}.", coverPath);
            }
        }
    }
}
