using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Contracts.Common;

namespace HotelPOS.Api.Common;

[AttributeUsage(AttributeTargets.Method)]
public sealed class IdempotentAttribute : Attribute
{
    // An endpoint that older clients already call without a key (submit of a held draft): a request that carries a key is replayed
    // like any other, one that carries none runs as it always did instead of being refused with 400.
    public bool KeyOptional { get; init; }
}

public sealed class IdempotencyMiddleware
{
    public const string ReplayedHeader = "Idempotent-Replayed";

    private readonly RequestDelegate _next;
    private readonly ILogger<IdempotencyMiddleware> _logger;

    public IdempotencyMiddleware(RequestDelegate next, ILogger<IdempotencyMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context, IIdempotencyStore store, ICurrentUser currentUser)
    {
        if (context.GetEndpoint()?.Metadata.GetMetadata<IdempotentAttribute>() is null)
        {
            await _next(context);
            return;
        }

        if (!Guid.TryParse(context.Request.Headers[PosHeaders.IdempotencyKey], out var key) || key == Guid.Empty)
        {
            if (context.GetEndpoint()?.Metadata.GetMetadata<IdempotentAttribute>() is { KeyOptional: true })
            {
                await _next(context);
                return;
            }

            await ApiResponseWriter.WriteErrorAsync(context, StatusCodes.Status400BadRequest, ErrorCodes.ValidationError,
                $"The {PosHeaders.IdempotencyKey} header (a GUID) is required for this request.");
            return;
        }

        var route = $"{context.Request.Method} {context.Request.Path}{context.Request.QueryString}";
        var hash = await HashRequestAsync(context.Request, route);
        var begin = await store.BeginAsync(key, currentUser.UserId, route, hash, context.RequestAborted);
        switch (begin.Outcome)
        {
            case IdempotencyOutcome.Replay:
                _logger.LogInformation("Replaying stored response for idempotency key {Key}", key);
                context.Response.StatusCode = begin.StatusCode;
                context.Response.ContentType = "application/json; charset=utf-8";
                context.Response.Headers[ReplayedHeader] = "true";
                await context.Response.WriteAsync(begin.ResponseBody ?? string.Empty, context.RequestAborted);
                return;
            case IdempotencyOutcome.KeyReused:
                await ApiResponseWriter.WriteErrorAsync(context, StatusCodes.Status409Conflict, ErrorCodes.IdempotencyKeyReused,
                    "This request key was already used for a different request.");
                return;
            case IdempotencyOutcome.InProgress:
                await ApiResponseWriter.WriteErrorAsync(context, StatusCodes.Status409Conflict, ErrorCodes.RequestInProgress,
                    "The same request is still being processed. Wait a moment and try again.");
                return;
        }

        var original = context.Response.Body;
        await using var buffer = new MemoryStream();
        context.Response.Body = buffer;
        try
        {
            await _next(context);
        }
        catch
        {
            context.Response.Body = original;
            await store.AbandonAsync(key, CancellationToken.None);
            throw;
        }

        context.Response.Body = original;
        var body = buffer.ToArray();

        // Server errors are not stored, so the client's retry with the same key is processed again. Neither are 409s
        // that describe the state at that moment (table taken, order locked, changed by another device): nothing was
        // committed, and replaying them for 48 h would make a retry fail even after the state changed (ORD-002).
        if (context.Response.StatusCode < StatusCodes.Status500InternalServerError
            && !IsStateDependentConflict(context.Response.StatusCode, body))
        {
            await store.CompleteAsync(key, context.Response.StatusCode, Encoding.UTF8.GetString(body), CancellationToken.None);
        }
        else
        {
            await store.AbandonAsync(key, CancellationToken.None);
        }

        await original.WriteAsync(body, context.RequestAborted);
    }

    private static readonly string[] StateDependentConflictCodes =
    {
        ErrorCodes.ConcurrencyConflict, ErrorCodes.TableNotAvailable, ErrorCodes.ChairConflict, ErrorCodes.NotEnoughChairs, ErrorCodes.OrderLocked, ErrorCodes.BillClaimed,
        ErrorCodes.WithdrawBillFirst, ErrorCodes.InvoiceFinalized, ErrorCodes.OrderPaid,
        ErrorCodes.TableHasOtherGuests, ErrorCodes.TableGroupHasSeparateOrder, ErrorCodes.TableReservedSoon,
    };

    // The error code is read from the envelope's text; the codes are fixed upper-case words, so a plain search is exact enough.
    internal static bool IsStateDependentConflict(int statusCode, byte[] body)
    {
        if (statusCode != StatusCodes.Status409Conflict || body.Length == 0)
        {
            return false;
        }

        var text = Encoding.UTF8.GetString(body);
        return StateDependentConflictCodes.Any(code => text.Contains($"\"{code}\"", StringComparison.Ordinal));
    }

    private static async Task<string> HashRequestAsync(HttpRequest request, string route)
    {
        request.EnableBuffering();
        using var reader = new StreamReader(request.Body, Encoding.UTF8, leaveOpen: true);
        var body = await reader.ReadToEndAsync();
        request.Body.Position = 0;

        var canonical = route + "\n" + Canonicalize(body);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }

    // Property order and whitespace must not make two identical requests look different.
    private static string Canonicalize(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return string.Empty;
        }

        try
        {
            return Sort(JsonNode.Parse(body))?.ToJsonString() ?? "null";
        }
        catch (JsonException)
        {
            return body;
        }
    }

    private static JsonNode? Sort(JsonNode? node) => node switch
    {
        JsonObject obj => new JsonObject(obj
            .OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase)
            .Select(p => KeyValuePair.Create(p.Key.ToLowerInvariant(), Sort(p.Value?.DeepClone())))),
        JsonArray array => new JsonArray(array.Select(item => Sort(item?.DeepClone())).ToArray()),
        _ => node?.DeepClone(),
    };
}
