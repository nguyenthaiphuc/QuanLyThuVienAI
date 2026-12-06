using System.Net;
using Google.GenAI;
using Google.GenAI.Types;
using Microsoft.Extensions.Options;
using QuanLyThuVien.Models.Options;

namespace QuanLyThuVien.Services.Ai;

/// <summary>
/// Chuyển đoạn âm thanh thu từ trình duyệt sang văn bản thông qua Google.GenAI SDK đang cấu hình.
/// Không gắn RAG function calling để giữ chi phí token thấp và tránh gọi nhầm công cụ tìm sách.
/// </summary>
public class GeminiSpeechService : IGeminiSpeechService
{
    private static readonly Dictionary<string, string> AllowedMimeMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["audio/webm"] = "audio/webm",
        ["audio/mp4"] = "audio/mp4",
        ["audio/m4a"] = "audio/m4a",
        ["audio/x-m4a"] = "audio/mp4",
        ["audio/ogg"] = "audio/ogg",
        ["audio/wav"] = "audio/wav",
        ["audio/x-wav"] = "audio/wav",
        ["audio/wave"] = "audio/wav",
        ["audio/mpeg"] = "audio/mpeg",
        ["audio/mp3"] = "audio/mp3",
        ["audio/aac"] = "audio/aac",
        ["audio/flac"] = "audio/flac"
    };

    private readonly Client? _injectedClient;
    private readonly GeminiOptions _options;
    private readonly IOptionsMonitor<GeminiOptions>? _geminiMonitor;
    private readonly ILogger<GeminiSpeechService> _logger;
    private readonly object _clientLock = new();
    private (string ApiKey, Client Client)? _cachedClient;

    private GeminiOptions CurrentOptions => _geminiMonitor?.CurrentValue ?? _options;

    public GeminiSpeechService(
        IOptions<GeminiOptions> options,
        ILogger<GeminiSpeechService> logger,
        Client? client = null,
        IOptionsMonitor<GeminiOptions>? geminiMonitor = null)
    {
        _options = options.Value;
        _logger = logger;
        _injectedClient = client;
        _geminiMonitor = geminiMonitor;
    }

    public static string? NormalizeAudioMimeType(string? rawMimeType)
    {
        if (string.IsNullOrWhiteSpace(rawMimeType))
        {
            return null;
        }

        // MediaRecorder thường gắn thêm codec (vd: "audio/webm;codecs=opus"), Gemini cần base MIME sạch.
        var baseMime = rawMimeType.Split(';', 2)[0].Trim();
        return AllowedMimeMap.TryGetValue(baseMime, out var normalized) ? normalized : null;
    }

    public string ResolveModelId()
    {
        var opts = CurrentOptions;
        if (!string.IsNullOrWhiteSpace(opts.SpeechModel))
        {
            return opts.SpeechModel.Trim();
        }

        return string.IsNullOrWhiteSpace(opts.ChatModel)
            ? "gemini-3.5-flash-lite"
            : opts.ChatModel.Trim();
    }

    private (Client? Client, string ApiKey, int MaxAudioBytes, int TimeoutSeconds) ResolveRuntimeSettings()
    {
        var opts = CurrentOptions;
        var apiKey = opts.ApiKey?.Trim() ?? string.Empty;
        var client = _injectedClient;
        if (client == null && _geminiMonitor != null && !string.IsNullOrWhiteSpace(apiKey))
        {
            lock (_clientLock)
            {
                if (_cachedClient.HasValue && string.Equals(_cachedClient.Value.ApiKey, apiKey, StringComparison.Ordinal))
                {
                    client = _cachedClient.Value.Client;
                }
                else
                {
                    client = new Client(apiKey: apiKey);
                    _cachedClient = (apiKey, client);
                }
            }
        }

        var maxBytes = opts.MaxAudioBytes > 0 ? opts.MaxAudioBytes : 8 * 1024 * 1024;
        var timeoutSeconds = Math.Clamp(opts.SpeechTimeoutSeconds > 0 ? opts.SpeechTimeoutSeconds : 30, 5, 120);
        return (client, apiKey, maxBytes, timeoutSeconds);
    }

    public async Task<SpeechTranscriptionResult> TranscribeAsync(
        byte[] audioBytes,
        string? rawMimeType,
        string? bookContextTitle = null,
        CancellationToken cancellationToken = default)
    {
        var (client, apiKey, maxBytes, timeoutSeconds) = ResolveRuntimeSettings();
        if (client == null || string.IsNullOrWhiteSpace(apiKey))
        {
            return new SpeechTranscriptionResult(
                Success: false,
                Text: string.Empty,
                ErrorCode: "AI_NOT_CONFIGURED",
                ErrorMessage: "Chưa cấu hình Gemini API Key để xử lý giọng nói.",
                StatusCode: StatusCodes.Status503ServiceUnavailable);
        }

        if (audioBytes == null || audioBytes.Length == 0)
        {
            return new SpeechTranscriptionResult(
                Success: false,
                Text: string.Empty,
                ErrorCode: "EMPTY_AUDIO",
                ErrorMessage: "Chưa có dữ liệu âm thanh để nhận diện.",
                StatusCode: StatusCodes.Status400BadRequest);
        }

        if (audioBytes.Length > maxBytes)
        {
            var maxMb = Math.Round(maxBytes / (1024.0 * 1024.0), 1);
            return new SpeechTranscriptionResult(
                Success: false,
                Text: string.Empty,
                ErrorCode: "AUDIO_TOO_LARGE",
                ErrorMessage: $"Đoạn ghi âm vượt quá giới hạn {maxMb} MB.",
                StatusCode: StatusCodes.Status413PayloadTooLarge);
        }

        var normalizedMime = NormalizeAudioMimeType(rawMimeType);
        if (normalizedMime == null)
        {
            return new SpeechTranscriptionResult(
                Success: false,
                Text: string.Empty,
                ErrorCode: "UNSUPPORTED_AUDIO_FORMAT",
                ErrorMessage: "Định dạng âm thanh không được hỗ trợ.",
                StatusCode: StatusCodes.Status400BadRequest);
        }

        var modelId = ResolveModelId();
        var prompt = BuildTranscriptionPrompt(bookContextTitle);
        var contents = new List<Content>
        {
            new()
            {
                Role = "user",
                Parts =
                [
                    new Part
                    {
                        InlineData = new Blob
                        {
                            Data = audioBytes,
                            MimeType = normalizedMime
                        }
                    },
                    new Part
                    {
                        Text = prompt
                    }
                ]
            }
        };

        var config = new GenerateContentConfig
        {
            Temperature = 0f,
            MaxOutputTokens = 1024
        };

        // Nhóm model *transcribe* chuyên biệt từ chối ThinkingConfig với lỗi 400.
        if (!modelId.Contains("transcribe", StringComparison.OrdinalIgnoreCase))
        {
            config.ThinkingConfig = new ThinkingConfig
            {
                ThinkingLevel = ThinkingLevel.Minimal
            };
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

        try
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return CreateClientCancelledResult(modelId);
            }

            var response = await client.Models.GenerateContentAsync(
                model: modelId,
                contents: contents,
                config: config,
                cancellationToken: timeoutCts.Token);

            var text = ExtractTranscriptText(response);
            if (string.IsNullOrWhiteSpace(text))
            {
                return new SpeechTranscriptionResult(
                    Success: false,
                    Text: string.Empty,
                    ErrorCode: "NO_SPEECH_DETECTED",
                    ErrorMessage: "Không nghe rõ nội dung giọng nói. Bạn vui lòng nói lại rõ hơn.",
                    StatusCode: StatusCodes.Status200OK);
            }

            return new SpeechTranscriptionResult(
                Success: true,
                Text: text,
                StatusCode: StatusCodes.Status200OK);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return CreateClientCancelledResult(modelId);
        }
        catch (OperationCanceledException)
        {
            _logger.LogWarning("Gemini STT timeout sau {Seconds}s với model {Model}.", timeoutSeconds, modelId);
            return new SpeechTranscriptionResult(
                Success: false,
                Text: string.Empty,
                ErrorCode: "STT_TIMEOUT",
                ErrorMessage: "Hệ thống chuyển giọng nói phản hồi quá chậm. Vui lòng thử thu âm ngắn lại hoặc thử lại sau.",
                StatusCode: StatusCodes.Status504GatewayTimeout);
        }
        catch (Exception ex)
        {
            return MapGeminiException(ex, modelId);
        }
    }

    private SpeechTranscriptionResult CreateClientCancelledResult(string modelId)
    {
        _logger.LogInformation("Người dùng đã hủy yêu cầu nhận diện giọng nói với model {Model}.", modelId);
        return new SpeechTranscriptionResult(
            Success: false,
            Text: string.Empty,
            ErrorCode: "CLIENT_CANCELLED",
            ErrorMessage: "Đã hủy nhận diện giọng nói.",
            StatusCode: 499);
    }

    private static string BuildTranscriptionPrompt(string? bookContextTitle)
    {
        var contextHint = string.IsNullOrWhiteSpace(bookContextTitle)
            ? string.Empty
            : $" Người đọc đang xem tài liệu \"{bookContextTitle.Trim()}\".";

        return "Chép lại chính xác nguyên văn nội dung lời nói trong đoạn âm thanh này bằng tiếng Việt, " +
               "giữ nguyên chữ số và các thuật ngữ tiếng Anh/chuyên ngành nếu có." +
               contextHint +
               " Nếu đoạn âm thanh chỉ có tiếng ồn hoặc im lặng thì trả về chuỗi rỗng. " +
               "Chỉ trả về phần văn bản đã nói, không thêm lời bình hay giải thích.";
    }

    private static string ExtractTranscriptText(GenerateContentResponse? response)
    {
        if (response == null)
        {
            return string.Empty;
        }

        var direct = response.Text;
        if (!string.IsNullOrWhiteSpace(direct))
        {
            return direct.Trim();
        }

        var parts = response.Candidates?
            .FirstOrDefault()?.Content?.Parts?
            .Where(p => !string.IsNullOrWhiteSpace(p.Text))
            .Select(p => p.Text!.Trim());

        return parts == null ? string.Empty : string.Join(" ", parts).Trim();
    }

    private SpeechTranscriptionResult MapGeminiException(Exception ex, string modelId)
    {
        _logger.LogError(ex, "Lỗi khi chuyển giọng nói sang văn bản bằng Gemini model {Model}.", modelId);
        var msg = ex.Message ?? string.Empty;

        if (msg.Contains("429") ||
            msg.Contains("RESOURCE_EXHAUSTED", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains("quota", StringComparison.OrdinalIgnoreCase))
        {
            return new SpeechTranscriptionResult(
                Success: false,
                Text: string.Empty,
                ErrorCode: "GEMINI_RATE_LIMIT",
                ErrorMessage: "API Gemini tạm thời đạt giới hạn lượt gọi (Free Tier). Vui lòng đợi vài giây rồi thử lại.",
                StatusCode: (int)HttpStatusCode.TooManyRequests);
        }

        if (msg.Contains("503") ||
            msg.Contains("Unavailable", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains("demand", StringComparison.OrdinalIgnoreCase))
        {
            return new SpeechTranscriptionResult(
                Success: false,
                Text: string.Empty,
                ErrorCode: "GEMINI_UNAVAILABLE",
                ErrorMessage: "Máy chủ Gemini hiện đang quá tải. Vui lòng thử lại sau giây lát.",
                StatusCode: StatusCodes.Status503ServiceUnavailable);
        }

        if (msg.Contains("400") || msg.Contains("INVALID_ARGUMENT", StringComparison.OrdinalIgnoreCase))
        {
            return new SpeechTranscriptionResult(
                Success: false,
                Text: string.Empty,
                ErrorCode: "INVALID_AUDIO_REQUEST",
                ErrorMessage: "Đoạn âm thanh không hợp lệ hoặc không thể giải mã.",
                StatusCode: StatusCodes.Status400BadRequest);
        }

        return new SpeechTranscriptionResult(
            Success: false,
            Text: string.Empty,
            ErrorCode: "STT_PROVIDER_ERROR",
            ErrorMessage: "Không thể chuyển giọng nói thành văn bản lúc này. Vui lòng thử lại sau.",
            StatusCode: StatusCodes.Status502BadGateway);
    }
}
