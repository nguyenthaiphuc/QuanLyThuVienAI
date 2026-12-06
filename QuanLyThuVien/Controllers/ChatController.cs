using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using QuanLyThuVien.Models.Options;
using QuanLyThuVien.Services.Ai;

namespace QuanLyThuVien.Controllers;

public class DeepChatMessage
{
    [JsonPropertyName("role")]
    public string Role { get; set; } = "user";

    [JsonPropertyName("text")]
    public string Text { get; set; } = string.Empty;
}

public class DeepChatRequest
{
    [JsonPropertyName("messages")]
    public List<DeepChatMessage> Messages { get; set; } = [];

    [JsonPropertyName("bookId")]
    public int? BookId { get; set; }

    [JsonPropertyName("currentPage")]
    public int? CurrentPage { get; set; }
}

[ApiController]
[Route("api/[controller]")]
public class ChatController : ControllerBase
{
    private const int MaxHistoryMessages = 8;
    private const int MaxMessageLength = 4000;

    private readonly IChatClient? _chatClient;
    private readonly LibraryAiTools _tools;
    private readonly GeminiOptions _staticGeminiOptions;
    private readonly IOptionsMonitor<GeminiOptions>? _geminiMonitor;
    private readonly IChatbotRuntimeState? _runtimeState;
    private readonly IGeminiSpeechService? _speechService;
    private readonly ILogger<ChatController> _logger;

    private GeminiOptions CurrentGeminiOptions => _geminiMonitor?.CurrentValue ?? _staticGeminiOptions;

    public ChatController(
        LibraryAiTools tools,
        IOptions<GeminiOptions> geminiOptions,
        ILogger<ChatController> logger,
        IChatClient? chatClient = null,
        IChatbotRuntimeState? runtimeState = null,
        IGeminiSpeechService? speechService = null,
        IOptionsMonitor<GeminiOptions>? geminiMonitor = null)
    {
        _tools = tools;
        _staticGeminiOptions = geminiOptions.Value;
        _logger = logger;
        _chatClient = chatClient;
        _runtimeState = runtimeState;
        _speechService = speechService;
        _geminiMonitor = geminiMonitor;
    }

    private string ResolveGeminiApiKey()
        => CurrentGeminiOptions.ApiKey?.Trim() ?? string.Empty;

    private int ResolveMaxAudioBytes()
        => CurrentGeminiOptions.MaxAudioBytes > 0 ? CurrentGeminiOptions.MaxAudioBytes : 8 * 1024 * 1024;

    /// <summary>
    /// Stream câu trả lời của AI và Function Calling về giao diện Deep Chat qua HTTP SSE.
    /// </summary>
    [HttpPost("stream")]
    [EnableRateLimiting("ChatStreamLimiter")]
    public async Task StreamChat([FromBody] DeepChatRequest? request, CancellationToken cancellationToken)
    {
        Response.ContentType = "text/event-stream";
        Response.Headers.Append("Cache-Control", "no-cache");
        Response.Headers.Append("X-Accel-Buffering", "no");

        if (request == null || request.Messages.Count == 0)
        {
            await WriteSseUpdateAsync("Vui lòng nhập nội dung câu hỏi trước khi gửi.", cancellationToken, isError: true);
            return;
        }

        _tools.SetCurrentReadingContext(request.BookId, request.CurrentPage);

        if (_runtimeState != null && !_runtimeState.IsEnabled)
        {
            var msg = string.IsNullOrWhiteSpace(_runtimeState.MaintenanceMessage)
                ? "⚠️ Hệ thống Chatbot hiện đang tạm bảo trì để cập nhật dữ liệu. Quý độc giả vui lòng quay lại sau ít phút!"
                : $"⚠️ {_runtimeState.MaintenanceMessage}";
            await WriteSseUpdateAsync(msg, cancellationToken, isError: true);
            return;
        }

        if (_chatClient == null || string.IsNullOrWhiteSpace(ResolveGeminiApiKey()))
        {
            var fallbackMsg = "⚠️ **Chưa cấu hình Gemini API Key:** Quản trị viên cần thiết lập khóa API trong mục Quản trị AI để kích hoạt Trợ lý ảo.\n\n" +
                              "👉 Trong lúc này, bạn có thể bấm vào các nút **Gợi ý** bên dưới để tra cứu nhanh!";
            await WriteSseUpdateAsync(fallbackMsg, cancellationToken, isError: true);
            return;
        }

        var sanitizedHistory = request.Messages
            .Where(m => !string.IsNullOrWhiteSpace(m.Text))
            .TakeLast(MaxHistoryMessages)
            .Select(m =>
            {
                var trimmed = m.Text.Trim();
                if (trimmed.Length > MaxMessageLength) trimmed = trimmed[..MaxMessageLength];
                var role = m.Role.Equals("ai", StringComparison.OrdinalIgnoreCase) ||
                           m.Role.Equals("assistant", StringComparison.OrdinalIgnoreCase)
                    ? ChatRole.Assistant
                    : ChatRole.User;
                return new ChatMessage(role, trimmed);
            })
            .ToList();

        if (sanitizedHistory.Count == 0)
        {
            await WriteSseUpdateAsync("Vui lòng nhập nội dung câu hỏi hợp lệ.", cancellationToken, isError: true);
            return;
        }

        try
        {
            var effectivePrompt = ChatbotPromptProvider.BuildEffectivePrompt(CurrentGeminiOptions.CustomSystemPrompt);
            var messages = new List<ChatMessage>(1 + sanitizedHistory.Count)
            {
                new(ChatRole.System, effectivePrompt)
            };
            messages.AddRange(sanitizedHistory);

            var tools = new List<AITool>
            {
                AIFunctionFactory.Create(
                    method: _tools.GetLibraryStatisticsAsync,
                    name: "get_library_statistics",
                    description: "Thống kê số lượng sách, danh mục, tác giả chính xác từ SQL Server theo thể loại (categoryName), tác giả (authorName), năm (publicationYear) hoặc phân bổ toàn thư viện (includeBreakdown)."),

                AIFunctionFactory.Create(
                    method: _tools.SearchBooksAsync,
                    name: "search_books",
                    description: "Tìm kiếm và lọc danh mục sách theo từ khóa (keyword), thể loại (categoryName), tác giả (authorName) hoặc sắp xếp (sortBy: Newest, HighestRated, MostReviewed, Title)."),

                AIFunctionFactory.Create(
                    method: _tools.GetBookDetailsAsync,
                    name: "get_book_details",
                    description: "Xem thông tin chi tiết một cuốn sách (tác giả, mô tả, nhà xuất bản, năm, đánh giá, quyền tải PDF) bằng mã số sách (bookId)."),

                AIFunctionFactory.Create(
                    method: _tools.RecommendBooksAsync,
                    name: "recommend_books",
                    description: "Gợi ý sách phù hợp dựa trên chủ đề, sở thích hoặc nhu cầu bằng tìm kiếm ngữ nghĩa."),

                AIFunctionFactory.Create(
                    method: _tools.SearchPdfContentAsync,
                    name: "search_pdf_content",
                    description: "Tìm kiếm và trích xuất nội dung chuyên sâu từ các trang trong tài liệu PDF có số trang (yêu cầu đã đăng nhập)."),

                AIFunctionFactory.Create(
                    method: _tools.GetUserAccountInfoAsync,
                    name: "get_user_account_info",
                    description: "Kiểm tra thông tin tài khoản người dùng hiện tại (số sách đang đọc, sách yêu thích)."),

                AIFunctionFactory.Create(
                    method: _tools.GetCurrentReadingPageContentAsync,
                    name: "get_current_reading_page_content",
                    description: "Lấy thông tin và nội dung trang sách người dùng hiện đang đọc trực tuyến (hoặc cuốn sách đọc gần nhất)."),

                AIFunctionFactory.Create(
                    method: _tools.GetBookReviewsAsync,
                    name: "get_book_reviews",
                    description: "Xem các nhận xét, điểm đánh giá sao và phản hồi thực tế của bạn đọc cho một cuốn sách theo bookId."),

                AIFunctionFactory.Create(
                    method: _tools.GetMyBookshelfAsync,
                    name: "get_my_bookshelf",
                    description: "Liệt kê chi tiết danh sách sách đang đọc dở (kèm số trang, link đọc tiếp) và sách đã lưu yêu thích trong Tủ sách cá nhân của bạn đọc hiện tại."),

                AIFunctionFactory.Create(
                    method: _tools.GetMyBookRequestsAsync,
                    name: "get_my_book_requests",
                    description: "Kiểm tra trạng thái các đề xuất đóng góp sách mới (Chờ duyệt/Đã duyệt/Từ chối, ghi chú Admin) của chính bạn đọc hiện tại."),

                AIFunctionFactory.Create(
                    method: _tools.GetCatalogTaxonomiesAsync,
                    name: "get_catalog_taxonomies",
                    description: "Liệt kê đầy đủ danh sách Thể loại và Tác giả hiện có sách công bố kèm số lượng sách và đường dẫn lọc chính xác."),

                AIFunctionFactory.Create(
                    method: _tools.GetBookPagesRangeAsync,
                    name: "get_book_pages_range",
                    description: "Đọc liên tiếp một khoảng trang (tối đa 5 trang/lần) của một cuốn sách PDF để tóm tắt mạch nội dung hoặc đọc tiếp các trang liền kề (yêu cầu đã đăng nhập).")
            };

            var chatOptions = new ChatOptions { Tools = tools };

            await foreach (var update in _chatClient.GetStreamingResponseAsync(messages, chatOptions, cancellationToken))
            {
                if (!string.IsNullOrEmpty(update.Text))
                {
                    await WriteSseUpdateAsync(update.Text, cancellationToken);
                }
            }
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("Người dùng đã hủy kết nối stream chat.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi trong quá trình StreamChat SSE");
            var friendlyMsg = ex.Message.Contains("429") || ex.Message.Contains("RESOURCE_EXHAUSTED") || ex.Message.Contains("TooManyRequests") || ex.Message.Contains("quota", StringComparison.OrdinalIgnoreCase)
                ? "\n\n⚠️ *Hệ thống Gemini API đang tạm chạm giới hạn lượt gọi (Rate Limit 429). Vui lòng đợi vài chục giây rồi thử lại.*"
                : ex.Message.Contains("503") || ex.Message.Contains("demand") || ex.Message.Contains("Unavailable")
                    ? "\n\n⚠️ *Máy chủ Gemini hiện đang có lượng truy cập cao. Vui lòng bấm thử lại sau giây lát, hoặc sử dụng các gợi ý bên dưới.*"
                    : "\n\n⚠️ *Hệ thống trợ lý ảo tạm thời gặp sự cố khi xử lý yêu cầu. Bạn đọc vui lòng thử lại sau giây lát hoặc sử dụng các gợi ý câu hỏi nhanh bên dưới.*";
            await WriteSseUpdateAsync(friendlyMsg, cancellationToken, isError: true);
        }
    }

    private async Task WriteSseUpdateAsync(string text, CancellationToken cancellationToken, bool isError = false)
    {
        var payload = JsonSerializer.Serialize(new { text, isError });
        await Response.WriteAsync($"data: {payload}\n\n", cancellationToken);
        await Response.Body.FlushAsync(cancellationToken);
    }

    /// <summary>
    /// Danh sách Quick Replies chuẩn dùng chung cho cả Widget và API.
    /// </summary>
    [HttpGet("quick-replies")]
    public IActionResult GetQuickReplies()
    {
        return Ok(ChatbotQuickReplies.Groups);
    }

    /// <summary>
    /// Chuyển đoạn âm thanh thu từ micro sang văn bản để người dùng kiểm tra/chỉnh sửa trước khi gửi chat.
    /// </summary>
    [HttpPost("transcribe")]
    [EnableRateLimiting("ChatTranscribeLimiter")]
    [RequestSizeLimit(10 * 1024 * 1024)]
    public async Task<IActionResult> TranscribeAudio(
        IFormFile? audio,
        [FromForm] int? bookId = null,
        [FromForm] string? mimeType = null,
        CancellationToken cancellationToken = default)
    {
        if (_runtimeState != null && !_runtimeState.IsEnabled)
        {
            var msg = string.IsNullOrWhiteSpace(_runtimeState.MaintenanceMessage)
                ? "Hệ thống Chatbot hiện đang tạm bảo trì. Vui lòng thử lại sau."
                : _runtimeState.MaintenanceMessage;
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                success = false,
                text = string.Empty,
                errorCode = "MAINTENANCE",
                message = msg
            });
        }

        if (_speechService == null || string.IsNullOrWhiteSpace(ResolveGeminiApiKey()))
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                success = false,
                text = string.Empty,
                errorCode = "AI_NOT_CONFIGURED",
                message = "Chưa cấu hình Gemini API Key để kích hoạt nhận diện giọng nói."
            });
        }

        if (audio == null || audio.Length == 0)
        {
            return BadRequest(new
            {
                success = false,
                text = string.Empty,
                errorCode = "EMPTY_AUDIO",
                message = "Chưa nhận được tệp âm thanh từ micro."
            });
        }

        var maxBytes = ResolveMaxAudioBytes();
        if (audio.Length > maxBytes)
        {
            var maxMb = Math.Round(maxBytes / (1024.0 * 1024.0), 1);
            return StatusCode(StatusCodes.Status413PayloadTooLarge, new
            {
                success = false,
                text = string.Empty,
                errorCode = "AUDIO_TOO_LARGE",
                message = $"Đoạn ghi âm vượt quá dung lượng tối đa {maxMb} MB."
            });
        }

        var rawMime = !string.IsNullOrWhiteSpace(audio.ContentType) &&
                      !audio.ContentType.Equals("application/octet-stream", StringComparison.OrdinalIgnoreCase)
            ? audio.ContentType
            : mimeType;

        try
        {
            await using var ms = new MemoryStream((int)audio.Length);
            await audio.CopyToAsync(ms, cancellationToken);

            string? bookTitle = null;
            if (bookId.HasValue && bookId.Value > 0)
            {
                bookTitle = await _tools.GetPublishedBookTitleAsync(bookId.Value, cancellationToken);
            }

            var result = await _speechService.TranscribeAsync(
                ms.ToArray(),
                rawMime,
                bookTitle,
                cancellationToken);

            return StatusCode(result.StatusCode, new
            {
                success = result.Success,
                text = result.Text,
                errorCode = result.ErrorCode,
                message = result.ErrorMessage
            });
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("Người dùng đã hủy yêu cầu chuyển giọng nói thành văn bản.");
            return StatusCode(499, new
            {
                success = false,
                text = string.Empty,
                errorCode = "CLIENT_CANCELLED",
                message = "Đã hủy nhận diện giọng nói."
            });
        }
    }

    /// <summary>
    /// Kiểm tra trạng thái khả dụng của Chatbot (Kill Switch, bảo trì, cấu hình AI).
    /// </summary>
    [HttpGet("status")]
    public IActionResult GetChatStatus()
    {
        var isEnabled = _runtimeState == null || _runtimeState.IsEnabled;
        var maintenanceMessage = _runtimeState?.MaintenanceMessage;
        var isAiConfigured = _chatClient != null && !string.IsNullOrWhiteSpace(ResolveGeminiApiKey());

        return Ok(new
        {
            isEnabled = isEnabled && isAiConfigured,
            isKillSwitchOn = !isEnabled,
            maintenanceMessage = isEnabled
                ? null
                : (string.IsNullOrWhiteSpace(maintenanceMessage)
                    ? "Hệ thống Chatbot hiện đang tạm bảo trì để cập nhật dữ liệu. Quý độc giả vui lòng quay lại sau ít phút!"
                    : maintenanceMessage),
            isAiConfigured,
            isSpeechEnabled = isEnabled && isAiConfigured && _speechService != null
        });
    }
}
