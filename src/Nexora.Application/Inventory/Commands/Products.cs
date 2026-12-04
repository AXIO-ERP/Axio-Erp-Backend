using FluentValidation;

using MediatR;

using Nexora.Application.Common.Auditing;
using Nexora.Application.Common.Exceptions;
using Nexora.Application.Common.Interfaces;
using Nexora.Application.Common.Messaging;
using Nexora.Application.Common.Security;
using Nexora.Application.Inventory.Abstractions;
using Nexora.Domain.Common;
using Nexora.Domain.Inventory;

using P = Nexora.Domain.Identity.Permissions;

namespace Nexora.Application.Inventory.Commands;

// ─────────────────────────────────────────────── Create ──────────────────────────────────────────────────
[RequiresPermission(P.Inventory.ProductCreate)]
[Auditable("Product.Created")]
public sealed record CreateProductCommand(
    string Sku, string Name, int CategoryId, string? Barcode,
    decimal UnitPrice, decimal UnitCost, int MinStockLevel,
    bool TracksBatches, bool TracksSerials) : ICommand<ProductDto>;

public sealed class CreateProductCommandValidator : AbstractValidator<CreateProductCommand>
{
    public CreateProductCommandValidator()
    {
        RuleFor(x => x.Sku).NotEmpty().MaximumLength(Sku.MaxLength)
            .Matches(@"^[A-Za-z0-9\-_.]+$").WithMessage("SKU may contain only letters, digits, hyphens, underscores and dots.");
        RuleFor(x => x.Name).NotEmpty().MaximumLength(Product.NameMaxLength);
        RuleFor(x => x.CategoryId).GreaterThan(0);
        RuleFor(x => x.Barcode).MaximumLength(Barcode.MaxLength);
        RuleFor(x => x.UnitPrice).GreaterThanOrEqualTo(0m);
        RuleFor(x => x.UnitCost).GreaterThanOrEqualTo(0m);
        RuleFor(x => x.MinStockLevel).GreaterThanOrEqualTo(0);
    }
}

public sealed class CreateProductCommandHandler(
    IProductRepository products, ICategoryRepository categories, IInventoryUnitOfWork uow,
    ICurrentUserService currentUser, TimeProvider clock)
    : IRequestHandler<CreateProductCommand, ProductDto>
{
    public async Task<ProductDto> Handle(CreateProductCommand command, CancellationToken ct)
    {
        var sku = Sku.Create(command.Sku);
        var barcode = Barcode.CreateOptional(command.Barcode);

        // Friendly pre-checks. The filtered unique indexes (IsDeleted = 0) remain the guard against two simultaneous requests.
        if (await products.SkuExistsAsync(sku, ct))
            throw new ConflictException("PRODUCT_SKU_EXISTS", $"SKU '{sku}' is already in use.");

        if (barcode is not null && await products.BarcodeExistsAsync(barcode, null, ct))
            throw new ConflictException("PRODUCT_BARCODE_EXISTS", $"Barcode '{barcode}' is already in use.");

        if (!await categories.ExistsAsync(command.CategoryId, ct))
            throw Failures.Field("CategoryId", "Category does not exist.");

        var product = Product.Create(
            sku, command.Name, command.CategoryId, barcode,
            Money.Create(command.UnitPrice), Money.Create(command.UnitCost), command.MinStockLevel,
            command.TracksBatches, command.TracksSerials,
            clock.GetUtcNow().UtcDateTime, currentUser.UserId);

        products.Add(product);
        await uow.SaveChangesAsync(ct);                  // the Product row and its audit row commit together

        return ProductDto.From(product);
    }
}

// ─────────────────────────────────────────────── Update (PUT: full replace of the editable fields) ───────
// The SKU and the two tracking flags are not in this command on purpose: they are fixed at creation (🟧).
[RequiresPermission(P.Inventory.ProductUpdate)]
[Auditable("Product.Updated")]
public sealed record UpdateProductCommand(
    Guid Id, string Name, int CategoryId, string? Barcode,
    decimal UnitPrice, decimal UnitCost, int MinStockLevel) : ICommand<ProductDto>;

public sealed class UpdateProductCommandValidator : AbstractValidator<UpdateProductCommand>
{
    public UpdateProductCommandValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(Product.NameMaxLength);
        RuleFor(x => x.CategoryId).GreaterThan(0);
        RuleFor(x => x.Barcode).MaximumLength(Barcode.MaxLength);
        RuleFor(x => x.UnitPrice).GreaterThanOrEqualTo(0m);
        RuleFor(x => x.UnitCost).GreaterThanOrEqualTo(0m);
        RuleFor(x => x.MinStockLevel).GreaterThanOrEqualTo(0);
    }
}

public sealed class UpdateProductCommandHandler(
    IProductRepository products, ICategoryRepository categories, IInventoryUnitOfWork uow,
    ICurrentUserService currentUser, TimeProvider clock)
    : IRequestHandler<UpdateProductCommand, ProductDto>
{
    public async Task<ProductDto> Handle(UpdateProductCommand command, CancellationToken ct)
    {
        var product = await products.GetByIdAsync(command.Id, ct) ?? throw new NotFoundException("Product", command.Id);

        var barcode = Barcode.CreateOptional(command.Barcode);
        if (barcode is not null && await products.BarcodeExistsAsync(barcode, product.Id, ct))
            throw new ConflictException("PRODUCT_BARCODE_EXISTS", $"Barcode '{barcode}' is already in use.");

        if (command.CategoryId != product.CategoryId && !await categories.ExistsAsync(command.CategoryId, ct))
            throw Failures.Field("CategoryId", "Category does not exist.");

        var now = clock.GetUtcNow().UtcDateTime;
        product.UpdateDetails(command.Name, command.CategoryId, barcode, command.MinStockLevel, now, currentUser.UserId);
        product.ChangePricing(Money.Create(command.UnitPrice), Money.Create(command.UnitCost), now, currentUser.UserId);

        await uow.SaveChangesAsync(ct);
        return ProductDto.From(product);
    }
}

// ─────────────────────────────────────────────── Deactivate / Activate ───────────────────────────────────
[RequiresPermission(P.Inventory.ProductUpdate)]
[Auditable("Product.Deactivated")]
public sealed record DeactivateProductCommand(Guid Id) : ICommand<ProductDto>;

public sealed class DeactivateProductCommandHandler(IProductRepository products, IInventoryUnitOfWork uow, ICurrentUserService currentUser, TimeProvider clock)
    : IRequestHandler<DeactivateProductCommand, ProductDto>
{
    public async Task<ProductDto> Handle(DeactivateProductCommand command, CancellationToken ct)
    {
        var product = await products.GetByIdAsync(command.Id, ct) ?? throw new NotFoundException("Product", command.Id);
        product.Deactivate(clock.GetUtcNow().UtcDateTime, currentUser.UserId);

        await uow.SaveChangesAsync(ct);
        return ProductDto.From(product);
    }
}

[RequiresPermission(P.Inventory.ProductUpdate)]
[Auditable("Product.Activated")]
public sealed record ActivateProductCommand(Guid Id) : ICommand<ProductDto>;

public sealed class ActivateProductCommandHandler(IProductRepository products, IInventoryUnitOfWork uow, ICurrentUserService currentUser, TimeProvider clock)
    : IRequestHandler<ActivateProductCommand, ProductDto>
{
    public async Task<ProductDto> Handle(ActivateProductCommand command, CancellationToken ct)
    {
        var product = await products.GetByIdAsync(command.Id, ct) ?? throw new NotFoundException("Product", command.Id);
        product.Activate(clock.GetUtcNow().UtcDateTime, currentUser.UserId);

        await uow.SaveChangesAsync(ct);
        return ProductDto.From(product);
    }
}

// ─────────────────────────────────────────────── Delete (soft) ───────────────────────────────────────────
// 🟧 The catalogue has no "delete" permission, so deleting needs inventory.product.update, the same one that discontinues a product.
[RequiresPermission(P.Inventory.ProductUpdate)]
[Auditable("Product.Deleted")]
public sealed record DeleteProductCommand(Guid Id) : ICommand;

public sealed class DeleteProductCommandHandler(
    IProductRepository products, IStockItemRepository stock, IInventoryUnitOfWork uow, ICurrentUserService currentUser, TimeProvider clock)
    : IRequestHandler<DeleteProductCommand>
{
    public async Task Handle(DeleteProductCommand command, CancellationToken ct)
    {
        var product = await products.GetByIdAsync(command.Id, ct) ?? throw new NotFoundException("Product", command.Id);

        // The aggregate cannot see StockItems, so the handler asks (the same split as Warehouse.Deactivate in Week 1).
        if (await stock.ProductHasStockAsync(product.Id, ct))
            throw new ConflictException("PRODUCT_HAS_STOCK", "The product still has stock on hand. Adjust it to zero first.");

        product.MarkDeleted(clock.GetUtcNow().UtcDateTime, currentUser.UserId);   // IsDeleted = 1: the SKU and barcode become reusable
        await uow.SaveChangesAsync(ct);
    }
}