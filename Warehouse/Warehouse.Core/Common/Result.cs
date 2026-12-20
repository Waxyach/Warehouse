namespace Warehouse.Core.Common;

public readonly struct Result
{
    private Result(bool isSuccess, Error? error)
    {
        IsSuccess = isSuccess;
        Error = error;
    }

    public bool IsSuccess { get; }

    public bool IsFailure => !IsSuccess;

    public Error? Error { get; }

    public static Result Ok() => new(true, null);

    public static Result Fail(Error error) => new(false, error ?? throw new ArgumentNullException(nameof(error)));

    public static Result Fail(ErrorCode code, string message) => new(false, new Error(code, message));
}

public readonly struct Result<T>
{
    private readonly T? _value;

    private Result(T value)
    {
        IsSuccess = true;
        _value = value;
        Error = null;
    }

    private Result(Error error)
    {
        IsSuccess = false;
        _value = default;
        Error = error ?? throw new ArgumentNullException(nameof(error));
    }

    public bool IsSuccess { get; }

    public bool IsFailure => !IsSuccess;

    public Error? Error { get; }

    public T Value => IsSuccess
        ? _value!
        : throw new InvalidOperationException($"Неможливо отримати значення для неуспішного результату: {Error?.Message}");

    public static Result<T> Ok(T value) => new(value);

    public static Result<T> Fail(Error error) => new(error);

    public static Result<T> Fail(ErrorCode code, string message) => new(new Error(code, message));
}

