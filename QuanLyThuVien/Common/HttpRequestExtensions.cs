namespace QuanLyThuVien.Common;

public static class HttpRequestExtensions
{
    public static bool IsAjaxOrJsonRequest(this HttpRequest request)
        => request.Headers.XRequestedWith == "XMLHttpRequest"
           || request.Headers.Accept.ToString().Contains("application/json", StringComparison.OrdinalIgnoreCase);
}
