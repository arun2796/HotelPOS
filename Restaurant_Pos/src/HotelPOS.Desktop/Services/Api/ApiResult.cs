using System.Net;
using System.Text.Json;
using HotelPOS.Contracts.Common;

namespace HotelPOS.Desktop.Services.Api;

public sealed class ApiResult<T>
{
    public bool Success { get; init; }
    public T? Data { get; init; }
    public string Message { get; init; } = string.Empty;
    public IReadOnlyList<ApiError> Errors { get; init; } = Array.Empty<ApiError>();
    public HttpStatusCode? StatusCode { get; init; }
    public string? CorrelationId { get; init; }

    public bool IsConnectionFailure { get; init; }

    public string? ErrorCode => Errors.FirstOrDefault()?.Code;

    public bool HasError(string code) => Errors.Any(e => e.Code == code);

    /// <summary>The data the server sent with a refusal (for example the AppendConflictDto of an append 409), as raw JSON; null when there was none.</summary>
    public JsonElement? ErrorData { get; init; }

    /// <summary>The refusal's data read as <typeparamref name="TData"/>; default when there is none or it has another shape.</summary>
    public TData? ErrorDataAs<TData>()
    {
        if (ErrorData is not { ValueKind: JsonValueKind.Object or JsonValueKind.Array } data)
        {
            return default;
        }

        try
        {
            return data.Deserialize<TData>(PosJson.Options);
        }
        catch (JsonException)
        {
            return default;
        }
    }

    public static ApiResult<T> Ok(T? data, string? message = null) => new()
    {
        Success = true,
        Data = data,
        Message = message ?? string.Empty,
        StatusCode = HttpStatusCode.OK,
    };

    public static ApiResult<T> Fail(string code, string message, HttpStatusCode? status = null) => new()
    {
        Success = false,
        Message = message,
        Errors = new[] { new ApiError(code, message) },
        StatusCode = status,
    };

    public static ApiResult<T> ConnectionFailure(string message) => new()
    {
        Success = false,
        IsConnectionFailure = true,
        Message = message,
        Errors = new[] { new ApiError(ErrorCodes.ConnectionUnavailable, message) },
    };
}
