using System.Text.Json.Serialization;

namespace Ghost;

public readonly record struct Result<T>(T? Value, string? Error)
{
    [JsonIgnore]
    public bool IsSuccess => Error is null;

    public static Result<T> Ok(T value) => new(value, null);

    public static Result<T> Fail(string error) => new(default, error);

    public Result<TOut> Map<TOut>(Func<T, TOut> map) =>
        IsSuccess ? Result<TOut>.Ok(map(Value!)) : Result<TOut>.Fail(Error!);
}
