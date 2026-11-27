using FluentValidation;

using MediatR;

using Nexora.Application.Common.Messaging;
using Nexora.Application.Common.Models;
using Nexora.Application.Common.Security;

using P = Nexora.Domain.Identity.Permissions;

namespace Nexora.Application.Audit.Queries;

[RequiresPermission(P.Identity.AuditRead)]
public sealed record GetAuditLogsQuery(AuditLogFilter Filter, PageQuery Page) : IQuery<PagedList<AuditLogDto>>;

public sealed class GetAuditLogsQueryValidator : AbstractValidator<GetAuditLogsQuery>
{
    public GetAuditLogsQueryValidator()
    {
        RuleFor(x => x.Filter.EntityType).MaximumLength(100);
        RuleFor(x => x.Filter.EntityId).MaximumLength(100);
        RuleFor(x => x.Filter).Must(f => f.FromUtc is null || f.ToUtc is null || f.FromUtc <= f.ToUtc)
            .WithMessage("'from' must not be later than 'to'.");
    }
}

public sealed class GetAuditLogsQueryHandler(IAuditLogQueries queries) : IRequestHandler<GetAuditLogsQuery, PagedList<AuditLogDto>>
{
    public Task<PagedList<AuditLogDto>> Handle(GetAuditLogsQuery query, CancellationToken ct) =>
        queries.ListAsync(query.Filter, query.Page, ct);
}