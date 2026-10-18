using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

using Nexora.Application.Common.Models;

namespace Nexora.Api.Common;

public sealed class ApiResponseFilter : IAsyncResultFilter
{
    public Task OnResultExecutionAsync(ResultExecutingContext context, ResultExecutionDelegate next)
    {
        if (context.Result is ObjectResult { Value: not ApiResponse } result &&
            (result.StatusCode is null || result.StatusCode is >= 200 and < 300))
        {
            result.Value = result.Value is IPagedResult paged
                ? ApiResponse.Ok(paged.Items, new ApiMeta(paged.Page, paged.PageSize, paged.TotalCount))
                : ApiResponse.Ok(result.Value);
        }

        return next();
    }
}