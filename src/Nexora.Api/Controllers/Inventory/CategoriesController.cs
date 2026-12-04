using Asp.Versioning;

using MediatR;

using Microsoft.AspNetCore.Mvc;

using Nexora.Api.Auth;
using Nexora.Api.Common;
using Nexora.Api.Contracts.Inventory;
using Nexora.Application.Common.Models;
using Nexora.Application.Inventory.Commands;
using Nexora.Application.Inventory.Queries;

using P = Nexora.Domain.Identity.Permissions;

namespace Nexora.Api.Controllers.Inventory;

[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/categories")]
[ProducesResponseType(typeof(ApiResponse), StatusCodes.Status401Unauthorized)]
[ProducesResponseType(typeof(ApiResponse), StatusCodes.Status403Forbidden)]
public sealed class CategoriesController(ISender sender) : ControllerBase
{
    [HttpGet]
    [HasPermission(P.Inventory.CategoryRead)]
    public async Task<IActionResult> List(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] string? search = null,
        [FromQuery] string? sort = null,
        [FromQuery] int? parentCategoryId = null,
        CancellationToken ct = default) =>
        Ok(await sender.Send(new ListCategoriesQuery(new PageQuery(page, pageSize, search, sort), parentCategoryId), ct));

    [HttpGet("{id:int}")]
    [HasPermission(P.Inventory.CategoryRead)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById(int id, CancellationToken ct) =>
        Ok(await sender.Send(new GetCategoryByIdQuery(id), ct));

    [HttpPost]
    [HasPermission(P.Inventory.CategoryManage)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Create(CategoryRequest request, CancellationToken ct)
    {
        var category = await sender.Send(new CreateCategoryCommand(request.Name, request.ParentCategoryId), ct);
        return CreatedAtAction(nameof(GetById), new { version = "1", id = category.Id }, category);
    }

    /// <summary>Full replace: rename and/or move under another parent. Moving a category under its own descendant is a 422.</summary>
    [HttpPut("{id:int}")]
    [HasPermission(P.Inventory.CategoryManage)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> Update(int id, CategoryRequest request, CancellationToken ct) =>
        Ok(await sender.Send(new UpdateCategoryCommand(id, request.Name, request.ParentCategoryId), ct));

    /// <summary>409 while the category still has children or products.</summary>
    [HttpDelete("{id:int}")]
    [HasPermission(P.Inventory.CategoryManage)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        await sender.Send(new DeleteCategoryCommand(id), ct);
        return NoContent();
    }
}