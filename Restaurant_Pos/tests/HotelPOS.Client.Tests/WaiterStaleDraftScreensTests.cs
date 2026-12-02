using Bunit;
using FluentAssertions;
using HotelPOS.Client.Pages.Waiter;
using HotelPOS.Client.Services;
using HotelPOS.Contracts.Drafts;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace HotelPOS.Client.Tests;

/// <summary>Phase 6 Task 2 (DRF-005): a draft written for an earlier party is never restored into a new party's builder without asking.</summary>
public sealed partial class WaiterScreensTests
{
    private static RouteHandler TableWithStamp(string stamp) => new()
    {
        Respond = r => (r.Method.Method, r.RequestUri!.AbsolutePath) switch
        {
            ("GET", "/api/menu") => Menu,
            ("GET", "/api/tables/5") => new TableDetailDto { Table = new TableDto { Id = 5, Code = "T05", Status = TableStatus.Occupied, GuestCount = 2, OccupancyStamp = stamp } },
            _ => null,
        },
    };

    private static WebDraft LunchDraft(string? stamp, Guid? pendingKey = null) => new()
    {
        Key = DraftKey.DineInNew(Me, 5), TableId = 5, OccupancyStamp = stamp, PendingKey = pendingKey,
        PendingRequest = pendingKey is null ? null : "{}",
        Lines = new[] { DraftLine(20, "Butter Naan") },
    };

    [Fact]
    public async Task DraftFromPreviousParty_IsNotAutoRestored()
    {
        AddPageServices(await WaiterAsync(), TableWithStamp("o2"));
        await SeedDraftAsync(LunchDraft("o1"));

        var page = await RenderBuilderAsyncOnTable5();

        page.Find("[data-testid=stale-draft]").TextContent.Should().Contain("previous party");
        page.FindAll(".banner.info").Should().BeEmpty("the lunch cart was not put into the dinner party's builder");
        (await Services.GetRequiredService<DraftStore>().LoadAsync(DraftKey.DineInNew(Me, 5))).Should().NotBeNull("nothing is thrown away until the waiter says so");
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task ADraftOfThePreviousParty_CanBeDiscarded()
    {
        AddPageServices(await WaiterAsync(), TableWithStamp("o2"));
        await SeedDraftAsync(LunchDraft("o1"));
        var page = await RenderBuilderAsyncOnTable5();

        await page.InvokeAsync(() => page.Find("[data-testid=stale-discard]").Click());

        page.FindAll("[data-testid=stale-draft]").Should().BeEmpty();
        (await Services.GetRequiredService<DraftStore>().LoadAsync(DraftKey.DineInNew(Me, 5))).Should().BeNull();
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task ADraftOfThePreviousParty_CanBeKept_AndThenBelongsToTheNewOne()
    {
        AddPageServices(await WaiterAsync(), TableWithStamp("o2"));
        await SeedDraftAsync(LunchDraft("o1"));
        var page = await RenderBuilderAsyncOnTable5();

        await page.InvokeAsync(() => page.Find("[data-testid=stale-keep]").Click());

        page.FindAll("[data-testid=stale-draft]").Should().BeEmpty();
        page.Find(".banner.info").TextContent.Should().Contain("restored");
        (await Services.GetRequiredService<DraftStore>().LoadAsync(DraftKey.DineInNew(Me, 5)))!.OccupancyStamp.Should().Be("o2");
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task ADraftOfTheSameParty_IsRestoredAsBefore()
    {
        AddPageServices(await WaiterAsync(), TableWithStamp("o1"));
        await SeedDraftAsync(LunchDraft("o1"));

        var page = await RenderBuilderAsyncOnTable5();

        page.FindAll("[data-testid=stale-draft]").Should().BeEmpty();
        page.Find(".banner.info").TextContent.Should().Contain("restored");
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task AnUnconfirmedSend_IsNeverTreatedAsStale()
    {
        AddPageServices(await WaiterAsync(), TableWithStamp("o2"));
        await SeedDraftAsync(LunchDraft("o1", pendingKey: Guid.NewGuid()));

        var page = await RenderBuilderAsyncOnTable5();

        page.FindAll("[data-testid=stale-draft]").Should().BeEmpty("a send that may have reached the kitchen must stay with its key");
        (await Services.GetRequiredService<DraftStore>().LoadAsync(DraftKey.DineInNew(Me, 5)))!.PendingKey.Should().NotBeNull();
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task ANewDraft_RemembersWhichPartyItWasStartedFor()
    {
        AddPageServices(await WaiterAsync(), TableWithStamp("o7"));
        var page = await RenderBuilderAsyncOnTable5();

        await AddButterNaanAsync(page);

        (await Services.GetRequiredService<DraftStore>().LoadAsync(DraftKey.DineInNew(Me, 5)))!.OccupancyStamp.Should().Be("o7");
        await StopRealtimeAsync();
    }
}
