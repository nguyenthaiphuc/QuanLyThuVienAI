using System.Collections.Concurrent;
using System.Threading.Channels;

namespace QuanLyThuVien.Services.Ai;

/// <summary>
/// Bản ghi nhật ký in-memory cho tác vụ lập chỉ mục vector, phục vụ giám sát trên Dashboard Admin.
/// </summary>
public class IndexingTaskLog
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
    public int BookId { get; set; }
    public string BookTitle { get; set; } = string.Empty;
    public string Status { get; set; } = "PENDING"; // PENDING, PROCESSING, COMPLETED, FAILED, CANCELLED
    public int? TotalPages { get; set; }
    public int? ProcessedPages { get; set; }
    public int? TotalChunks { get; set; }
    public int RetryCount { get; set; }
    public string? ErrorMessage { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? StartedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
}

/// <summary>
/// Giao diện hàng đợi hướng sự kiện (In-Memory Channel Queue) cho các tác vụ lập chỉ mục sách.
/// </summary>
public interface IIndexingQueue
{
    ValueTask<bool> QueueBookAsync(int bookId, string? bookTitle = null, CancellationToken cancellationToken = default);
    IAsyncEnumerable<int> ReadAllAsync(CancellationToken cancellationToken = default);

    void SetRunning(int bookId, string bookTitle, CancellationTokenSource cts);
    void UpdateRunningProgress(int processedPages, int totalPages, int? totalChunks = null);
    void CompleteRunning(int bookId, int totalPages, int totalChunks);
    void FailRunning(int bookId, string errorMessage);
    void CancelRunning(int bookId);

    bool CancelCurrentRunning();
    int CancelPending();

    int? CurrentlyRunningBookId { get; }
    int PendingCount { get; }
    bool IsBookActive(int bookId);
    IReadOnlyList<IndexingTaskLog> GetRecentHistory();
}

/// <summary>
/// Triển khai hàng đợi bằng System.Threading.Channels hiệu năng cao (Zero-allocation / Thread-safe).
/// Quản lý trạng thái và lưu giữ 30 nhật ký tác vụ gần nhất trên RAM.
/// </summary>
public class IndexingQueue : IIndexingQueue
{
    private readonly Channel<int> _channel;
    private readonly object _lock = new();
    private readonly HashSet<int> _activeBookIds = new();
    private readonly List<IndexingTaskLog> _recentHistory = new();
    private const int MaxHistoryCount = 30;

    private int? _currentlyRunningBookId;
    private CancellationTokenSource? _runningCts;

    public IndexingQueue()
    {
        var options = new BoundedChannelOptions(1000)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = false,
            SingleWriter = false
        };
        _channel = Channel.CreateBounded<int>(options);
    }

    public async ValueTask<bool> QueueBookAsync(int bookId, string? bookTitle = null, CancellationToken cancellationToken = default)
    {
        lock (_lock)
        {
            if (_activeBookIds.Contains(bookId))
            {
                return false; // Đã nằm trong hàng đợi hoặc đang xử lý
            }

            _activeBookIds.Add(bookId);

            var log = new IndexingTaskLog
            {
                BookId = bookId,
                BookTitle = !string.IsNullOrWhiteSpace(bookTitle) ? bookTitle : $"Sách #{bookId}",
                Status = "PENDING",
                CreatedAt = DateTime.UtcNow
            };
            AddToHistoryLocked(log);
        }

        await _channel.Writer.WriteAsync(bookId, cancellationToken);
        return true;
    }

    public IAsyncEnumerable<int> ReadAllAsync(CancellationToken cancellationToken = default)
    {
        return _channel.Reader.ReadAllAsync(cancellationToken);
    }

    public void SetRunning(int bookId, string bookTitle, CancellationTokenSource cts)
    {
        lock (_lock)
        {
            _currentlyRunningBookId = bookId;
            _runningCts = cts;

            var existing = _recentHistory.FirstOrDefault(h => h.BookId == bookId && (h.Status == "PENDING" || h.Status == "PROCESSING"));
            if (existing != null)
            {
                existing.Status = "PROCESSING";
                existing.StartedAt = DateTime.UtcNow;
                if (!string.IsNullOrWhiteSpace(bookTitle))
                {
                    existing.BookTitle = bookTitle;
                }
            }
            else
            {
                var log = new IndexingTaskLog
                {
                    BookId = bookId,
                    BookTitle = bookTitle,
                    Status = "PROCESSING",
                    StartedAt = DateTime.UtcNow
                };
                AddToHistoryLocked(log);
            }
        }
    }

    public void UpdateRunningProgress(int processedPages, int totalPages, int? totalChunks = null)
    {
        lock (_lock)
        {
            if (_currentlyRunningBookId == null) return;
            var running = _recentHistory.FirstOrDefault(h => h.BookId == _currentlyRunningBookId.Value && h.Status == "PROCESSING");
            if (running != null)
            {
                running.ProcessedPages = processedPages;
                running.TotalPages = totalPages;
                if (totalChunks.HasValue)
                {
                    running.TotalChunks = totalChunks.Value;
                }
            }
        }
    }

    public void CompleteRunning(int bookId, int totalPages, int totalChunks)
    {
        lock (_lock)
        {
            _activeBookIds.Remove(bookId);
            if (_currentlyRunningBookId == bookId)
            {
                _currentlyRunningBookId = null;
                _runningCts = null;
            }

            var log = _recentHistory.FirstOrDefault(h => h.BookId == bookId && (h.Status == "PROCESSING" || h.Status == "PENDING"));
            if (log != null)
            {
                log.Status = "COMPLETED";
                log.TotalPages = totalPages;
                log.ProcessedPages = totalPages;
                log.TotalChunks = totalChunks;
                log.CompletedAt = DateTime.UtcNow;
                log.ErrorMessage = null;
            }
        }
    }

    public void FailRunning(int bookId, string errorMessage)
    {
        lock (_lock)
        {
            _activeBookIds.Remove(bookId);
            if (_currentlyRunningBookId == bookId)
            {
                _currentlyRunningBookId = null;
                _runningCts = null;
            }

            var log = _recentHistory.FirstOrDefault(h => h.BookId == bookId && (h.Status == "PROCESSING" || h.Status == "PENDING"));
            if (log != null)
            {
                log.Status = "FAILED";
                log.CompletedAt = DateTime.UtcNow;
                log.ErrorMessage = errorMessage;
            }
        }
    }

    public void CancelRunning(int bookId)
    {
        lock (_lock)
        {
            _activeBookIds.Remove(bookId);
            if (_currentlyRunningBookId == bookId)
            {
                _currentlyRunningBookId = null;
                _runningCts = null;
            }

            var log = _recentHistory.FirstOrDefault(h => h.BookId == bookId && (h.Status == "PROCESSING" || h.Status == "PENDING"));
            if (log != null)
            {
                log.Status = "CANCELLED";
                log.CompletedAt = DateTime.UtcNow;
                log.ErrorMessage = "Đã hủy bởi quản trị viên.";
            }
        }
    }

    public bool CancelCurrentRunning()
    {
        lock (_lock)
        {
            if (_runningCts != null && !_runningCts.IsCancellationRequested)
            {
                _runningCts.Cancel();
                return true;
            }
            return false;
        }
    }

    public int CancelPending()
    {
        lock (_lock)
        {
            int count = 0;
            while (_channel.Reader.TryRead(out var queuedBookId))
            {
                _activeBookIds.Remove(queuedBookId);
                var log = _recentHistory.FirstOrDefault(h => h.BookId == queuedBookId && h.Status == "PENDING");
                if (log != null)
                {
                    log.Status = "CANCELLED";
                    log.CompletedAt = DateTime.UtcNow;
                    log.ErrorMessage = "Đã hủy bởi quản trị viên từ hàng đợi.";
                }
                count++;
            }
            return count;
        }
    }

    public int? CurrentlyRunningBookId
    {
        get
        {
            lock (_lock)
            {
                return _currentlyRunningBookId;
            }
        }
    }

    public int PendingCount
    {
        get
        {
            lock (_lock)
            {
                return _channel.Reader.Count;
            }
        }
    }

    public bool IsBookActive(int bookId)
    {
        lock (_lock)
        {
            return _activeBookIds.Contains(bookId);
        }
    }

    public IReadOnlyList<IndexingTaskLog> GetRecentHistory()
    {
        lock (_lock)
        {
            return _recentHistory.OrderByDescending(h => h.CreatedAt).ToList();
        }
    }

    private void AddToHistoryLocked(IndexingTaskLog log)
    {
        _recentHistory.Insert(0, log);
        if (_recentHistory.Count > MaxHistoryCount)
        {
            _recentHistory.RemoveAt(_recentHistory.Count - 1);
        }
    }
}
