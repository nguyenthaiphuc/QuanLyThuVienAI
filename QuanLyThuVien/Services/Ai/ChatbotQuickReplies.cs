using System.Text.Json.Serialization;

namespace QuanLyThuVien.Services.Ai;

public sealed record QuickReplyItem(
    [property: JsonPropertyName("label")] string Label,
    [property: JsonPropertyName("prompt")] string Prompt);

public sealed record QuickReplyGroup(
    [property: JsonPropertyName("group")] string Group,
    [property: JsonPropertyName("items")] IReadOnlyList<QuickReplyItem> Items);

/// <summary>
/// Nguồn dữ liệu duy nhất cho các câu hỏi gợi ý (Quick Replies) giữa API và Chatbot Widget.
/// </summary>
public static class ChatbotQuickReplies
{
    public static IReadOnlyList<QuickReplyGroup> Groups { get; } =
    [
        new("Khám phá sách",
        [
            new("Sách nổi bật trong thư viện", "Gợi ý cho tôi các cuốn sách đánh giá cao hoặc nổi bật trong thư viện hiện có."),
            new("Sách Công nghệ thông tin & Lập trình", "Thư viện có những cuốn sách hoặc giáo trình nào về Công nghệ thông tin và Lập trình?"),
            new("Sách mới phát hành", "Những cuốn sách nào mới được bổ sung gần đây?")
        ]),
        new("Quy định & Hướng dẫn",
        [
            new("Điều kiện tải tệp PDF về máy", "Ai được phép tải file PDF về máy và điều kiện tải theo từng cuốn sách là gì?"),
            new("Cách đọc sách trực tuyến", "Hướng dẫn tôi cách đọc sách trực tuyến trên thư viện."),
            new("Quy trình đề xuất sách mới", "Tôi muốn đề xuất một cuốn sách mới kèm file PDF cho thư viện thì làm thế nào?")
        ]),
        new("Tài khoản & Đang đọc",
        [
            new("Trang tôi đang đọc nói gì?", "Cho tôi biết tôi đang đọc cuốn sách nào, trang bao nhiêu và nội dung của trang đó là gì?"),
            new("Kiểm tra trạng thái tài khoản", "Kiểm tra thông tin tài khoản hiện tại của tôi (sách đang đọc, sách yêu thích).")
        ])
    ];
}
