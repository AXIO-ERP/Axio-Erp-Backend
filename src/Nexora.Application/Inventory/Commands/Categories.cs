using FluentValidation;

using MediatR;

using Nexora.Application.Common.Auditing;
using Nexora.Application.Common.Exceptions;
using Nexora.Application.Common.Messaging;
using Nexora.Application.Common.Security;
using Nexora.Application.Inventory.Abstractions;
using Nexora.Domain.Inventory;

using P = Nexora.Domain.Identity.Permissions;

namespace Nexora.Application.Inventory.Commands;

// Category is the one Week 3 write model that is NOT audited, and the reason is written on the command (architecture test:
// every [RequiresPermission] command is [Auditable] OR carries [NotAudited("why")]). Its key is a database-generated int, and
// auditing an int key needs a second save inside an explicit transaction, which the retrying SQL execution strategy refuses.
// Categories are a small lookup tree with no financial or authorization weight (design 24.2 audits those).
file static class Why
{
    public const string CategoryNotAudited =
        "Int identity key: its audit row needs the generated id, which needs an explicit transaction, which EnableRetryOnFailure forbids. Low-risk lookup data (design 24.2).";
}

// ─────────────────────────────────────────────── Create ──────────────────────────────────────────────────
[RequiresPermission(P.Inventory.CategoryManage)]
[NotAudited(Why.CategoryNotAudited)]
public sealed record CreateCategoryCommand(string Name, int? ParentCategoryId) : ICommand<CategoryDto>;

public sealed class CreateCategoryCommandValidator : AbstractValidator<CreateCategoryCommand>
{
    public CreateCategoryCommandValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(Category.NameMaxLength);
        RuleFor(x => x.ParentCategoryId).Must(id => id is null or > 0).WithMessage("Parent category id must be positive.");
    }
}

public sealed class CreateCategoryCommandHandler(ICategoryRepository categories, IInventoryUnitOfWork uow)
    : IRequestHandler<CreateCategoryCommand, CategoryDto>
{
    public async Task<CategoryDto> Handle(CreateCategoryCommand command, CancellationToken ct)
    {
        var name = command.Name.Trim();

        if (await categories.NameExistsAsync(name, null, ct))
            throw new ConflictException("CATEGORY_NAME_EXISTS", $"A category named '{name}' already exists.");

        if (command.ParentCategoryId is { } parent && !await categories.ExistsAsync(parent, ct))
            throw Failures.Field("ParentCategoryId", "Parent category does not exist.");

        var category = Category.Create(name, command.ParentCategoryId);
        categories.Add(category);

        await uow.SaveChangesAsync(ct);                 // the identity value is assigned here
        return CategoryDto.From(category);
    }
}

// ─────────────────────────────────────────────── Update (rename and/or move) ─────────────────────────────
[RequiresPermission(P.Inventory.CategoryManage)]
[NotAudited(Why.CategoryNotAudited)]
public sealed record UpdateCategoryCommand(int Id, string Name, int? ParentCategoryId) : ICommand<CategoryDto>;

public sealed class UpdateCategoryCommandValidator : AbstractValidator<UpdateCategoryCommand>
{
    public UpdateCategoryCommandValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(Category.NameMaxLength);
        RuleFor(x => x.ParentCategoryId).Must(id => id is null or > 0).WithMessage("Parent category id must be positive.");
    }
}

public sealed class UpdateCategoryCommandHandler(ICategoryRepository categories, IInventoryUnitOfWork uow)
    : IRequestHandler<UpdateCategoryCommand, CategoryDto>
{
    public async Task<CategoryDto> Handle(UpdateCategoryCommand command, CancellationToken ct)
    {
        var category = await categories.GetByIdAsync(command.Id, ct) ?? throw new NotFoundException("Category", command.Id);
        var name = command.Name.Trim();

        if (await categories.NameExistsAsync(name, command.Id, ct))
            throw new ConflictException("CATEGORY_NAME_EXISTS", $"A category named '{name}' already exists.");

        category.Rename(name);

        if (command.ParentCategoryId != category.ParentCategoryId)
        {
            if (command.ParentCategoryId is { } parent && !await categories.ExistsAsync(parent, ct))
                throw Failures.Field("ParentCategoryId", "Parent category does not exist.");

            // The Domain refuses a move that would make the category its own ancestor (422 CATEGORY_CYCLE).
            category.MoveTo(command.ParentCategoryId, await categories.GetParentMapAsync(ct));
        }

        await uow.SaveChangesAsync(ct);
        return CategoryDto.From(category);
    }
}

// ─────────────────────────────────────────────── Delete ──────────────────────────────────────────────────
[RequiresPermission(P.Inventory.CategoryManage)]
[NotAudited(Why.CategoryNotAudited)]
public sealed record DeleteCategoryCommand(int Id) : ICommand;

public sealed class DeleteCategoryCommandHandler(ICategoryRepository categories, IInventoryUnitOfWork uow)
    : IRequestHandler<DeleteCategoryCommand>
{
    public async Task Handle(DeleteCategoryCommand command, CancellationToken ct)
    {
        var category = await categories.GetByIdAsync(command.Id, ct) ?? throw new NotFoundException("Category", command.Id);

        // Friendly 409s. The foreign keys are still the real guard if a product or a child appears in between.
        if (await categories.HasChildrenAsync(command.Id, ct))
            throw new ConflictException("CATEGORY_HAS_CHILDREN", "Move or delete the sub-categories first.");

        if (await categories.HasProductsAsync(command.Id, ct))
            throw new ConflictException("CATEGORY_IN_USE", "Products still use this category.");

        categories.Remove(category);                    // Categories have no IsDeleted column in Schema v2: a real delete
        await uow.SaveChangesAsync(ct);
    }
}