using Xunit;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Iyu.Tests;

/// <summary>Reads the one shape a refusal has outside OData, OAuth and GraphQL: Problem Details with a <c>code</c>.</summary>
internal static class RefusalBody
{
    public static async Task<string?> CodeAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var body = JsonDocument.Parse(text);
        Assert.Equal((int)response.StatusCode, body.RootElement.GetProperty("status").GetInt32());
        return body.RootElement.GetProperty("code").GetString();
    }

    public static void Is(int status, string code, IResult result)
    {
        var refused = Assert.IsType<ProblemHttpResult>(result);
        Assert.Equal((status, code), (refused.StatusCode, refused.ProblemDetails.Extensions["code"]));
    }
}
