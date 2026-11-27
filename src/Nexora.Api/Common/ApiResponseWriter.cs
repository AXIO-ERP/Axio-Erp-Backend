using System.Diagnostics;

namespace Nexora.Api.Common;

/// <summary>Writes the standard error envelope from code that runs outside MVC (authentication events, rate limiter).</summary>
public static class ApiResponseWriter
{
    public static Task WriteAsync(HttpContext http, int status, string code, string message)
    {
        http.Response.StatusCode = status;
        var error = new ApiError(code, message, null, Activity.Current?.Id ?? http.TraceIdentifier);
        return http.Response.WriteAsJsonAsync(ApiResponse.Fail(error));
    }
}
