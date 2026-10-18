using System.Diagnostics;

using Microsoft.AspNetCore.Mvc;

namespace Nexora.Api.Common;

public static class ApiResponseFactory
{
    public static IActionResult InvalidModelState(ActionContext context)
    {
        var details = context.ModelState
            .Where(kv => kv.Value?.Errors.Count > 0)
            .SelectMany(kv => kv.Value!.Errors.Select(e => new ApiErrorDetail(
                FieldNames.ToCamelPath(kv.Key),
                string.IsNullOrWhiteSpace(e.ErrorMessage) ? "The value is invalid." : e.ErrorMessage)))
            .ToList();

        var error = new ApiError("VALIDATION_ERROR", "One or more validation errors occurred.", details,
            Activity.Current?.Id ?? context.HttpContext.TraceIdentifier);

        return new BadRequestObjectResult(ApiResponse.Fail(error));
    }
}