namespace QuanLyThuVien.Models;

public static class BookStatus
{
    public const string Draft = "DRAFT";
    public const string Published = "PUBLISHED";
    public const string Hidden = "HIDDEN";

    public static readonly string[] All = [Draft, Published, Hidden];
}

public static class RequestStatus
{
    public const string Pending = "PENDING";
    public const string Approved = "APPROVED";
    public const string Rejected = "REJECTED";

    public static readonly string[] All = [Pending, Approved, Rejected];
}
