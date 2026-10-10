using System.Text.Json;
using Dictatia.Api.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Dictatia.UnitTests;

public sealed class InfrastructureContractTests
{
    [Fact]
    public async Task ProblemDetailsResponse_omits_internal_detail_and_writes_rfc_media_type()
    {
        var context = new DefaultHttpContext();
        context.TraceIdentifier = "unit-correlation";
        await using var body = new MemoryStream();
        context.Response.Body = body;

        await ProblemDetailsResponse.WriteAsync(context, StatusCodes.Status500InternalServerError, "Internal Server Error", "internal_error");

        Assert.Equal(StatusCodes.Status500InternalServerError, context.Response.StatusCode);
        Assert.Equal("application/problem+json", context.Response.ContentType);
        body.Position = 0;
        using var document = await JsonDocument.ParseAsync(body);
        Assert.Equal("internal_error", document.RootElement.GetProperty("code").GetString());
        Assert.Equal("unit-correlation", document.RootElement.GetProperty("correlationId").GetString());
        Assert.DoesNotContain("StackTrace", document.RootElement.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("connectionstring", document.RootElement.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task CorrelationIdMiddleware_normalizes_supplied_guid_and_exposes_it_on_response()
    {
        var context = new DefaultHttpContext();
        context.Request.Headers["X-Correlation-Id"] = "11111111-1111-1111-1111-111111111111";
        context.RequestServices = new ServiceCollection().AddLogging().BuildServiceProvider();
        var nextCalled = false;
        var middleware = new CorrelationIdMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context);

        Assert.True(nextCalled);
        Assert.Equal("11111111-1111-1111-1111-111111111111", context.TraceIdentifier);
        Assert.Equal(context.TraceIdentifier, context.Response.Headers["X-Correlation-Id"].ToString());
    }

    [Fact]
    public void Production_backend_contains_only_one_project()
    {
        var root = FindRepositoryRoot();
        var projectFiles = Directory.GetFiles(Path.Combine(root, "src", "backend"), "*.csproj", SearchOption.AllDirectories);
        Assert.Single(projectFiles);
    }

    private static string FindRepositoryRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null && !File.Exists(Path.Combine(current.FullName, "Dictatia.slnx")))
        {
            current = current.Parent;
        }

        return current?.FullName ?? throw new DirectoryNotFoundException("Repository root was not found.");
    }
}
