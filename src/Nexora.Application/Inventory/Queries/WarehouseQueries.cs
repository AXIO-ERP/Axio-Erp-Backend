using FluentValidation;

using MediatR;

using Nexora.Application.Common.Exceptions;
using Nexora.Application.Common.Messaging;
using Nexora.Application.Common.Models;
using Nexora.Application.Common.Security;
using Nexora.Application.Inventory.Abstractions;
using Nexora.Application.Inventory.Warehouses;

using P = Nexora.Domain.Identity.Permissions;

namespace Nexora.Application.Inventory.Queries;

[RequiresPermission(P.Inventory.WarehouseRead)]
public sealed record GetWarehouseByIdQuery(Guid Id) : IQuery<WarehouseDto>;

public sealed class GetWarehouseByIdQueryHandler(IWarehouseQueries queries)
    : IRequestHandler<GetWarehouseByIdQuery, WarehouseDto>
{
    public async Task<WarehouseDto> Handle(GetWarehouseByIdQuery query, CancellationToken ct) =>
        await queries.GetByIdAsync(query.Id, ct) ?? throw new NotFoundException("Warehouse", query.Id);
}

[RequiresPermission(P.Inventory.WarehouseRead)]
public sealed record ListWarehousesQuery(PageQuery Page, bool? IsActive) : IQuery<PagedList<WarehouseDto>>;

public sealed class ListWarehousesQueryValidator : AbstractValidator<ListWarehousesQuery>
{
    public ListWarehousesQueryValidator()
    {
        RuleFor(x => x.Page.Search).MaximumLength(100);
        RuleFor(x => x.Page.Sort).Must(s => s is null or "name" or "-name" or "code" or "-code")
            .WithMessage("Sort must be one of: name, -name, code, -code.");   // whitelist: no column-name injection
    }
}

public sealed class ListWarehousesQueryHandler(IWarehouseQueries queries)
    : IRequestHandler<ListWarehousesQuery, PagedList<WarehouseDto>>
{
    public Task<PagedList<WarehouseDto>> Handle(ListWarehousesQuery query, CancellationToken ct) =>
        queries.ListAsync(query.Page, query.IsActive, ct);
}