using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Text.Json;
using HotelPOS.Contracts.Auth;
using HotelPOS.Contracts.Billing;
using HotelPOS.Contracts.Cash;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Menu;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Realtime;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;

// Phase 10 load test: N virtual waiters run the whole service cycle (order -> kitchen -> serve -> bill -> payment)
// against a running API for a fixed time, while a cashier hub connection counts BillRequested events.
// Run it against a rehearsal database with the demo users (Seed:DemoData), never against a live venue:
//   dotnet run --project tools/HotelPOS.LoadTest -- --api http://192.168.1.100:5000 --clients 20 --minutes 10
// Exit code 0 when every step's p95 is within --p95 (ms) and no request failed unexpectedly.

var options = LoadOptions.Parse(args);
Console.WriteLine($"HotelPOS load test: {options.Clients} clients for {options.Duration.TotalMinutes:N1} min against {options.Api}");

var stats = new Stats();
using var http = new HttpClient { BaseAddress = options.Api, Timeout = TimeSpan.FromSeconds(30) };
// A freshly seeded administrator must change the password before anything else works; do it once, keep the token.
var adminToken = await LoginAdminAsync(http, options, "LOADTEST-ADMIN");
var seeded = (Tables: 0, MenuItems: 0);
if (options.SeedTables > 0 || options.SeedMenu > 0)
{
    seeded = await Seeder.RunAsync(http, adminToken, options);
    Console.WriteLine($"Rehearsal data: {seeded.Tables} tables, {seeded.MenuItems} menu items." + (Seeder.FirstFailure is { } why ? $" First refusal: {why}" : string.Empty));
}

// Each role signs in as its own kind of terminal: cash shifts (and so cash payments) exist only on Billing terminals.
var waiter = await LoginAsync(http, options.Waiter, options.Password, "LOADTEST-WAITER", DeviceType.Waiter);
var kitchen = await LoginAsync(http, options.Kitchen, options.Password, "LOADTEST-KITCHEN", DeviceType.Kitchen);
var cashier = await LoginAsync(http, options.Cashier, options.Password, "LOADTEST-BILLING", DeviceType.Billing);
// Cold and warm timings of the screens a waiter opens, measured alone before the load starts.
var probes = await Probe.RunAsync(http, waiter, kitchen, adminToken, options);
foreach (var probe in probes)
{
    Console.WriteLine($"probe {probe.Name,-14} cold {probe.ColdMs,7:N0} ms   warm p50 {probe.WarmP50,6:N0} ms   p95 {probe.WarmP95,6:N0} ms   failures {probe.Failures}" + (probe.FirstFailure is { } f ? $" (first: {f})" : string.Empty));
}

// Cash payments need an open shift on the cashier's terminal (Phase 13): open one for the run, close it at the end.
var shift = await EnsureShiftAsync(http, cashier);
var menu = (await GetAsync<MenuDto>(http, waiter, "api/menu", stats, "menu"))!;
var orderable = menu.Items.Where(i => i.IsAvailable).ToList();

var billRequestedEvents = 0;
await using var hub = new HubConnectionBuilder()
    .WithUrl(new Uri(options.Api, "hubs/restaurant"), o => o.AccessTokenProvider = () => Task.FromResult<string?>(cashier))
    .AddJsonProtocol(o => PosJson.Apply(o.PayloadSerializerOptions))
    .Build();
hub.On<BillRequestedEvent>(HubEvents.BillRequested, _ => Interlocked.Increment(ref billRequestedEvents));
await hub.StartAsync();

var tableLocks = new ConcurrentDictionary<int, bool>();
var billsRequested = 0;
var cycles = 0;
var stopAt = DateTime.UtcNow + options.Duration;
var startedUtc = DateTime.UtcNow;
var watchTotal = Stopwatch.StartNew();
var workers = Enumerable.Range(0, options.Clients).Select(async worker =>
{
    var random = new Random(worker);
    if (options.ThinkMs > 0 && !args.Contains("--no-stagger")) // --no-stagger: all clients start their first cycle in the same second (a cold burst)
    {
        await Task.Delay(random.Next(options.ThinkMs)); // stagger the first cycle too: 50 waiters do not all start in the same second
    }

    while (DateTime.UtcNow < stopAt)
    {
        try
        {
            if (await RunCycleAsync(random))
            {
                Interlocked.Increment(ref cycles);
            }

            if (options.ThinkMs > 0)
            {
                // A waiter does not start the next table the moment the last one is paid, and nobody waits exactly 10 s: 0.5x-1.5x
                // keeps the clients from marching in lock-step (50 requests in the same millisecond is a burst, not a busy room).
                await Task.Delay(options.ThinkMs / 2 + random.Next(options.ThinkMs));
            }
        }
        catch (Exception ex)
        {
            stats.Error("cycle", ex.Message);
        }
    }
});
await Task.WhenAll(workers);
await Task.Delay(2000); // late hub events
await CloseShiftAsync(http, cashier, shift, options.Password);
watchTotal.Stop();
Console.WriteLine(stats.Report(cycles, billsRequested, billRequestedEvents, options.P95Ms, out var passed));

if (options.Out is { } outPath)
{
    var rows = stats.Rows();
    var calls = rows.Sum(r => r.Calls);
    var minutes = Math.Max(watchTotal.Elapsed.TotalMinutes, 0.001);
    var result = new RunResult(
        options.Label, options.Profile, options.Clients, Math.Round(minutes, 2), startedUtc, options.Machine, Environment.ProcessorCount,
        RuntimeInformation.OSDescription, RuntimeInformation.FrameworkDescription, seeded.Tables, seeded.MenuItems, probes, rows, cycles,
        Math.Round(cycles / minutes, 1), calls, Math.Round(calls / watchTotal.Elapsed.TotalSeconds, 1), stats.TotalErrors,
        calls == 0 ? 0 : Math.Round(100.0 * stats.TotalErrors / calls, 2), stats.FirstErrors, options.ThinkMs);
    await File.WriteAllTextAsync(outPath, JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
    Console.WriteLine($"Result written to {outPath}");
}

return passed && billRequestedEvents >= billsRequested ? 0 : 1;

// The shift already open on this terminal, else a new one with an empty float.
static async Task<CashShiftDto?> EnsureShiftAsync(HttpClient http, string cashierToken)
{
    using var current = new HttpRequestMessage(HttpMethod.Get, "api/shifts/current");
    current.Headers.Authorization = new AuthenticationHeaderValue("Bearer", cashierToken);
    var open = await (await http.SendAsync(current)).Content.ReadFromJsonAsync<ApiResponse<CashShiftDto>>(PosJson.Options);
    if (open?.Data is not null)
    {
        Console.WriteLine($"Cash shift #{open.Data.Id} already open on the cashier terminal.");
        return open.Data;
    }

    using var request = new HttpRequestMessage(HttpMethod.Post, "api/shifts") { Content = JsonContent.Create(new OpenShiftRequest(), options: PosJson.Options) };
    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", cashierToken);
    var opened = await (await http.SendAsync(request)).Content.ReadFromJsonAsync<ApiResponse<CashShiftDto>>(PosJson.Options);
    if (opened?.Data is null)
    {
        Console.WriteLine($"WARNING: could not open a cash shift ({opened?.Message}); cash payments will fail with SHIFT_REQUIRED.");
        return null;
    }

    Console.WriteLine($"Cash shift #{opened.Data.Id} opened for the run.");
    return opened.Data;
}

static async Task CloseShiftAsync(HttpClient http, string cashierToken, CashShiftDto? shift, string demoPassword)
{
    if (shift is null)
    {
        return;
    }

    // The counted cash is left empty: the whole takings show as a variance, which the demo manager approves inline.
    using var refresh = new HttpRequestMessage(HttpMethod.Get, "api/shifts/current");
    refresh.Headers.Authorization = new AuthenticationHeaderValue("Bearer", cashierToken);
    var current = await (await http.SendAsync(refresh)).Content.ReadFromJsonAsync<ApiResponse<CashShiftDto>>(PosJson.Options);
    var rowVersion = current?.Data?.RowVersion ?? shift.RowVersion;
    using var request = new HttpRequestMessage(HttpMethod.Post, $"api/shifts/{shift.Id}/close")
    {
        Content = JsonContent.Create(new CloseShiftRequest
        {
            VarianceReason = "Load test: cash not counted",
            RowVersion = rowVersion,
            Approval = new ManagerApprovalDto { ApproverUsername = "manager1", ApproverPassword = demoPassword },
        }, options: PosJson.Options),
    };
    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", cashierToken);
    var response = await http.SendAsync(request);
    Console.WriteLine(response.IsSuccessStatusCode ? $"Cash shift #{shift.Id} closed." : $"WARNING: the cash shift stayed open ({(int)response.StatusCode}); close it from the cashier terminal.");
}

async Task<bool> RunCycleAsync(Random random)
{
    var map = (await GetAsync<TableMapDto>(http, waiter, "api/tables", stats, "table map"))!;
    var free = map.Sections.SelectMany(s => s.Tables).Where(t => t.Status == TableStatus.Available && tableLocks.TryAdd(t.Id, true)).FirstOrDefault();
    if (free is null)
    {
        await Task.Delay(200); // every table busy: like a full restaurant, wait for one to free up
        return false;
    }

    try
    {
        var items = Enumerable.Range(0, random.Next(1, 4)).Select(_ =>
        {
            var entry = orderable[random.Next(orderable.Count)];
            var required = menu.ModifierGroups.Where(g => entry.ModifierGroupIds.Contains(g.Id) && g.MinSelections > 0).Select(g => g.Options.First().Id);
            return new OrderItemInput { MenuItemId = entry.Id, Quantity = random.Next(1, 3), ModifierOptionIds = required.ToList() };
        }).ToList();

        var order = await SendAsync<OrderDetailDto>(http, waiter, HttpMethod.Post, "api/orders",
            new CreateOrderRequest { TableId = free.Id, GuestCount = random.Next(1, Math.Min(4, Math.Max(1, free.Capacity)) + 1), Items = items, Submit = true }, stats, "submit order", idempotent: true);
        if (order is null)
        {
            return false;
        }

        foreach (var ticket in order.Tickets)
        {
            await SendAsync<object>(http, kitchen, HttpMethod.Post, $"api/kitchen/orders/{ticket.Id}/start", null, stats, "kitchen start");
            await SendAsync<object>(http, kitchen, HttpMethod.Post, $"api/kitchen/orders/{ticket.Id}/ready", null, stats, "kitchen ready");
        }

        await SendAsync<OrderDetailDto>(http, waiter, HttpMethod.Post, $"api/orders/{order.Id}/serve", null, stats, "serve");
        var bill = await SendAsync<BillDetailDto>(http, waiter, HttpMethod.Post, $"api/orders/{order.Id}/request-bill", null, stats, "request bill", idempotent: true);
        if (bill is null)
        {
            return false;
        }

        Interlocked.Increment(ref billsRequested);
        var finalized = await SendAsync<BillDetailDto>(http, cashier, HttpMethod.Post, $"api/billing/{bill.Id}/finalize",
            new BillActionRequest { RowVersion = bill.RowVersion }, stats, "finalize");
        if (finalized is null)
        {
            return false;
        }

        var paid = await SendAsync<BillDetailDto>(http, cashier, HttpMethod.Post, $"api/billing/{bill.Id}/payments",
            new AddPaymentRequest { PaymentMethodId = 1, Amount = finalized.GrandTotal, RowVersion = finalized.RowVersion }, stats, "payment", idempotent: true);
        if (paid is null)
        {
            return false;
        }

        // Phase 4 (BD-01): a paid group keeps its chairs and table (PaidSeated) until it leaves or Floor.PaidSeatedReleaseMinutes pass;
        // the waiter taps "group left" so the table is free for the next customer (otherwise the 22 demo tables stay busy for 15 minutes).
        var departed = await SendAsync<OrderDetailDto>(http, waiter, HttpMethod.Post, $"api/orders/{order.Id}/departed", null, stats, "group left");
        return departed is not null;
    }
    finally
    {
        tableLocks.TryRemove(free.Id, out _);
    }
}

// Signs the administrator in, changing the password first when the account still has the one an administrator set (the
// server refuses everything else until then). A changed password makes a second sign-in with the old one impossible,
// so call this once per run.
static async Task<string> LoginAdminAsync(HttpClient http, LoadOptions options, string deviceName)
{
    var token = await LoginAsync(http, options.AdminUser, options.AdminPassword, deviceName, DeviceType.Admin);
    using var request = new HttpRequestMessage(HttpMethod.Post, "api/auth/change-password")
    {
        Content = JsonContent.Create(new ChangePasswordRequest { CurrentPassword = options.AdminPassword, NewPassword = options.AdminPassword + "!perf9" }, options: PosJson.Options),
    };
    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
    using var response = await http.SendAsync(request);
    return response.IsSuccessStatusCode
        ? await LoginAsync(http, options.AdminUser, options.AdminPassword + "!perf9", deviceName, DeviceType.Admin)
        : token;
}

static async Task<string> LoginAsync(HttpClient http, string username, string password, string deviceName, DeviceType deviceType)
{
    var login = new LoginRequest { Username = username, Password = password, DeviceName = deviceName, DeviceType = deviceType, MachineName = Environment.MachineName, AppVersion = "loadtest" };
    var response = await http.PostAsJsonAsync("api/auth/login", login, PosJson.Options);
    var body = await response.Content.ReadFromJsonAsync<ApiResponse<LoginResponse>>(PosJson.Options);
    return body?.Data?.AccessToken ?? throw new InvalidOperationException($"Login of {username} failed: {body?.Message}");
}

static Task<T?> GetAsync<T>(HttpClient http, string token, string url, Stats stats, string step) =>
    SendAsync<T>(http, token, HttpMethod.Get, url, null, stats, step);

static async Task<T?> SendAsync<T>(HttpClient http, string token, HttpMethod method, string url, object? body, Stats stats, string step, bool idempotent = false)
{
    using var request = new HttpRequestMessage(method, url);
    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
    if (idempotent)
    {
        request.Headers.Add(PosHeaders.IdempotencyKey, Guid.NewGuid().ToString());
    }

    if (body is not null)
    {
        request.Content = JsonContent.Create(body, options: PosJson.Options);
    }

    var watch = Stopwatch.StartNew();
    using var response = await http.SendAsync(request);
    var envelope = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(PosJson.Options);
    watch.Stop();
    stats.Record(step, watch.Elapsed.TotalMilliseconds);
    stats.RecordServerTiming(step, response);

    if (response.IsSuccessStatusCode && envelope?.Success == true)
    {
        return envelope.Data;
    }

    // Two waiters reaching for the same table is normal in a busy restaurant, not a failure.
    var code = envelope?.Errors.FirstOrDefault()?.Code;
    if (response.StatusCode == HttpStatusCode.Conflict && code is ErrorCodes.TableNotAvailable or ErrorCodes.ConcurrencyConflict)
    {
        stats.Conflict(step);
    }
    else
    {
        stats.Error(step, $"{(int)response.StatusCode} {code}: {envelope?.Message}");
    }

    return default;
}

// --profile small|medium|large|stress sets tables and concurrent devices (10/5, 30/15, 60/30, 100/50); --clients,
// --seed-tables and --seed-menu override. --seed-* top the rehearsal database up to that TOTAL of tables / menu items (the demo
// data counts) before the run.
// --out <file.json> writes the machine-readable result; --label names the run in it.
internal sealed record LoadOptions(
    Uri Api, int Clients, TimeSpan Duration, double P95Ms, string Waiter, string Kitchen, string Cashier, string Password,
    string Profile, int SeedTables, int SeedMenu, string? Out, string Label, string AdminUser, string AdminPassword, string Machine, int ThinkMs)
{
    private static readonly Dictionary<string, (int Tables, int Clients)> Profiles = new(StringComparer.OrdinalIgnoreCase)
    {
        ["small"] = (10, 5), ["medium"] = (30, 15), ["large"] = (60, 30), ["stress"] = (100, 50),
    };

    public static LoadOptions Parse(string[] args)
    {
        string? Raw(string name)
        {
            var index = Array.IndexOf(args, "--" + name);
            return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
        }

        string Value(string name, string fallback) => Raw(name) ?? fallback;
        int Number(string name, int fallback) => int.Parse(Value(name, fallback.ToString(CultureInfo.InvariantCulture)), CultureInfo.InvariantCulture);

        var profile = Value("profile", "custom");
        var preset = Profiles.TryGetValue(profile, out var p) ? p : (Tables: 0, Clients: 20);
        var api = Value("api", "http://localhost:5000");
        return new LoadOptions(
            new Uri(api.EndsWith('/') ? api : api + "/"),
            Number("clients", preset.Clients),
            TimeSpan.FromMinutes(double.Parse(Value("minutes", "10"), CultureInfo.InvariantCulture)),
            double.Parse(Value("p95", "300"), CultureInfo.InvariantCulture),
            Value("waiter", "waiter1"),
            Value("kitchen", "kitchen1"),
            Value("cashier", "cashier1"),
            Value("password", "Pass@123"),
            profile,
            Number("seed-tables", preset.Tables),
            Number("seed-menu", 0),
            Raw("out"),
            Value("label", profile),
            Value("admin", "admin"),
            Value("admin-password", "Admin@123"),
            Value("machine", "unspecified"),
            Number("think-ms", 0));
    }
}

internal sealed class Stats
{
    private readonly ConcurrentDictionary<string, ConcurrentBag<double>> _timings = new();
    private readonly ConcurrentDictionary<string, ConcurrentBag<double>> _serverTotals = new();
    private readonly ConcurrentDictionary<string, ConcurrentBag<double>> _serverDb = new();
    private readonly ConcurrentDictionary<string, int> _conflicts = new();
    private readonly ConcurrentDictionary<string, int> _errors = new();
    private readonly ConcurrentQueue<string> _firstErrors = new();

    public void Record(string step, double milliseconds) => _timings.GetOrAdd(step, _ => new()).Add(milliseconds);

    // Phase 16 gap: the API (Development only) answers with Server-Timing: total;dur=..., db;dur=...;desc="N queries". Split the client time into
    // server total and database time per step so a slow step shows whether the database or the rest of the request is to blame.
    public void RecordServerTiming(string step, HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues("Server-Timing", out var values))
        {
            return;
        }

        foreach (var metric in string.Join(",", values).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = metric.Split(';', StringSplitOptions.TrimEntries);
            var duration = parts.FirstOrDefault(p => p.StartsWith("dur=", StringComparison.Ordinal));
            if (duration is null || !double.TryParse(duration.AsSpan(4), NumberStyles.Float, CultureInfo.InvariantCulture, out var ms))
            {
                continue;
            }

            if (parts[0] == "total")
            {
                _serverTotals.GetOrAdd(step, _ => new()).Add(ms);
            }
            else if (parts[0] == "db")
            {
                _serverDb.GetOrAdd(step, _ => new()).Add(ms);
            }
        }
    }

    private static double? P95Of(ConcurrentDictionary<string, ConcurrentBag<double>> source, string step)
    {
        if (!source.TryGetValue(step, out var bag) || bag.IsEmpty)
        {
            return null;
        }

        var sorted = bag.Order().ToArray();
        return Math.Round(sorted[Math.Min(sorted.Length - 1, (int)Math.Ceiling(0.95 * sorted.Length) - 1)], 1);
    }

    public void Conflict(string step) => _conflicts.AddOrUpdate(step, 1, (_, n) => n + 1);

    public void Error(string step, string message)
    {
        _errors.AddOrUpdate(step, 1, (_, n) => n + 1);
        if (_firstErrors.Count < 10)
        {
            _firstErrors.Enqueue($"{step}: {message}");
        }
    }

    // One row per step: the numbers the baseline document and the JSON result are made of.
    public IReadOnlyList<StepResult> Rows() => _timings.OrderBy(t => t.Key, StringComparer.Ordinal).Select(t =>
    {
        var sorted = t.Value.Order().ToArray();
        double Percentile(double p) => sorted[Math.Min(sorted.Length - 1, (int)Math.Ceiling(p * sorted.Length) - 1)];
        return new StepResult(t.Key, sorted.Length, Math.Round(Percentile(0.5), 1), Math.Round(Percentile(0.95), 1), Math.Round(Percentile(0.99), 1),
            Math.Round(sorted[^1], 1), _conflicts.GetValueOrDefault(t.Key), _errors.GetValueOrDefault(t.Key), P95Of(_serverTotals, t.Key), P95Of(_serverDb, t.Key));
    }).ToList();

    public int TotalErrors => _errors.Values.Sum();

    public IReadOnlyList<string> FirstErrors => _firstErrors.ToList();

    public string Report(int cycles, int billsRequested, int billEvents, double p95Budget, out bool passed)
    {
        var lines = new List<string> { string.Empty, $"{"step",-14} {"calls",7} {"p50 ms",8} {"p95 ms",8} {"p99 ms",8} {"max ms",8} {"conflicts",9} {"errors",7}" };
        passed = _errors.IsEmpty;
        foreach (var row in Rows())
        {
            passed &= row.P95 <= p95Budget;
            lines.Add($"{row.Step,-14} {row.Calls,7} {row.P50,8:N0} {row.P95,8:N0} {row.P99,8:N0} {row.Max,8:N0} {row.Conflicts,9} {row.Errors,7}"
                + (row.P95 > p95Budget ? "  <-- over budget" : string.Empty));
            if (row.ServerP95 is { } server)
            {
                lines.Add($"{string.Empty,-14}   server p95 {server,6:N0} ms, database p95 {row.DbP95 ?? 0,6:N0} ms");
            }
        }

        lines.Add(string.Empty);
        lines.Add($"Completed cycles (order to payment): {cycles}");
        lines.Add($"BillRequested events received by the cashier hub: {billEvents} of {billsRequested}");
        lines.AddRange(_firstErrors.Select(e => "ERROR " + e));
        passed &= billEvents >= billsRequested;
        lines.Add(passed ? $"PASS: every p95 within {p95Budget} ms, no errors, every event delivered." : "FAIL");
        return string.Join(Environment.NewLine, lines);
    }
}

internal sealed record StepResult(string Step, int Calls, double P50, double P95, double P99, double Max, int Conflicts, int Errors, double? ServerP95 = null, double? DbP95 = null);

// One endpoint measured alone, sequentially: the first call after the API started (cold: JIT, caches, connection pool)
// against the next calls (warm), so the two are never mixed (spec 22.1).
internal sealed record ProbeResult(string Name, double ColdMs, double WarmP50, double WarmP95, int WarmCalls, int Failures, string? FirstFailure = null);

internal sealed record RunResult(
    string Label, string Profile, int Clients, double Minutes, DateTime StartedUtc, string Machine, int LogicalCores, string Os, string Runtime,
    int Tables, int MenuItems, IReadOnlyList<ProbeResult> Probes, IReadOnlyList<StepResult> Steps, int Cycles, double CyclesPerMinute,
    int TotalCalls, double CallsPerSecond, int Errors, double ErrorRatePercent, IReadOnlyList<string> FirstErrors, int ThinkMs);

// Tops a rehearsal database up with tables and menu items so a profile has a realistic size (spec 22.7). Run it against a
// fresh database: codes are fixed, so a second run on the same database skips what already exists.
internal static class Seeder
{
    // The first refusal, so a run that seeded nothing can say why.
    public static string? FirstFailure { get; private set; }

    public static async Task<(int Tables, int MenuItems)> RunAsync(HttpClient http, string adminToken, LoadOptions options)
    {
        var existingTables = (await GetAsync<List<JsonElement>>(http, adminToken, "api/sections"))?.Sum(s => s.TryGetProperty("tableCount", out var n) ? n.GetInt32() : 0) ?? 0;
        var tables = existingTables;
        if (options.SeedTables > existingTables)
        {
            var section = await PostAsync<JsonElement>(http, adminToken, "api/sections", new CreateSectionRequest { Name = "Load test floor", SortOrder = 99 });
            if (section.ValueKind != JsonValueKind.Undefined)
            {
                var sectionId = section.GetProperty("id").GetInt32();
                for (var i = 1; i <= options.SeedTables - existingTables; i++)
                {
                    var created = await PostAsync<JsonElement>(http, adminToken, "api/tables", new CreateTableRequest { Code = $"L{i:000}", SectionId = sectionId, Capacity = 4 });
                    tables += created.ValueKind != JsonValueKind.Undefined ? 1 : 0;
                }
            }
        }

        var existingItems = (await GetAsync<List<JsonElement>>(http, adminToken, "api/menu-items"))?.Count ?? 0;
        var items = existingItems;
        if (options.SeedMenu > existingItems)
        {
            var category = await PostAsync<JsonElement>(http, adminToken, "api/categories", new CreateCategoryRequest { Name = "Load test menu", SortOrder = 99 });
            var stations = await GetAsync<List<JsonElement>>(http, adminToken, "api/stations");
            if (category.ValueKind != JsonValueKind.Undefined && stations is { Count: > 0 })
            {
                var (categoryId, stationId) = (category.GetProperty("id").GetInt32(), stations[0].GetProperty("id").GetInt32());
                for (var i = 1; i <= options.SeedMenu - existingItems; i++)
                {
                    var created = await PostAsync<JsonElement>(http, adminToken, "api/menu-items", new CreateMenuItemRequest
                    {
                        CategoryId = categoryId, Name = $"Perf Item {i:0000}", Code = $"PF{i:0000}", Price = 40 + (i % 160), PreparationStationId = stationId, SortOrder = i,
                    });
                    items += created.ValueKind != JsonValueKind.Undefined ? 1 : 0;
                }
            }
        }

        return (tables, items);
    }

    private static async Task<T?> PostAsync<T>(HttpClient http, string token, string url, object body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body, options: PosJson.Options) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await http.SendAsync(request);
        var envelope = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(PosJson.Options);
        if (response.IsSuccessStatusCode && envelope?.Success == true)
        {
            return envelope.Data;
        }

        FirstFailure ??= $"POST {url} -> {(int)response.StatusCode} {envelope?.Errors.FirstOrDefault()?.Code}: {envelope?.Message}";
        return default;
    }

    private static async Task<T?> GetAsync<T>(HttpClient http, string token, string url)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await http.SendAsync(request);
        var envelope = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(PosJson.Options);
        return response.IsSuccessStatusCode && envelope?.Success == true ? envelope.Data : default;
    }
}

internal static class Probe
{
    private const int WarmCalls = 20;
    private const int LoginWarmCalls = 3; // the login rate limiter refuses more than about ten attempts a minute

    // First call of each endpoint in this process (cold), then sequential warm calls, one client, no other load.
    public static async Task<IReadOnlyList<ProbeResult>> RunAsync(HttpClient http, string waiter, string kitchen, string admin, LoadOptions options)
    {
        var results = new List<ProbeResult>
        {
            await MeasureAsync("login", LoginWarmCalls, async () =>
            {
                using var response = await http.PostAsJsonAsync("api/auth/login", new LoginRequest
                {
                    Username = options.Waiter, Password = options.Password, DeviceName = "LOADTEST-PROBE-" + Guid.NewGuid().ToString("N")[..6],
                    DeviceType = DeviceType.Waiter, MachineName = "loadtest", AppVersion = "loadtest",
                }, PosJson.Options);
                return response.IsSuccessStatusCode ? null : $"{(int)response.StatusCode}";
            }),
        };
        foreach (var (name, token, url) in new[]
        {
            ("menu", waiter, "api/menu"), ("table map", waiter, "api/tables"), ("active orders", waiter, "api/orders/active"),
            ("kitchen board", kitchen, "api/kitchen/orders"), ("dashboard", admin, "api/reports/dashboard"),
        })
        {
            results.Add(await MeasureAsync(name, WarmCalls, async () =>
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                using var response = await http.SendAsync(request);
                await response.Content.ReadAsByteArrayAsync();
                return response.IsSuccessStatusCode ? null : $"{(int)response.StatusCode} {url}";
            }));
        }

        return results;
    }

    // call returns null when it worked, else a short description of the refusal.
    private static async Task<ProbeResult> MeasureAsync(string name, int warmCalls, Func<Task<string?>> call)
    {
        var failures = 0;
        string? firstFailure = null;
        async Task<double> TimedAsync()
        {
            var watch = Stopwatch.StartNew();
            var failure = await call();
            watch.Stop();
            if (failure is not null)
            {
                failures++;
                firstFailure ??= failure;
            }

            return watch.Elapsed.TotalMilliseconds;
        }

        var cold = await TimedAsync();
        var warm = new List<double>();
        for (var i = 0; i < warmCalls; i++)
        {
            warm.Add(await TimedAsync());
        }

        var sorted = warm.Order().ToArray();
        return new ProbeResult(name, Math.Round(cold, 1), Math.Round(sorted[sorted.Length / 2], 1),
            Math.Round(sorted[(int)Math.Ceiling(0.95 * sorted.Length) - 1], 1), warmCalls, failures, firstFailure);
    }
}
