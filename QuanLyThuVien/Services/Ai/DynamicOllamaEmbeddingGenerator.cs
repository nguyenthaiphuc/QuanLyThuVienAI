using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using OllamaSharp;
using QuanLyThuVien.Models.Options;

namespace QuanLyThuVien.Services.Ai;

/// <summary>
/// Wrapper IEmbeddingGenerator tự động nạp Endpoint và Embedding Model mới nhất từ OllamaOptions (IOptionsMonitor).
/// </summary>
public sealed class DynamicOllamaEmbeddingGenerator : IEmbeddingGenerator<string, Embedding<float>>
{
    private readonly IOptionsMonitor<OllamaOptions> _ollamaOptions;
    private readonly object _lock = new();
    private (string Endpoint, string ModelId, IEmbeddingGenerator<string, Embedding<float>> Inner)? _cached;

    public DynamicOllamaEmbeddingGenerator(IOptionsMonitor<OllamaOptions> ollamaOptions)
    {
        _ollamaOptions = ollamaOptions;
    }

    private IEmbeddingGenerator<string, Embedding<float>> ResolveGenerator()
    {
        var opts = _ollamaOptions.CurrentValue;
        var endpoint = string.IsNullOrWhiteSpace(opts.Endpoint) ? "http://127.0.0.1:11434" : opts.Endpoint.Trim().TrimEnd('/');
        var modelId = string.IsNullOrWhiteSpace(opts.EmbeddingModel) ? "bge-m3" : opts.EmbeddingModel.Trim();

        lock (_lock)
        {
            if (_cached.HasValue &&
                string.Equals(_cached.Value.Endpoint, endpoint, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(_cached.Value.ModelId, modelId, StringComparison.Ordinal))
            {
                return _cached.Value.Inner;
            }

            (_cached?.Inner as IDisposable)?.Dispose();
            IEmbeddingGenerator<string, Embedding<float>> generator = new OllamaApiClient(new Uri(endpoint), modelId);
            _cached = (endpoint, modelId, generator);
            return generator;
        }
    }

    public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(
        IEnumerable<string> values,
        EmbeddingGenerationOptions? options = null,
        CancellationToken cancellationToken = default)
        => ResolveGenerator().GenerateAsync(values, options, cancellationToken);

    public object? GetService(Type serviceType, object? serviceKey = null)
        => serviceType == typeof(DynamicOllamaEmbeddingGenerator) ? this : ResolveGenerator().GetService(serviceType, serviceKey);

    public void Dispose()
    {
        lock (_lock)
        {
            (_cached?.Inner as IDisposable)?.Dispose();
            _cached = null;
        }
    }
}
