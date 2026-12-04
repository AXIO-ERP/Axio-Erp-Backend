using FluentValidation;

using MediatR;

using Nexora.Application.Common.Auditing;
using Nexora.Application.Common.Exceptions;
using Nexora.Application.Common.Interfaces;
using Nexora.Application.Common.Messaging;
using Nexora.Application.Common.Security;
using Nexora.Application.Inventory.Abstractions;
using Nexora.Domain.Inventory;

using P = Nexora.Domain.Identity.Permissions;

namespace Nexora.Application.Inventory.Commands;

// 🟧 Creating a batch or registering serials does not move stock, but it prepares the references a stock movement must carry
// (design 7.4). The catalogue has no permission for it, so it needs inventory.stock.adjust: the one that lets you put stock on a shelf.

// ─────────────────────────────────────────────── Batch ───────────────────────────────────────────────────
[RequiresPermission(P.Inventory.StockAdjust)]
[Auditable("Batch.Created")]
public sealed record CreateBatchCommand(Guid ProductId, string BatchNumber, DateOnly? ExpirationDate, DateOnly? ReceivedDate) : ICommand<BatchDto>;

public sealed class CreateBatchCommandValidator : AbstractValidator<CreateBatchCommand>
{
    public CreateBatchCommandValidator() =>
        RuleFor(x => x.BatchNumber).NotEmpty().MaximumLength(Batch.NumberMaxLength);
}

public sealed class CreateBatchCommandHandler(IProductRepository products, IBatchRepository batches, IInventoryUnitOfWork uow, TimeProvider clock)
    : IRequestHandler<CreateBatchCommand, BatchDto>
{
    public async Task<BatchDto> Handle(CreateBatchCommand command, CancellationToken ct)
    {
        var product = await products.GetByIdAsync(command.ProductId, ct) ?? throw new NotFoundException("Product", command.ProductId);
        product.EnsureTracksBatches();                                          // 422 PRODUCT_NOT_BATCH_TRACKED

        // Build first: the Domain normalises the number (trim, upper-case), and the duplicate check must compare THAT value.
        var received = command.ReceivedDate ?? DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var batch = Batch.Create(product.Id, command.BatchNumber, received, command.ExpirationDate);

        if (await batches.NumberExistsAsync(product.Id, batch.BatchNumber, ct))
            throw new ConflictException("BATCH_NUMBER_EXISTS", $"Batch '{batch.BatchNumber}' already exists for this product.");

        batches.Add(batch);
        await uow.SaveChangesAsync(ct);
        return BatchDto.From(batch);
    }
}

// ─────────────────────────────────────────────── Serial numbers (bulk) ───────────────────────────────────
[RequiresPermission(P.Inventory.StockAdjust)]
[Auditable("SerialNumbers.Registered")]
public sealed record RegisterSerialsCommand(Guid ProductId, IReadOnlyList<string> SerialValues) : ICommand<IReadOnlyList<SerialNumberDto>>;

public sealed class RegisterSerialsCommandValidator : AbstractValidator<RegisterSerialsCommand>
{
    public const int MaxPerRequest = 500;                                       // 🟧 keeps one request and one transaction a sensible size

    public RegisterSerialsCommandValidator()
    {
        RuleFor(x => x.SerialValues).NotEmpty().WithMessage("Give at least one serial number.");
        RuleFor(x => x.SerialValues.Count).LessThanOrEqualTo(MaxPerRequest).WithMessage($"At most {MaxPerRequest} serial numbers per request.");
    }
}

public sealed class RegisterSerialsCommandHandler(
    IProductRepository products, ISerialNumberRepository serials, IAuditScope audit,
    IInventoryUnitOfWork uow, ICurrentUserService currentUser)
    : IRequestHandler<RegisterSerialsCommand, IReadOnlyList<SerialNumberDto>>
{
    public async Task<IReadOnlyList<SerialNumberDto>> Handle(RegisterSerialsCommand command, CancellationToken ct)
    {
        var product = await products.GetByIdAsync(command.ProductId, ct) ?? throw new NotFoundException("Product", command.ProductId);
        product.EnsureTracksSerials();                                          // 422 PRODUCT_NOT_SERIAL_TRACKED

        // SerialNumber.Create trims and upper-cases, so uniqueness never depends on the database collation.
        var created = new List<SerialNumber>();
        var seen = new Dictionary<string, int>();
        for (var i = 0; i < command.SerialValues.Count; i++)
        {
            var serial = SerialNumber.Create(product.Id, command.SerialValues[i]);   // 422 if blank or too long
            if (seen.TryGetValue(serial.SerialValue, out var first))
                throw Failures.Field($"SerialValues[{i}]", $"'{serial.SerialValue}' is repeated (first at position {first}).");

            seen[serial.SerialValue] = i;
            created.Add(serial);
        }

        var taken = await serials.GetExistingValuesAsync(product.Id, created.Select(s => s.SerialValue).ToList(), ct);
        if (taken.Count > 0)
            throw new ConflictException("SERIAL_NUMBER_EXISTS", $"{taken.Count} serial number(s) are already registered for this product.",
                details: created.Select((s, i) => (s, i)).Where(x => taken.Contains(x.s.SerialValue))
                    .Select(x => new ErrorDetail($"serialValues[{x.i}]", $"'{x.s.SerialValue}' is already registered.")).ToList());

        serials.AddRange(created);

        // SerialNumber is not an audited entity (a bulk registration would flood the log with one row per unit), so ONE
        // explicit audit row describes the whole registration. It commits in the same transaction as the serials.
        audit.Record("Product", product.Id.ToString(), oldValues: null,
            newValues: new { Registered = created.Count, SerialValues = created.Select(s => s.SerialValue).ToList() },
            actorId: currentUser.UserId);

        await uow.SaveChangesAsync(ct);
        return created.Select(SerialNumberDto.From).ToList();
    }
}