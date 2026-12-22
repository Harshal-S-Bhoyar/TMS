using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using TMS.Api.Common.Errors;
using TMS.Api.DTOs.Auth;

namespace TMS.Api.Tests;

[ApiController]
[Route("test-csrf")]
public sealed class TestPostController : ControllerBase
{
    [HttpPost]
    [AllowAnonymous]
    public IActionResult Post()
    {
        return Ok(new { ok = true });
    }
}

public sealed class AntiforgeryFilterTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;

    public AntiforgeryFilterTests(WebApplicationFactory<Program> factory)
    {
        _factory = factory.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureTestServices(services =>
            {
                services.AddControllers()
                    .AddApplicationPart(typeof(TestPostController).Assembly);
            });
        });
    }

    [Fact]
    public async Task PostWithoutCsrfToken_Returns400ProblemDetails()
    {
        using HttpClient client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            HandleCookies = true
        });

        using HttpResponseMessage response = await client.PostAsJsonAsync("/test-csrf", new { });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task PostWithValidCookieAndCsrfToken_Returns200()
    {
        using HttpClient client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            HandleCookies = true
        });

        using HttpResponseMessage tokenResponse = await client.GetAsync("/api/auth/antiforgery");
        Assert.Equal(HttpStatusCode.OK, tokenResponse.StatusCode);

        AntiforgeryTokenDto? dto = await tokenResponse.Content.ReadFromJsonAsync<AntiforgeryTokenDto>();
        Assert.NotNull(dto);
        Assert.False(string.IsNullOrWhiteSpace(dto.Token));

        using var request = new HttpRequestMessage(HttpMethod.Post, "/test-csrf");
        request.Headers.Add("X-CSRF-TOKEN", dto.Token);
        request.Content = JsonContent.Create(new { });

        using HttpResponseMessage response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData(2601)]
    [InlineData(2627)]
    public async Task GlobalExceptionHandler_UniqueIndexSqlError_Returns409ProblemDetails(int sqlErrorNumber)
    {
        var handler = new GlobalExceptionHandler(NullLogger<GlobalExceptionHandler>.Instance);
        var context = new DefaultHttpContext();
        using var responseBody = new MemoryStream();
        context.Response.Body = responseBody;

        SqlException sqlException = CreateSqlException(sqlErrorNumber);
        var dbException = new DbUpdateException("Duplicate key", sqlException);

        bool handled = await handler.TryHandleAsync(context, dbException, CancellationToken.None);

        Assert.True(handled);
        Assert.Equal(StatusCodes.Status409Conflict, context.Response.StatusCode);
        Assert.StartsWith("application/problem+json", context.Response.ContentType);
    }

    [Fact]
    public async Task GlobalExceptionHandler_ConcurrencyException_Returns409ProblemDetails()
    {
        var handler = new GlobalExceptionHandler(NullLogger<GlobalExceptionHandler>.Instance);
        var context = new DefaultHttpContext();
        using var responseBody = new MemoryStream();
        context.Response.Body = responseBody;

        bool handled = await handler.TryHandleAsync(context, new DbUpdateConcurrencyException("Conflict"), CancellationToken.None);

        Assert.True(handled);
        Assert.Equal(StatusCodes.Status409Conflict, context.Response.StatusCode);
        Assert.StartsWith("application/problem+json", context.Response.ContentType);
    }

    [Fact]
    public async Task GlobalExceptionHandler_UnhandledException_Returns500WithoutLeakingMessage()
    {
        var handler = new GlobalExceptionHandler(NullLogger<GlobalExceptionHandler>.Instance);
        var context = new DefaultHttpContext();
        using var responseBody = new MemoryStream();
        context.Response.Body = responseBody;

        bool handled = await handler.TryHandleAsync(context, new InvalidOperationException("SECRET_INTERNAL_DETAIL"), CancellationToken.None);

        Assert.True(handled);
        Assert.Equal(StatusCodes.Status500InternalServerError, context.Response.StatusCode);
        Assert.StartsWith("application/problem+json", context.Response.ContentType);
        responseBody.Position = 0;
        using var reader = new StreamReader(responseBody);
        string body = await reader.ReadToEndAsync();
        Assert.Contains("\"status\":500", body);
        Assert.DoesNotContain("SECRET_INTERNAL_DETAIL", body);
    }

    [Fact]
    public async Task GlobalExceptionHandler_NonUniqueSqlError_Returns500()
    {
        var handler = new GlobalExceptionHandler(NullLogger<GlobalExceptionHandler>.Instance);
        var context = new DefaultHttpContext();
        using var responseBody = new MemoryStream();
        context.Response.Body = responseBody;

        SqlException sqlException = CreateSqlException(547);
        var dbException = new DbUpdateException("FK violation", sqlException);

        bool handled = await handler.TryHandleAsync(context, dbException, CancellationToken.None);

        Assert.True(handled);
        Assert.Equal(StatusCodes.Status500InternalServerError, context.Response.StatusCode);
        Assert.StartsWith("application/problem+json", context.Response.ContentType);
    }

    [Theory]
    [InlineData(2601)]
    [InlineData(2627)]
    public async Task GlobalExceptionHandler_DirectUniqueSqlException_Returns409ProblemDetails(int sqlErrorNumber)
    {
        var handler = new GlobalExceptionHandler(NullLogger<GlobalExceptionHandler>.Instance);
        var context = new DefaultHttpContext();
        using var responseBody = new MemoryStream();
        context.Response.Body = responseBody;

        SqlException sqlException = CreateSqlException(sqlErrorNumber);

        bool handled = await handler.TryHandleAsync(context, sqlException, CancellationToken.None);

        Assert.True(handled);
        Assert.Equal(StatusCodes.Status409Conflict, context.Response.StatusCode);
        Assert.StartsWith("application/problem+json", context.Response.ContentType);
        responseBody.Position = 0;
        using var reader = new StreamReader(responseBody);
        string body = await reader.ReadToEndAsync();
        Assert.Contains("Duplicate record conflict.", body);
    }

    [Fact]
    public async Task GlobalExceptionHandler_DirectDeadlockSqlException1205_Returns409ProblemDetails()
    {
        var handler = new GlobalExceptionHandler(NullLogger<GlobalExceptionHandler>.Instance);
        var context = new DefaultHttpContext();
        using var responseBody = new MemoryStream();
        context.Response.Body = responseBody;

        SqlException sqlException = CreateSqlException(1205);

        bool handled = await handler.TryHandleAsync(context, sqlException, CancellationToken.None);

        Assert.True(handled);
        Assert.Equal(StatusCodes.Status409Conflict, context.Response.StatusCode);
        Assert.StartsWith("application/problem+json", context.Response.ContentType);
        responseBody.Position = 0;
        using var reader = new StreamReader(responseBody);
        string body = await reader.ReadToEndAsync();
        Assert.Contains("Concurrent modification conflict. Please retry.", body);
    }

    private static SqlException CreateSqlException(int errorNumber)
    {
        object? errorCollection = Activator.CreateInstance(typeof(SqlErrorCollection), nonPublic: true);
        Assert.NotNull(errorCollection);

        ConstructorInfo? errorCtor = typeof(SqlError).GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance)
            .FirstOrDefault(c => c.GetParameters().Length >= 7);
        Assert.NotNull(errorCtor);

        ParameterInfo[] parameters = errorCtor.GetParameters();
        object?[] args = new object?[parameters.Length];
        args[0] = errorNumber;
        args[1] = (byte)0;
        args[2] = (byte)14;
        args[3] = "localhost";
        args[4] = "Unique index violation";
        args[5] = "proc";
        args[6] = 1;
        if (parameters.Length > 7)
        {
            args[7] = 0;
        }
        if (parameters.Length > 8)
        {
            args[8] = null;
        }

        object error = errorCtor.Invoke(args);
        MethodInfo? addMethod = typeof(SqlErrorCollection).GetMethod("Add", BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(addMethod);
        addMethod.Invoke(errorCollection, [error]);

        MethodInfo? createException = typeof(SqlException).GetMethod(
            "CreateException",
            BindingFlags.NonPublic | BindingFlags.Static,
            [typeof(SqlErrorCollection), typeof(string)]);
        Assert.NotNull(createException);

        object? exception = createException.Invoke(null, [errorCollection, "16.0.0"]);
        Assert.NotNull(exception);
        return (SqlException)exception;
    }
}
