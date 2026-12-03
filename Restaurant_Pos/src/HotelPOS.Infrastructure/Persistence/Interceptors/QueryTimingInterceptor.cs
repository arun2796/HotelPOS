using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace HotelPOS.Infrastructure.Persistence.Interceptors;

// Per-request database time, filled by QueryTimingInterceptor while a request has started a scope (Development
// Server-Timing header only; with no scope the interceptor adds nothing but the slow-query check).
public sealed class DbTimingScope
{
    private static readonly AsyncLocal<DbTimingScope?> CurrentScope = new();
    private long _ticks;
    private int _count;

    public static DbTimingScope? Current => CurrentScope.Value;

    public int QueryCount => Volatile.Read(ref _count);

    public TimeSpan Elapsed => TimeSpan.FromTicks(Interlocked.Read(ref _ticks));

    public static DbTimingScope Begin()
    {
        var scope = new DbTimingScope();
        CurrentScope.Value = scope;
        return scope;
    }

    internal void Add(TimeSpan duration)
    {
        Interlocked.Add(ref _ticks, duration.Ticks);
        Interlocked.Increment(ref _count);
    }
}

// Logs every statement slower than Performance:SlowQueryMs (default 100 ms, 0 turns it off) as a warning: the SQL
// text only, never the parameter values, so customer data cannot reach the log. Feeds DbTimingScope when present.
public sealed class QueryTimingInterceptor : DbCommandInterceptor
{
    public const string ThresholdSetting = "Performance:SlowQueryMs";
    private const int MaxLoggedChars = 600;
    private readonly ILogger<QueryTimingInterceptor> _logger;
    private readonly TimeSpan _threshold;

    public QueryTimingInterceptor(ILogger<QueryTimingInterceptor> logger, IConfiguration configuration)
    {
        _logger = logger;
        _threshold = TimeSpan.FromMilliseconds(Math.Max(0, configuration.GetValue("Performance:SlowQueryMs", 100)));
    }

    public override DbDataReader ReaderExecuted(DbCommand command, CommandExecutedEventData eventData, DbDataReader result)
    {
        Record(command, eventData);
        return result;
    }

    public override ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
    {
        Record(command, eventData);
        return ValueTask.FromResult(result);
    }

    public override int NonQueryExecuted(DbCommand command, CommandExecutedEventData eventData, int result)
    {
        Record(command, eventData);
        return result;
    }

    public override ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        Record(command, eventData);
        return ValueTask.FromResult(result);
    }

    public override object? ScalarExecuted(DbCommand command, CommandExecutedEventData eventData, object? result)
    {
        Record(command, eventData);
        return result;
    }

    public override ValueTask<object?> ScalarExecutedAsync(DbCommand command, CommandExecutedEventData eventData, object? result, CancellationToken cancellationToken = default)
    {
        Record(command, eventData);
        return ValueTask.FromResult(result);
    }

    private void Record(DbCommand command, CommandExecutedEventData eventData)
    {
        DbTimingScope.Current?.Add(eventData.Duration);
        if (_threshold > TimeSpan.Zero && eventData.Duration >= _threshold && _logger.IsEnabled(LogLevel.Warning))
        {
            var sql = command.CommandText;
            var text = sql.Length <= MaxLoggedChars ? sql : sql[..MaxLoggedChars] + "...";
            _logger.LogWarning("Slow query {DurationMs} ms: {Sql}", (long)eventData.Duration.TotalMilliseconds, text);
        }
    }
}
