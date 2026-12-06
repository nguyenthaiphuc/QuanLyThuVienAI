namespace QuanLyThuVien.Models.Options;

/// <summary>
/// Cấu hình kết nối và tên collection trên Qdrant Cloud.
/// </summary>
public class QdrantOptions
{
    public const string SectionName = "Qdrant";

    public string Endpoint { get; set; } = string.Empty;

    /// <summary>
    /// Khóa Qdrant API được nạp qua ASP.NET Core Configuration (appsettings.Development.json, User Secrets hoặc biến môi trường).
    /// </summary>
    public string ApiKey { get; set; } = string.Empty;
    public string BooksCollectionName { get; set; } = "library_books_metadata_v2";
    public string ChunksCollectionName { get; set; } = "library_document_chunks_v2";
    public ulong VectorDimensions { get; set; } = 1024;
}
