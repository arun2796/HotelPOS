using System.Net;
using System.Net.Http.Json;
using HotelPOS.Api.Tests.Support;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;

namespace HotelPOS.Api.Tests;

// Final gap closure (FLR-002 remainder, owner decision BD-29/BD-30): the keypad Occupy route seats a party on real chairs, and
// no timer in the API host frees the chairs of a party that has ordered or paid. Every test makes its own table.
public class FloorSeatingApiTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _factory;

    public FloorSeatingApiTests(ApiFactory factory)
    {
        _factory = factory;
    }

    private async Task<TableDto> NewTableAsync(string code, int capacity)
    {
        var manager = await _factory.CreateAuthenticatedClientAsync("manager1", ApiFactory.DemoPassword);
        var section = (await (await manager.GetAsync("/api/sections")).ReadEnvelopeAsync<List<SectionDto>>()).Data!.First(s => s.IsActive);
        (await manager.PostAsJsonAsync("/api/tables", new CreateTableRequest { Code = code, SectionId = section.Id, Capacity = capacity }, PosJson.Options))
            .StatusCode.Should().Be(HttpStatusCode.Created);
        return (await (await manager.GetAsync("/api/tables")).ReadEnvelopeAsync<TableMapDto>()).Data!.Sections.SelectMany(s => s.Tables).Single(t => t.Code == code);
    }

    [Fact]
    public async Task OccupyRoute_OnAChairedTable_SeatsTheGuestsOnRealChairs()
    {
        var waiter = await _factory.CreateAuthenticatedClientAsync("waiter1", ApiFactory.DemoPassword);
        var table = await NewTableAsync("FS1", 4);

        var response = await waiter.PostAsJsonAsync($"/api/tables/{table.Id}/occupy", new OccupyTableRequest { GuestCount = 3, RowVersion = table.RowVersion }, PosJson.Options);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var seated = (await response.ReadEnvelopeAsync<TableDto>()).Data!;
        seated.Status.Should().NotBe(TableStatus.Available);
        seated.GuestCount.Should().Be(3);
        seated.CurrentOrderId.Should().NotBeNull("the party is held by a seated order with chairs");
        var chairs = (await (await waiter.GetAsync($"/api/tables/{table.Id}")).ReadEnvelopeAsync<TableDetailDto>()).Data!.Table.Chairs;
        chairs.Count(c => c.Status == ChairStatus.Occupied).Should().Be(3);
        chairs.Where(c => c.Status == ChairStatus.Occupied).Select(c => c.ActiveOrderId).Distinct().Should().ContainSingle();
    }

    [Fact]
    public async Task OccupyRoute_WithMoreGuestsThanChairs_IsRefused_AndSeatsNobody()
    {
        var waiter = await _factory.CreateAuthenticatedClientAsync("waiter1", ApiFactory.DemoPassword);
        var table = await NewTableAsync("FS2", 2);

        var response = await waiter.PostAsJsonAsync($"/api/tables/{table.Id}/occupy", new OccupyTableRequest { GuestCount = 5, RowVersion = table.RowVersion }, PosJson.Options);

        response.StatusCode.Should().NotBe(HttpStatusCode.OK);
        (await response.ReadEnvelopeAsync<object>()).Success.Should().BeFalse();
        (await (await waiter.GetAsync($"/api/tables/{table.Id}")).ReadEnvelopeAsync<TableDetailDto>()).Data!.Table.Status.Should().Be(TableStatus.Available);
    }

    [Fact]
    public void TheApiHost_HasNoTimerThatReleasesPaidChairs()
    {
        typeof(HotelPOS.Api.Common.ApiServiceRegistration).Assembly.GetTypes()
            .Where(t => t.Name.Contains("PaidSeatedRelease", StringComparison.Ordinal))
            .Should().BeEmpty("a paid party leaves only when a person marks it departed (owner decision)");
    }
}
