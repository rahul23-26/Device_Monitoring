using Microsoft.EntityFrameworkCore;

namespace EdgeAI.Application.Common;

public sealed record PagedResult<T>(IReadOnlyList<T> Items, int Page, int PageSize, long TotalCount)
{
    public int TotalPages => PageSize == 0 ? 0 : (int)Math.Ceiling(TotalCount / (double)PageSize);
}

/// <summary>Common list parameters. Sort is "field:asc|desc"; the service whitelists sortable fields.</summary>
public record PagingQuery
{
    public const int MaxPageSize = 200;
    private int _page = 1;
    private int _pageSize = 25;

    public int Page { get => _page; init => _page = Math.Max(1, value); }
    public int PageSize { get => _pageSize; init => _pageSize = Math.Clamp(value, 1, MaxPageSize); }
    public string? Sort { get; init; }
    public string? Search { get; init; }

    public (string Field, bool Descending)? ParseSort()
    {
        if (string.IsNullOrWhiteSpace(Sort))
        {
            return null;
        }

        var parts = Sort.Split(':', 2, StringSplitOptions.TrimEntries);
        var desc = parts.Length == 2 && parts[1].Equals("desc", StringComparison.OrdinalIgnoreCase);
        return (parts[0], desc);
    }
}

public static class QueryableExtensions
{
    public static async Task<PagedResult<T>> ToPagedResultAsync<T>(this IQueryable<T> query, PagingQuery paging, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(paging);
        var total = await query.LongCountAsync(ct);
        var items = await query.Skip((paging.Page - 1) * paging.PageSize).Take(paging.PageSize).ToListAsync(ct);
        return new PagedResult<T>(items, paging.Page, paging.PageSize, total);
    }

    /// <summary>Applies the whitelisted sort or the default ordering.</summary>
    public static IOrderedQueryable<T> ApplySort<T>(
        this IQueryable<T> query,
        PagingQuery paging,
        IReadOnlyDictionary<string, System.Linq.Expressions.Expression<Func<T, object>>> sortable,
        Func<IQueryable<T>, IOrderedQueryable<T>> defaultOrder)
    {
        ArgumentNullException.ThrowIfNull(paging);
        ArgumentNullException.ThrowIfNull(sortable);
        ArgumentNullException.ThrowIfNull(defaultOrder);
        var sort = paging.ParseSort();
        if (sort is null || !sortable.TryGetValue(sort.Value.Field, out var selector))
        {
            return defaultOrder(query);
        }

        return sort.Value.Descending ? query.OrderByDescending(selector) : query.OrderBy(selector);
    }
}
