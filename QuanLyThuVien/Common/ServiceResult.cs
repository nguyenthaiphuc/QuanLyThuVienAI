namespace QuanLyThuVien.Common;

/// <summary>
/// Mẫu kết quả dịch vụ chuẩn (Result Pattern) giúp Controller phân nhánh sạch sẽ không cần generic try-catch.
/// </summary>
public class ServiceResult
{
    public bool Success { get; set; }
    public string? Message { get; set; }
    public string? ErrorMessage { get; set; }

    public static ServiceResult Ok(string? message = null) =>
        new() { Success = true, Message = message };

    public static ServiceResult Fail(string error) =>
        new() { Success = false, ErrorMessage = error };
}

public class ServiceResult<T> : ServiceResult
{
    public T? Data { get; set; }

    public static ServiceResult<T> Ok(T data, string? message = null) =>
        new() { Success = true, Data = data, Message = message };

    public new static ServiceResult<T> Fail(string error) =>
        new() { Success = false, ErrorMessage = error };
}
