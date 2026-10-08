using System.Collections;

namespace Nexora.Application.Common.Models;

public interface IPagedResult
{
    IEnumerable Items { get; }
    int Page { get; }
    int PageSize { get; }
    int TotalCount { get; }
}

public sealed record PagedList<T>(IReadOnlyList<T> Items, int Page, int PageSize, int TotalCount) : IPagedResult
{
    IEnumerable IPagedResult.Items => Items;
}

/// <summary>Paging/search/sort contract shared by every list endpoint (design §14.3).</summary>
public sealed record PageQuery(int Page = 1, int PageSize = 20, string? Search = null, string? Sort = null)
{
    public const int MaxPageSize = 100;                       // enforced server-side (§34)

    public int SafePage => Math.Max(Page, 1);
    public int SafePageSize => Math.Clamp(PageSize, 1, MaxPageSize);
    public int Skip => (SafePage - 1) * SafePageSize;
}
