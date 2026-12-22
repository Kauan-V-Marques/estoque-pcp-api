namespace EstoquePcp.Api.Domain;

/// <summary>Página de resultados com os totais para o cliente montar a navegação.</summary>
public sealed record PagedResult<T>(IReadOnlyList<T> Items, int Page, int PageSize, long TotalItems, int TotalPages)
{
    public static PagedResult<T> Create(IReadOnlyList<T> items, PageRequest page, long totalItems) =>
        new(items, page.Page, page.PageSize, totalItems, (int)Math.Ceiling(totalItems / (double)page.PageSize));
}

/// <summary>Parâmetros de paginação já validados (page a partir de 1, pageSize entre 1 e 200).</summary>
public readonly record struct PageRequest(int Page, int PageSize)
{
    public const int DefaultPageSize = 50;
    public const int MaxPageSize = 200;

    public int Offset => (Page - 1) * PageSize;

    public static PageRequest From(int? page, int? pageSize)
    {
        var request = new PageRequest(page ?? 1, pageSize ?? DefaultPageSize);
        new Validator()
            .Check(request.Page >= 1, "page", "Page must be 1 or greater.")
            .Check(request.PageSize is >= 1 and <= MaxPageSize, "pageSize", $"Page size must be between 1 and {MaxPageSize}.")
            .ThrowIfInvalid();
        return request;
    }
}

/// <summary>Período fechado [From, To] em dias, usado pelos relatórios.</summary>
public readonly record struct ReportPeriod(DateOnly From, DateOnly To)
{
    public const int DefaultDays = 30;
    public const int MaxDays = 366;

    public int Days => To.DayNumber - From.DayNumber + 1;

    /// <summary>Início do período (inclusive) para comparar com colunas DATETIME.</summary>
    public DateTime Start => From.ToDateTime(TimeOnly.MinValue);

    /// <summary>Fim do período (exclusivo): meia-noite do dia seguinte a <see cref="To"/>.</summary>
    public DateTime EndExclusive => To.AddDays(1).ToDateTime(TimeOnly.MinValue);

    /// <summary>Sem datas, usa os últimos 30 dias até hoje; com só uma das datas, completa a outra com 30 dias.</summary>
    public static ReportPeriod Resolve(DateOnly? from, DateOnly? to, DateOnly today)
    {
        var end = to ?? (from is null ? today : from.Value.AddDays(DefaultDays - 1));
        var start = from ?? end.AddDays(-(DefaultDays - 1));
        var period = new ReportPeriod(start, end);

        new Validator()
            .Check(start <= end, "from", "'from' must be on or before 'to'.")
            .Check(start > end || period.Days <= MaxDays, "to", $"The period can have at most {MaxDays} days.")
            .ThrowIfInvalid();
        return period;
    }
}
