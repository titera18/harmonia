namespace Harmonia.Domain.Common;

/// <summary>How a failure should be treated by callers (mapped to HTTP status codes at the edge).</summary>
public enum ErrorKind
{
    Validation,
    Unsupported,
    TooLarge,
    NotFound,
    Conflict,
    Unavailable,
}

public sealed record Error(string Code, string Message, ErrorKind Kind);

/// <summary>Outcome of an operation that can fail for expected (non-exceptional) reasons.</summary>
public sealed class Result<T>
{
    private readonly T? _value;

    private Result(T value)
    {
        _value = value;
        IsSuccess = true;
    }

    private Result(Error error) => Error = error;

    public bool IsSuccess { get; }

    public Error? Error { get; }

    public T Value => IsSuccess
        ? _value!
        : throw new InvalidOperationException($"Result is a failure: {Error!.Code}");

    public static Result<T> Success(T value) => new(value);

    public static Result<T> Failure(Error error) => new(error);

    public static implicit operator Result<T>(T value) => new(value);

    public static implicit operator Result<T>(Error error) => new(error);

    public TOut Match<TOut>(Func<T, TOut> onSuccess, Func<Error, TOut> onFailure) =>
        IsSuccess ? onSuccess(_value!) : onFailure(Error!);
}

/// <summary>Thrown when code tries to break an invariant: a programming error, not user input.</summary>
public sealed class DomainException(string message) : Exception(message);
