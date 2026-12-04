using System.Diagnostics;
using System.Globalization;
using HotelPOS.Infrastructure.Persistence.Interceptors;

namespace HotelPOS.Api.Common;

// Development only (registered in Program.cs behind IsDevelopment): adds a Server-Timing header with the request's total
// time and its database time and query count, so the load tool and a browser can see where a slow call spent it.
public sealed class ServerTimingMiddleware
{
    private readonly RequestDelegate _next;

    public ServerTimingMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var scope = DbTimingScope.Begin();
        var started = Stopwatch.GetTimestamp();
        context.Response.OnStarting(() =>
        {
            var total = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            context.Response.Headers["Server-Timing"] = string.Create(CultureInfo.InvariantCulture,
                $"total;dur={total:0.0}, db;dur={scope.Elapsed.TotalMilliseconds:0.0};desc=\"{scope.QueryCount} queries\"");
            return Task.CompletedTask;
        });
        await _next(context);
    }
}
