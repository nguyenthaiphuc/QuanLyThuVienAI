namespace QuanLyThuVien.Services.Ai;

public sealed record SpeechTranscriptionResult(
    bool Success,
    string Text,
    string? ErrorCode = null,
    string? ErrorMessage = null,
    int StatusCode = 200);

/// <summary>
/// Dịch vụ chuyển giọng nói thành văn bản (Speech-to-Text) sử dụng Gemini Multimodal API.
/// </summary>
public interface IGeminiSpeechService
{
    Task<SpeechTranscriptionResult> TranscribeAsync(
        byte[] audioBytes,
        string? rawMimeType,
        string? bookContextTitle = null,
        CancellationToken cancellationToken = default);
}
