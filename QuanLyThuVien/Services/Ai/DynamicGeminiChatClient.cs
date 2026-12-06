using Google.GenAI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using QuanLyThuVien.Models.Options;

namespace QuanLyThuVien.Services.Ai;

/// <summary>
/// Wrapper IChatClient tự động nạp nóng Gemini API Key và Chat Model mới nhất từ GeminiOptions (IOptionsMonitor)
/// mà không cần khởi động lại server.
/// </summary>
public sealed class DynamicGeminiChatClient : IChatClient
{
    private readonly IOptionsMonitor<GeminiOptions> _geminiOptions;
    private readonly object _lock = new();
    private (string ApiKey, string ModelId, IChatClient Inner)? _cached;

    public DynamicGeminiChatClient(IOptionsMonitor<GeminiOptions> geminiOptions)
    {
        _geminiOptions = geminiOptions;
    }

    private IChatClient ResolveClient()
    {
        var opts = _geminiOptions.CurrentValue;
        var apiKey = opts.ApiKey?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new InvalidOperationException("Chưa cấu hình Gemini API Key.");
        }

        var modelId = string.IsNullOrWhiteSpace(opts.ChatModel) ? "gemini-3.5-flash-lite" : opts.ChatModel.Trim();

        lock (_lock)
        {
            if (_cached.HasValue &&
                string.Equals(_cached.Value.ApiKey, apiKey, StringComparison.Ordinal) &&
                string.Equals(_cached.Value.ModelId, modelId, StringComparison.Ordinal))
            {
                return _cached.Value.Inner;
            }

            _cached?.Inner.Dispose();
            var rawClient = new Client(apiKey: apiKey);
            var chatClient = rawClient.AsIChatClient(modelId);
            _cached = (apiKey, modelId, chatClient);
            return chatClient;
        }
    }

    public Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
        => ResolveClient().GetResponseAsync(messages, options, cancellationToken);

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
        => ResolveClient().GetStreamingResponseAsync(messages, options, cancellationToken);

    public object? GetService(Type serviceType, object? serviceKey = null)
    {
        if (serviceType == typeof(DynamicGeminiChatClient))
        {
            return this;
        }

        try
        {
            return ResolveClient().GetService(serviceType, serviceKey);
        }
        catch
        {
            return null;
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _cached?.Inner.Dispose();
            _cached = null;
        }
    }
}
