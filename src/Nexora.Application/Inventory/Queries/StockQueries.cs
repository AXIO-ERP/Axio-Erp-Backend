using FluentValidation;

using MediatR;

using Nexora.Application.Common.Exceptions;
using Nexora.Application.Common.Messaging;
using Nexora.Application.Common.Models;
using Nexora.Application.Common.Security;
using Nexora.Application.Inventory.Abstractions;
using Nexora.Domain.Inventory;

using P = Nexora.Domain.Identity.Permissions;

namespace Nexora.Application.Inventory.Queries;

file static class StockSorts
{
    public static readonly string[] Levels = ["sku", "-sku", "onHand", "-onHand", "sellable", "-sellable"];
    public static readonly string[] Movements = ["occurredAt", "-occurredAt"];

    public static bool Allows(string[] allowed, string? sort) => sort is null || allowed.Contains(sort);
    public static string Message(string[] allowed) => $"Sort must be one of: {string.Join(", ", allowed)}.";
}

// ─────────────────────────────────────────────── Stock levels (design 7.2: on hand, reserved, sellable) ──
[RequiresPermission(P.Inventory.StockRead)]
public sealed record GetStockLevelsQuery(PageQuery Page, Guid? ProductId, Guid? WarehouseId) : IQuery<PagedList<StockLevelDto>>;

public sealed class GetStockLevelsQueryValidator : AbstractValidator<GetStockLevelsQuery>
{
    public GetStockLevelsQueryValidator()
    {
        RuleFor(x => x.Page.Search).MaximumLength(100);
        RuleFor(x => x.Page.Sort).Must(s => StockSorts.Allows(StockSorts.Levels, s)).WithMessage(StockSorts.Message(StockSorts.Levels));
    }
}

public sealed class GetStockLevelsQueryHandler(IStockQueries queries) : IRequestHandler<GetStockLevelsQuery, PagedList<StockLevelDto>>
{
    public Task<PagedList<StockLevelDto>> Handle(GetStockLevelsQuery query, CancellationToken ct) =>
        queries.GetLevelsAsync(query.Page, new StockLevelFilter(query.ProductId, query.WarehouseId), ct);
}

// ─────────────────────────────────────────────── Low stock ───────────────────────────────────────────────
// 🟧 A read model today. The design's LowStockDetected EVENT (22.1) comes from a scheduled evaluator in Week 9, not from here.
[RequiresPermission(P.Inventory.StockRead)]
public sealed record GetLowStockQuery(PageQuery Page, Guid? WarehouseId) : IQuery<PagedList<LowStockDto>>;

public sealed class GetLowStockQueryHandler(IStockQueries queries) : IRequestHandler<GetLowStockQuery, PagedList<LowStockDto>>
{
    public Task<PagedList<LowStockDto>> Handle(GetLowStockQuery query, CancellationToken ct) =>
        queries.GetLowStockAsync(query.Page, query.WarehouseId, ct);
}

// ─────────────────────────────────────────────── Movements (the ledger) ──────────────────────────────────
[RequiresPermission(P.Inventory.MovementRead)]
public sealed record ListMovementsQuery(
    PageQuery Page, Guid? ProductId, Guid? WarehouseId, MovementType? Type,
    DateTime? FromUtc, DateTime? ToUtc, string? ReferenceType, Guid? ReferenceId) : IQuery<PagedList<MovementDto>>;

public sealed class ListMovementsQueryValidator : AbstractValidator<ListMovementsQuery>
{
    public ListMovementsQueryValidator()
    {
        RuleFor(x => x.Page.Sort).Must(s => StockSorts.Allows(StockSorts.Movements, s)).WithMessage(StockSorts.Message(StockSorts.Movements));
        RuleFor(x => x.ReferenceType).MaximumLength(50);
        RuleFor(x => x).Must(x => x.FromUtc is null || x.ToUtc is null || x.FromUtc <= x.ToUtc)
            .WithMessage("'from' must not be later than 'to'.");
    }
}

public sealed class ListMovementsQueryHandler(IStockQueries queries) : IRequestHandler<ListMovementsQuery, PagedList<MovementDto>>
{
    public Task<PagedList<MovementDto>> Handle(ListMovementsQuery query, CancellationToken ct) =>
        queries.GetMovementsAsync(query.Page,
            new MovementFilter(query.ProductId, query.WarehouseId, query.Type, query.FromUtc, query.ToUtc, query.ReferenceType, query.ReferenceId), ct);
}

// ─────────────────────────────────────────────── The two documents ───────────────────────────────────────
[RequiresPermission(P.Inventory.StockRead)]
public sealed record GetAdjustmentQuery(Guid Id) : IQuery<StockAdjustmentDto>;

public sealed class GetAdjustmentQueryHandler(IStockQueries queries) : IRequestHandler<GetAdjustmentQuery, StockAdjustmentDto>
{
    public async Task<StockAdjustmentDto> Handle(GetAdjustmentQuery query, CancellationToken ct) =>
        await queries.GetAdjustmentAsync(query.Id, ct) ?? throw new NotFoundException("Stock adjustment", query.Id);
}

[RequiresPermission(P.Inventory.StockRead)]
public sealed record GetTransferQuery(Guid Id) : IQuery<StockTransferDto>;

public sealed class GetTransferQueryHandler(IStockQueries queries) : IRequestHandler<GetTransferQuery, StockTransferDto>
{
    public async Task<StockTransferDto> Handle(GetTransferQuery query, CancellationToken ct) =>
        await queries.GetTransferAsync(query.Id, ct) ?? throw new NotFoundException("Stock transfer", query.Id);
}