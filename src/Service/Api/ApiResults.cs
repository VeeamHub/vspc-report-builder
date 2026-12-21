using Microsoft.AspNetCore.Http;

namespace ReportBuilder.Service.Api;

/// <summary>Response envelopes matching the VSPC REST API shape expected by the VSPC UI transport.</summary>
public static class ApiResults
{
    public static IResult Data<T>(T data) => Results.Json(new { data, meta = (object?)null, errors = (object?)null });

    public static IResult Error(int statusCode, string message) =>
        Results.Json(
            new { data = (object?)null, meta = (object?)null, errors = new[] { new { message, type = "error", code = statusCode } } },
            statusCode: statusCode);
}
