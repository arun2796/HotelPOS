using System.Diagnostics;
using Bunit;
using FluentAssertions;
using HotelPOS.Client.Pages.Waiter;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Orders;
using Xunit;

namespace HotelPOS.Client.Tests;

// PERF: the table page's reads that do not depend on each other (order capabilities, the bill, the bill's capabilities) go out
// together, so a table with a bill opens in three network round trips instead of five.
public sealed partial class WaiterScreensTests
{
    [Fact]
    public async Task Details_TableWithBill_LoadsInThreeRoundTrips_NotFive()
    {
        var latency = TimeSpan.FromMilliseconds(80);
        var inFlight = 0;
        var maxInFlight = 0;
        var gate = new object();
        var clock = new Stopwatch();
        var lastDone = TimeSpan.Zero;
        var handler = new RouteHandler
        {
            RespondAsync = async r =>
            {
                lock (gate)
                {
                    clock.Start();
                    maxInFlight = Math.Max(maxInFlight, ++inFlight);
                }

                await Task.Delay(latency);
                lock (gate)
                {
                    inFlight--;
                    lastDone = clock.Elapsed;
                }

                return r.RequestUri!.AbsolutePath switch
                {
                    "/api/tables/5" => Table5(TableStatus.Occupied, 1),
                    "/api/orders/1" => Detail(OrderStatus.BillRequested, false, KitchenOrderStatus.Completed, bill: true),
                    "/api/orders/1/capabilities" => Caps("withdraw-bill"),
                    _ => null,
                };
            },
        };

        var page = await RenderDetailsAsync(handler);
        await Task.Delay(latency * 3);

        if (Environment.GetEnvironmentVariable("HOTELPOS_PERF_LOG") is { Length: > 0 } log)
        {
            File.AppendAllText(log, $"PERF table-details load: {handler.Calls.Count} calls, max {maxInFlight} in flight, {lastDone.TotalMilliseconds:F0} ms at {latency.TotalMilliseconds:F0} ms/call" + Environment.NewLine);
        }

        handler.Calls.Should().Contain(c => c.Contains("/api/bills/9", StringComparison.Ordinal));
        maxInFlight.Should().BeGreaterThan(1, "independent reads run together");

        lastDone.Should().BeLessThan(latency * 4.5, "five sequential reads would take five round trips");
        await StopRealtimeAsync();
    }
}
