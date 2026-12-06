using Microsoft.Extensions.Options;
using Qdrant.Client;
using Qdrant.Client.Grpc;
using QuanLyThuVien.Models.Options;

namespace QuanLyThuVien.Services.Ai;

public record BookMetadataSearchResult(
    int BookId,
    string Title,
    string Authors,
    string Category,
    string Description,
    string DetailUrl,
    float Score
);

public record DocumentChunkSearchResult(
    int BookId,
    string BookTitle,
    int PageNumber,
    int ChunkIndex,
    string Text,
    string ReadUrl,
    float Score,
    bool IsOcr = false
);

/// <summary>
/// Triển khai kho lưu trữ vector Qdrant Cloud thông qua Qdrant.Client gRPC,
/// hỗ trợ nạp nóng Endpoint/API Key từ QdrantOptions (IOptionsMonitor).
/// </summary>
public class QdrantService : IVectorStoreService
{
    private readonly QdrantOptions _staticOptions;
    private readonly IOptionsMonitor<QdrantOptions>? _optionsMonitor;
    private readonly ILogger<QdrantService> _logger;
    private readonly object _clientLock = new();

    private string _cachedEndpoint = string.Empty;
    private string _cachedApiKey = string.Empty;
    private QdrantClient? _cachedClient;

    private QdrantOptions CurrentOptions => _optionsMonitor?.CurrentValue ?? _staticOptions;

    public string BooksCollectionName
        => string.IsNullOrWhiteSpace(CurrentOptions.BooksCollectionName) ? "library_books_metadata_v2" : CurrentOptions.BooksCollectionName.Trim();

    public string ChunksCollectionName
        => string.IsNullOrWhiteSpace(CurrentOptions.ChunksCollectionName) ? "library_document_chunks_v2" : CurrentOptions.ChunksCollectionName.Trim();

    public ulong VectorDimensions
        => CurrentOptions.VectorDimensions > 0 ? CurrentOptions.VectorDimensions : 1024;

    public bool IsConfigured => ResolveClientState().IsConfigured;

    public QdrantService(
        IOptions<QdrantOptions> options,
        ILogger<QdrantService> logger,
        IOptionsMonitor<QdrantOptions>? optionsMonitor = null)
    {
        _staticOptions = options.Value;
        _logger = logger;
        _optionsMonitor = optionsMonitor;
    }

    private (QdrantClient? Client, bool IsConfigured, string BooksCol, string ChunksCol, ulong Dims, string? InitError) ResolveClientState()
    {
        var opts = CurrentOptions;
        var endpoint = opts.Endpoint?.Trim().TrimEnd('/') ?? string.Empty;
        var apiKey = opts.ApiKey?.Trim() ?? string.Empty;
        var booksCol = string.IsNullOrWhiteSpace(opts.BooksCollectionName) ? "library_books_metadata_v2" : opts.BooksCollectionName.Trim();
        var chunksCol = string.IsNullOrWhiteSpace(opts.ChunksCollectionName) ? "library_document_chunks_v2" : opts.ChunksCollectionName.Trim();
        var dims = opts.VectorDimensions > 0 ? opts.VectorDimensions : 1024;

        if (string.IsNullOrWhiteSpace(endpoint))
        {
            return (null, false, booksCol, chunksCol, dims, "Chưa cấu hình Qdrant Endpoint hoặc API Key.");
        }

        lock (_clientLock)
        {
            if (_cachedClient != null &&
                string.Equals(_cachedEndpoint, endpoint, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(_cachedApiKey, apiKey, StringComparison.Ordinal))
            {
                return (_cachedClient, true, booksCol, chunksCol, dims, null);
            }

            try
            {
                var uri = new Uri(endpoint);
                int port = (uri.Port != 80 && uri.Port != 443 && uri.Port > 0) ? uri.Port : 6334;
                var client = new QdrantClient(
                    host: uri.Host,
                    port: port,
                    https: uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase),
                    apiKey: string.IsNullOrWhiteSpace(apiKey) ? null : apiKey
                );

                _cachedEndpoint = endpoint;
                _cachedApiKey = apiKey;
                _cachedClient = client;
                _logger.LogInformation("Đã khởi tạo QdrantClient host: {Host}, port: {Port}", uri.Host, port);
                return (client, true, booksCol, chunksCol, dims, null);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Không thể khởi tạo kết nối Qdrant với endpoint: {Endpoint}", endpoint);
                return (null, false, booksCol, chunksCol, dims, ex.Message);
            }
        }
    }

    public async Task EnsureCollectionsExistAsync(CancellationToken cancellationToken = default)
    {
        var (client, configured, booksCol, chunksCol, dims, _) = ResolveClientState();
        if (client == null || !configured) return;

        var collections = await client.ListCollectionsAsync(cancellationToken);

        if (!collections.Contains(booksCol))
        {
            await client.CreateCollectionAsync(
                collectionName: booksCol,
                vectorsConfig: new VectorParams { Size = dims, Distance = Distance.Cosine },
                cancellationToken: cancellationToken
            );
            _logger.LogInformation("Đã khởi tạo Qdrant collection: {Name}", booksCol);
        }

        if (!collections.Contains(chunksCol))
        {
            await client.CreateCollectionAsync(
                collectionName: chunksCol,
                vectorsConfig: new VectorParams { Size = dims, Distance = Distance.Cosine },
                cancellationToken: cancellationToken
            );
            _logger.LogInformation("Đã khởi tạo Qdrant collection: {Name}", chunksCol);
        }

        await EnsurePayloadIndexesAsync(client, booksCol, chunksCol, cancellationToken);
    }

    private async Task EnsurePayloadIndexesAsync(QdrantClient client, string booksCol, string chunksCol, CancellationToken cancellationToken)
    {
        try
        {
            await client.CreatePayloadIndexAsync(booksCol, "status", PayloadSchemaType.Keyword, cancellationToken: cancellationToken);
            await client.CreatePayloadIndexAsync(booksCol, "book_id", PayloadSchemaType.Integer, cancellationToken: cancellationToken);
            await client.CreatePayloadIndexAsync(chunksCol, "book_id", PayloadSchemaType.Integer, cancellationToken: cancellationToken);
            await client.CreatePayloadIndexAsync(chunksCol, "page_number", PayloadSchemaType.Integer, cancellationToken: cancellationToken);
            _logger.LogInformation("Đã bảo đảm payload indexes cho Qdrant collections.");
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Kiểm tra/khởi tạo payload index Qdrant trả về cảnh báo không chặn.");
        }
    }

    public async Task UpsertBookMetadataAsync(
        int bookId,
        string title,
        string authors,
        string category,
        string description,
        string status,
        ReadOnlyMemory<float> vector,
        CancellationToken cancellationToken = default)
    {
        var (client, configured, booksCol, _, _, _) = ResolveClientState();
        if (client == null || !configured) return;

        var point = new PointStruct
        {
            Id = (ulong)bookId,
            Vectors = vector.ToArray(),
            Payload =
            {
                ["book_id"] = bookId,
                ["title"] = title,
                ["authors"] = authors,
                ["category"] = category,
                ["description"] = description,
                ["status"] = status,
                ["detail_url"] = $"/Books/Details/{bookId}"
            }
        };

        await client.UpsertAsync(booksCol, [point], cancellationToken: cancellationToken);
    }

    public async Task UpsertDocumentChunksAsync(
        int bookId,
        string bookTitle,
        List<(ExtractedPdfChunk Chunk, ReadOnlyMemory<float> Vector)> chunkVectors,
        CancellationToken cancellationToken = default)
    {
        var (client, configured, _, chunksCol, _, _) = ResolveClientState();
        if (client == null || !configured || chunkVectors.Count == 0) return;

        var points = chunkVectors.Select(item => new PointStruct
        {
            Id = new PointId { Uuid = Guid.NewGuid().ToString() },
            Vectors = item.Vector.ToArray(),
            Payload =
            {
                ["book_id"] = bookId,
                ["book_title"] = bookTitle,
                ["page_number"] = item.Chunk.PageNumber,
                ["chunk_index"] = item.Chunk.ChunkIndex,
                ["text"] = item.Chunk.Text,
                ["read_url"] = $"/Books/Read/{bookId}?page={item.Chunk.PageNumber}",
                ["is_ocr"] = item.Chunk.IsOcr
            }
        }).ToList();

        const int batchSize = 50;
        for (int i = 0; i < points.Count; i += batchSize)
        {
            var batch = points.Skip(i).Take(batchSize).ToList();
            await client.UpsertAsync(chunksCol, batch, cancellationToken: cancellationToken);
        }
    }

    public async Task<List<BookMetadataSearchResult>> SearchBooksMetadataAsync(
        ReadOnlyMemory<float> queryVector,
        int limit = 5,
        CancellationToken cancellationToken = default)
    {
        var (client, configured, booksCol, _, _, _) = ResolveClientState();
        if (client == null || !configured) return [];

        try
        {
            var filter = new Filter();
            filter.Must.Add(new Condition
            {
                Field = new FieldCondition
                {
                    Key = "status",
                    Match = new Match { Keyword = "PUBLISHED" }
                }
            });

            var searchResult = await client.SearchAsync(
                collectionName: booksCol,
                vector: queryVector.ToArray(),
                filter: filter,
                limit: (ulong)limit,
                cancellationToken: cancellationToken
            );

            var results = new List<BookMetadataSearchResult>(searchResult.Count);
            foreach (var hit in searchResult)
            {
                if (!TryGetInt(hit.Payload, "book_id", out var bookId)) continue;

                results.Add(new BookMetadataSearchResult(
                    BookId: bookId,
                    Title: GetString(hit.Payload, "title"),
                    Authors: GetString(hit.Payload, "authors"),
                    Category: GetString(hit.Payload, "category"),
                    Description: GetString(hit.Payload, "description"),
                    DetailUrl: GetString(hit.Payload, "detail_url", $"/Books/Details/{bookId}"),
                    Score: hit.Score
                ));
            }
            return results;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi tìm kiếm metadata sách trên Qdrant.");
            throw;
        }
    }

    public async Task<List<DocumentChunkSearchResult>> SearchDocumentChunksAsync(
        ReadOnlyMemory<float> queryVector,
        int? specificBookId = null,
        int limit = 6,
        CancellationToken cancellationToken = default)
    {
        var (client, configured, _, chunksCol, _, _) = ResolveClientState();
        if (client == null || !configured) return [];

        try
        {
            Filter? filter = specificBookId.HasValue ? BuildBookIdFilter(specificBookId.Value) : null;

            var searchResult = await client.SearchAsync(
                collectionName: chunksCol,
                vector: queryVector.ToArray(),
                filter: filter,
                limit: (ulong)limit,
                cancellationToken: cancellationToken
            );

            var results = new List<DocumentChunkSearchResult>(searchResult.Count);
            foreach (var hit in searchResult)
            {
                var mapped = MapChunkPayload(hit.Payload, hit.Score);
                if (mapped != null) results.Add(mapped);
            }
            return results;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi tìm kiếm nội dung PDF trên Qdrant.");
            throw;
        }
    }

    public async Task DeleteDocumentChunksByBookIdAsync(int bookId, CancellationToken cancellationToken = default)
    {
        var (client, configured, _, chunksCol, _, _) = ResolveClientState();
        if (client == null || !configured) return;

        try
        {
            var filter = BuildBookIdFilter(bookId);
            await client.DeleteAsync(
                collectionName: chunksCol,
                filter: filter,
                cancellationToken: cancellationToken
            );
            _logger.LogInformation("Đã xóa toàn bộ document chunks của sách ID {BookId} trên Qdrant.", bookId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi khi xóa document chunks của sách ID {BookId} trên Qdrant.", bookId);
            throw;
        }
    }

    public async Task DeleteBookVectorsAsync(int bookId, CancellationToken cancellationToken = default)
    {
        var (client, configured, booksCol, _, _, _) = ResolveClientState();
        if (client == null || !configured) return;

        try
        {
            await client.DeleteAsync(
                collectionName: booksCol,
                id: (ulong)bookId,
                cancellationToken: cancellationToken
            );

            await DeleteDocumentChunksByBookIdAsync(bookId, cancellationToken);
            _logger.LogInformation("Đã dọn sạch vector metadata và chunks của sách ID {BookId} trên Qdrant.", bookId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi khi xóa vector của sách ID {BookId} trên Qdrant.", bookId);
            throw;
        }
    }

    public Task<List<DocumentChunkSearchResult>> GetChunksByPageAsync(
        int bookId,
        int pageNumber,
        CancellationToken cancellationToken = default)
        => GetChunksByPageRangeAsync(bookId, pageNumber, pageNumber, cancellationToken);

    public async Task<List<DocumentChunkSearchResult>> GetChunksByPageRangeAsync(
        int bookId,
        int fromPage,
        int toPage,
        CancellationToken cancellationToken = default)
    {
        var (client, configured, _, chunksCol, _, _) = ResolveClientState();
        if (client == null || !configured || fromPage <= 0 || toPage < fromPage) return [];

        try
        {
            var filter = BuildBookIdFilter(bookId);
            if (fromPage == toPage)
            {
                filter.Must.Add(new Condition
                {
                    Field = new FieldCondition { Key = "page_number", Match = new Match { Integer = fromPage } }
                });
            }
            else
            {
                filter.Must.Add(new Condition
                {
                    Field = new FieldCondition
                    {
                        Key = "page_number",
                        Range = new Qdrant.Client.Grpc.Range { Gte = fromPage, Lte = toPage }
                    }
                });
            }

            var pageCount = Math.Max(1, toPage - fromPage + 1);
            var limit = (uint)Math.Clamp(pageCount * 8, 10, 50);

            var scrollResult = await client.ScrollAsync(
                collectionName: chunksCol,
                filter: filter,
                limit: limit,
                cancellationToken: cancellationToken
            );

            var results = new List<DocumentChunkSearchResult>(scrollResult.Result.Count);
            foreach (var hit in scrollResult.Result)
            {
                var mapped = MapChunkPayload(hit.Payload, 1.0f);
                if (mapped != null) results.Add(mapped);
            }

            return results
                .OrderBy(c => c.PageNumber)
                .ThenBy(c => c.ChunkIndex)
                .ToList();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi khi lấy nội dung trang {From}-{To} của sách ID {BookId} từ Qdrant.", fromPage, toPage, bookId);
            throw;
        }
    }

    public async Task<(int RemovedMetadataCount, int RemovedChunkBooksCount)> PruneStaleVectorsAsync(
        IReadOnlySet<int> validBookIds,
        CancellationToken cancellationToken = default)
    {
        var (client, configured, booksCol, chunksCol, _, _) = ResolveClientState();
        if (client == null || !configured) return (0, 0);

        int removedMetadataCount = 0;
        var staleChunkBookIds = new HashSet<int>();

        try
        {
            var existingCollections = await client.ListCollectionsAsync(cancellationToken);

            if (existingCollections.Contains(booksCol))
            {
                var stalePointIds = new List<PointId>();
                PointId? nextOffset = null;

                do
                {
                    var page = await client.ScrollAsync(
                        collectionName: booksCol,
                        limit: 200,
                        offset: nextOffset,
                        payloadSelector: true,
                        vectorsSelector: false,
                        cancellationToken: cancellationToken
                    );

                    foreach (var point in page.Result)
                    {
                        int? bookId = TryGetInt(point.Payload, "book_id", out var parsedId)
                            ? parsedId
                            : (point.Id.HasNum ? (int)point.Id.Num : null);

                        if (!bookId.HasValue || !validBookIds.Contains(bookId.Value))
                        {
                            stalePointIds.Add(point.Id);
                        }
                    }

                    nextOffset = page.NextPageOffset;
                }
                while (nextOffset != null);

                const int deleteBatchSize = 100;
                for (int i = 0; i < stalePointIds.Count; i += deleteBatchSize)
                {
                    var batch = stalePointIds.Skip(i).Take(deleteBatchSize).ToList();
                    await client.DeleteAsync(booksCol, batch, cancellationToken: cancellationToken);
                }
                removedMetadataCount = stalePointIds.Count;
            }

            if (existingCollections.Contains(chunksCol))
            {
                PointId? nextOffset = null;
                do
                {
                    var page = await client.ScrollAsync(
                        collectionName: chunksCol,
                        limit: 250,
                        offset: nextOffset,
                        payloadSelector: true,
                        vectorsSelector: false,
                        cancellationToken: cancellationToken
                    );

                    foreach (var point in page.Result)
                    {
                        if (TryGetInt(point.Payload, "book_id", out var bookId) && !validBookIds.Contains(bookId))
                        {
                            staleChunkBookIds.Add(bookId);
                        }
                    }

                    nextOffset = page.NextPageOffset;
                }
                while (nextOffset != null);

                foreach (var staleBookId in staleChunkBookIds)
                {
                    await DeleteDocumentChunksByBookIdAsync(staleBookId, cancellationToken);
                }
            }

            if (removedMetadataCount > 0 || staleChunkBookIds.Count > 0)
            {
                _logger.LogInformation(
                    "Đã dọn dẹp dữ liệu Qdrant mồ côi: {MetaCount} book metadata, {ChunkBookCount} đầu sách trong chunks.",
                    removedMetadataCount, staleChunkBookIds.Count);
            }

            return (removedMetadataCount, staleChunkBookIds.Count);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi khi đối soát và dọn dẹp vector mồ côi trên Qdrant.");
            throw;
        }
    }

    public async Task<(bool IsHealthy, long LatencyMs, ulong ChunksCount, ulong BooksCount, string? ErrorMessage)> CheckHealthAsync(
        CancellationToken cancellationToken = default)
    {
        var (client, configured, booksCol, chunksCol, _, initError) = ResolveClientState();
        if (client == null || !configured)
        {
            return (false, 0, 0, 0, initError ?? "Chưa cấu hình Qdrant Endpoint hoặc API Key.");
        }

        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var collections = await client.ListCollectionsAsync(cancellationToken);
            ulong chunksCount = 0;
            ulong booksCount = 0;

            if (collections.Contains(chunksCol))
            {
                var info = await client.GetCollectionInfoAsync(chunksCol, cancellationToken);
                chunksCount = info.PointsCount;
            }

            if (collections.Contains(booksCol))
            {
                var info = await client.GetCollectionInfoAsync(booksCol, cancellationToken);
                booksCount = info.PointsCount;
            }

            sw.Stop();
            return (true, sw.ElapsedMilliseconds, chunksCount, booksCount, null);
        }
        catch (Exception ex)
        {
            sw.Stop();
            _logger.LogWarning(ex, "Lỗi kiểm tra sức khỏe Qdrant Cloud.");
            return (false, sw.ElapsedMilliseconds, 0, 0, ex.Message);
        }
    }

    private static DocumentChunkSearchResult? MapChunkPayload(IDictionary<string, Value> payload, float score)
    {
        if (!TryGetInt(payload, "book_id", out var bookId)) return null;
        var pageNumber = TryGetInt(payload, "page_number", out var p) ? p : 1;
        var chunkIndex = TryGetInt(payload, "chunk_index", out var c) ? c : 0;

        return new DocumentChunkSearchResult(
            BookId: bookId,
            BookTitle: GetString(payload, "book_title"),
            PageNumber: pageNumber,
            ChunkIndex: chunkIndex,
            Text: GetString(payload, "text"),
            ReadUrl: GetString(payload, "read_url", $"/Books/Read/{bookId}?page={pageNumber}"),
            Score: score,
            IsOcr: GetBool(payload, "is_ocr")
        );
    }

    private static Filter BuildBookIdFilter(int bookId)
    {
        var filter = new Filter();
        filter.Must.Add(new Condition
        {
            Field = new FieldCondition
            {
                Key = "book_id",
                Match = new Match { Integer = bookId }
            }
        });
        return filter;
    }

    private static bool TryGetInt(IDictionary<string, Value> payload, string key, out int result)
    {
        if (payload.TryGetValue(key, out var val) && val.KindCase == Value.KindOneofCase.IntegerValue)
        {
            result = (int)val.IntegerValue;
            return true;
        }
        result = 0;
        return false;
    }

    private static string GetString(IDictionary<string, Value> payload, string key, string fallback = "")
    {
        return payload.TryGetValue(key, out var val) && val.KindCase == Value.KindOneofCase.StringValue
            ? val.StringValue
            : fallback;
    }

    private static bool GetBool(IDictionary<string, Value> payload, string key)
    {
        return payload.TryGetValue(key, out var val) && val.KindCase == Value.KindOneofCase.BoolValue && val.BoolValue;
    }
}
