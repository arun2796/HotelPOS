namespace HotelPOS.Application.Common.Interfaces;

public enum IdempotencyOutcome
{
    Started,
    Replay,
    InProgress,
    KeyReused,
}

public sealed record IdempotencyBegin(IdempotencyOutcome Outcome, int StatusCode = 0, string? ResponseBody = null);

public interface IIdempotencyStore
{
    Task<IdempotencyBegin> BeginAsync(Guid key, int? userId, string route, string requestHash, CancellationToken cancellationToken = default);

    Task CompleteAsync(Guid key, int statusCode, string responseBody, CancellationToken cancellationToken = default);

    Task AbandonAsync(Guid key, CancellationToken cancellationToken = default);

    Task<int> DeleteExpiredAsync(CancellationToken cancellationToken = default);

    // Phase 17 (RC2, server restart mid-request): at start-up every key still "in progress" and older than this process
    // belongs to a request the previous process never finished, so it is released at once instead of answering
    // 409 REQUEST_IN_PROGRESS for two minutes. The retry then re-runs; the commands look their durable key up first
    // (Order.IdempotencyKey, OrderBatchKeys, Payments.IdempotencyKey), so a request that did commit is returned, not repeated.
    Task<int> ReleaseOrphansAsync(DateTime createdBeforeUtc, CancellationToken cancellationToken = default) => Task.FromResult(0);
}
