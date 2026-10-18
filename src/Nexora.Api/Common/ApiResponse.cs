namespace Nexora.Api.Common;

public sealed record ApiResponse(bool Success, object? Data, ApiMeta? Meta, ApiError? Error)
{
    public static ApiResponse Ok(object? data, ApiMeta? meta = null) => new(true, data, meta, null);
    public static ApiResponse Fail(ApiError error) => new(false, null, null, error);
}

public sealed record ApiMeta(int Page, int PageSize, int TotalCount);

public sealed record ApiError(string Code, string Message, IReadOnlyList<ApiErrorDetail>? Details, string TraceId);

public sealed record ApiErrorDetail(string Field, string Message);

internal static class FieldNames
{
    /// <summary>"Lines[1].Quantity" → "lines[1].quantity" (matches the design's example, §14.4).</summary>
    public static string ToCamelPath(string path) =>
        string.Join('.', path.Split('.').Select(s => s.Length == 0 ? s : char.ToLowerInvariant(s[0]) + s[1..]));
}
