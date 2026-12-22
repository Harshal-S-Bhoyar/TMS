using Microsoft.AspNetCore.Mvc;

namespace TMS.Api.Common.Errors;

public abstract class ApiControllerBase : ControllerBase
{
    protected IActionResult ToActionResult(Result result, int successStatusCode = StatusCodes.Status200OK)
    {
        if (!result.IsSuccess)
        {
            return CreateProblemResult(result.StatusCode, result.Error, result.Code);
        }

        if (successStatusCode == StatusCodes.Status204NoContent)
        {
            return NoContent();
        }

        return StatusCode(successStatusCode);
    }

    protected IActionResult ToActionResult<T>(Result<T> result, int successStatusCode = StatusCodes.Status200OK)
    {
        if (!result.IsSuccess)
        {
            return CreateProblemResult(result.StatusCode, result.Error, result.Code);
        }

        if (successStatusCode == StatusCodes.Status204NoContent)
        {
            return NoContent();
        }

        return StatusCode(successStatusCode, result.Value);
    }

    private ObjectResult CreateProblemResult(int statusCode, string? error, string? code)
    {
        string title = error ?? "Request failed.";
        var problem = new ProblemDetails
        {
            Status = statusCode,
            Title = title
        };

        if (!string.IsNullOrWhiteSpace(code))
        {
            problem.Extensions["code"] = code;
        }

        var objectResult = new ObjectResult(problem)
        {
            StatusCode = statusCode
        };
        objectResult.ContentTypes.Add("application/problem+json");
        return objectResult;
    }
}
