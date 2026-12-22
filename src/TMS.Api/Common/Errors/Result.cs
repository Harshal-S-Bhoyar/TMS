namespace TMS.Api.Common.Errors;

public class Result
{
    protected Result(bool isSuccess, int statusCode, string? error, string? code = null)
    {
        IsSuccess = isSuccess;
        StatusCode = statusCode;
        Error = error;
        Code = code;
    }

    public bool IsSuccess { get; }
    public int StatusCode { get; }
    public string? Error { get; }
    public string? Code { get; }

    public static Result Ok(int statusCode = StatusCodes.Status200OK)
    {
        return new Result(true, statusCode, null);
    }

    public static Result Fail(int statusCode, string error, string? code = null)
    {
        return new Result(false, statusCode, error, code);
    }
}

public class Result<T> : Result
{
    protected Result(bool isSuccess, int statusCode, T? value, string? error, string? code = null)
        : base(isSuccess, statusCode, error, code)
    {
        Value = value;
    }

    public T? Value { get; }

    public static Result<T> Ok(T value, int statusCode = StatusCodes.Status200OK)
    {
        return new Result<T>(true, statusCode, value, null);
    }

    public new static Result<T> Fail(int statusCode, string error, string? code = null)
    {
        return new Result<T>(false, statusCode, default, error, code);
    }
}
