using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace TMS.Api.Common.Errors;

public sealed class GlobalExceptionHandler : IExceptionHandler
{
    private const int SqlDeadlockError = 1205;
    private const int SqlUniqueIndexError = 2601;
    private const int SqlPrimaryKeyOrUniqueConstraintError = 2627;

    private readonly ILogger<GlobalExceptionHandler> _logger;

    public GlobalExceptionHandler(ILogger<GlobalExceptionHandler> logger)
    {
        _logger = logger;
    }

    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken)
    {
        if (httpContext.Response.HasStarted)
        {
            _logger.LogWarning(exception, "Response already started for {Method} {Path}", httpContext.Request.Method, httpContext.Request.Path);
            return false;
        }

        if (exception is OperationCanceledException && httpContext.RequestAborted.IsCancellationRequested)
        {
            _logger.LogInformation("Request aborted by client on {Method} {Path}", httpContext.Request.Method, httpContext.Request.Path);
            return true;
        }

        ProblemDetails problem;

        if (exception is DbUpdateConcurrencyException || IsDeadlock(exception))
        {
            _logger.LogWarning(exception, "Concurrency or deadlock conflict on {Method} {Path}", httpContext.Request.Method, httpContext.Request.Path);
            problem = new ProblemDetails
            {
                Status = StatusCodes.Status409Conflict,
                Title = "Concurrent modification conflict. Please retry.",
                Detail = "The record was modified by another request. Reload and retry.",
                Instance = httpContext.Request.Path
            };
        }
        else if (IsUniqueConstraintViolation(exception))
        {
            _logger.LogWarning(exception, "Unique constraint conflict on {Method} {Path}", httpContext.Request.Method, httpContext.Request.Path);
            problem = new ProblemDetails
            {
                Status = StatusCodes.Status409Conflict,
                Title = "Duplicate record conflict.",
                Detail = "A record with the same unique value already exists.",
                Instance = httpContext.Request.Path
            };
        }
        else
        {
            _logger.LogError(exception, "Unhandled exception on {Method} {Path}", httpContext.Request.Method, httpContext.Request.Path);
            problem = new ProblemDetails
            {
                Status = StatusCodes.Status500InternalServerError,
                Title = "An unexpected error occurred",
                Instance = httpContext.Request.Path
            };
        }

        httpContext.Response.StatusCode = problem.Status ?? StatusCodes.Status500InternalServerError;
        httpContext.Response.ContentType = "application/problem+json";
        await httpContext.Response.WriteAsJsonAsync(
            problem,
            options: null,
            contentType: "application/problem+json",
            cancellationToken: cancellationToken);

        return true;
    }

    public static bool IsUniqueConstraintViolation(Exception exception)
    {
        return HasSqlError(exception, SqlUniqueIndexError, SqlPrimaryKeyOrUniqueConstraintError);
    }

    private static bool IsDeadlock(Exception exception)
    {
        return HasSqlError(exception, SqlDeadlockError);
    }

    private static bool HasSqlError(Exception exception, params int[] errorNumbers)
    {
        // Walk from root exception so direct SqlException from ExecuteUpdateAsync/ExecuteDeleteAsync is caught
        var visited = new HashSet<Exception>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<Exception>();
        pending.Push(exception);

        while (pending.Count > 0)
        {
            Exception current = pending.Pop();
            if (!visited.Add(current))
            {
                continue;
            }

            if (current is SqlException sqlException)
            {
                foreach (SqlError error in sqlException.Errors)
                {
                    if (errorNumbers.Contains(error.Number))
                    {
                        return true;
                    }
                }
            }

            if (current is AggregateException aggregateException)
            {
                foreach (Exception inner in aggregateException.InnerExceptions)
                {
                    pending.Push(inner);
                }
            }
            else if (current.InnerException != null)
            {
                pending.Push(current.InnerException);
            }
        }

        return false;
    }
}
