using System.Net;
using System.Text.Json;
using HotelPOS.Contracts.Common;

namespace HotelPOS.Client.Services;

/// <summary>Outcome of one API call, with the envelope unwrapped. Mirrors the desktop client's result shape.</summary>
public sealed record ApiResult<T>
{
    public bool Success { get; init; }

    public T? Data { get; init; }

    public HttpStatusCode? StatusCode { get; init; }

    public string ErrorCode { get; init; } = string.Empty;

    public string Message { get; init; } = string.Empty;

    public IReadOnlyList<ApiError> Errors { get; init; } = Array.Empty<ApiError>();

    /// <summary>The server answered with a stored response for a repeated Idempotency-Key (the first attempt had worked).</summary>
    public bool Replayed { get; init; }

    /// <summary>No answer or a server-side failure: the request may not have been processed, so a retry with the same key is safe.</summary>
    public bool IsTransient =>
        !Success && (StatusCode is null || (int)StatusCode >= 500 || ErrorCode == ErrorCodes.ConnectionUnavailable || ErrorCode == ErrorCodes.RequestInProgress);

    /// <summary>Typed outcome for HTTP 409 CONCURRENCY_CONFLICT: another device changed the record; reload and let the user retry.</summary>
    public bool IsConflict => !Success && ErrorCode == ErrorCodes.ConcurrencyConflict;

    /// <summary>HTTP 409 CHAIR_CONFLICT: somebody else took a chair first. The message names it (T01-C3); keep what the waiter built and ask for another chair.</summary>
    public bool IsChairConflict => !Success && ErrorCode == ErrorCodes.ChairConflict;

    /// <summary>The data the server sent with a refusal (for example the <c>AppendConflictDto</c> of an append 409); null when there was none.</summary>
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

    public static ApiResult<T> Ok(T? data, HttpStatusCode status, bool replayed = false) =>
        new() { Success = true, Data = data, StatusCode = status, Replayed = replayed };

    public static ApiResult<T> Fail(string code, string message, HttpStatusCode? status = null, IReadOnlyList<ApiError>? errors = null) =>
        new() { Success = false, ErrorCode = code, Message = message, StatusCode = status, Errors = errors ?? Array.Empty<ApiError>() };
}
