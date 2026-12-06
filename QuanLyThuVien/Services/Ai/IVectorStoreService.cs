namespace QuanLyThuVien.Services.Ai;

/// <summary>
/// Trừu tượng hóa kho lưu trữ vector ngữ nghĩa cho metadata sách và nội dung PDF.
/// </summary>
public interface IVectorStoreService
{
    string BooksCollectionName { get; }
    string ChunksCollectionName { get; }
    ulong VectorDimensions { get; }
    bool IsConfigured { get; }

    Task EnsureCollectionsExistAsync(CancellationToken cancellationToken = default);

    Task UpsertBookMetadataAsync(
        int bookId,
        string title,
        string authors,
        string category,
        string description,
        string status,
        ReadOnlyMemory<float> vector,
        CancellationToken cancellationToken = default);

    Task UpsertDocumentChunksAsync(
        int bookId,
        string bookTitle,
        List<(ExtractedPdfChunk Chunk, ReadOnlyMemory<float> Vector)> chunkVectors,
        CancellationToken cancellationToken = default);

    Task<List<BookMetadataSearchResult>> SearchBooksMetadataAsync(
        ReadOnlyMemory<float> queryVector,
        int limit = 5,
        CancellationToken cancellationToken = default);

    Task<List<DocumentChunkSearchResult>> SearchDocumentChunksAsync(
        ReadOnlyMemory<float> queryVector,
        int? specificBookId = null,
        int limit = 6,
        CancellationToken cancellationToken = default);

    Task DeleteDocumentChunksByBookIdAsync(int bookId, CancellationToken cancellationToken = default);

    Task DeleteBookVectorsAsync(int bookId, CancellationToken cancellationToken = default);

    Task<List<DocumentChunkSearchResult>> GetChunksByPageAsync(
        int bookId,
        int pageNumber,
        CancellationToken cancellationToken = default);

    Task<List<DocumentChunkSearchResult>> GetChunksByPageRangeAsync(
        int bookId,
        int fromPage,
        int toPage,
        CancellationToken cancellationToken = default);

    Task<(int RemovedMetadataCount, int RemovedChunkBooksCount)> PruneStaleVectorsAsync(
        IReadOnlySet<int> validBookIds,
        CancellationToken cancellationToken = default);

    Task<(bool IsHealthy, long LatencyMs, ulong ChunksCount, ulong BooksCount, string? ErrorMessage)> CheckHealthAsync(
        CancellationToken cancellationToken = default);
}
