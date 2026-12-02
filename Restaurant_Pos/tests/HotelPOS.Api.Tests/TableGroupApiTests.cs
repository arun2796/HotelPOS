using System.Net;
using System.Net.Http.Json;
using HotelPOS.Api.Tests.Support;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Floor;

namespace HotelPOS.Api.Tests;

// Phase 5 Task 2: the join and merge routes answer with the one rule set. Own tables per test, nothing depends on the demo data.
public class TableGroupApiTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _factory;

    public TableGroupApiTests(ApiFactory factory)
    {
        _factory = factory;
    }

    private async Task<TableDto> NewTableAsync(string code, int capacity)
    {
        var manager = await _factory.CreateAuthenticatedClientAsync("manager1", ApiFactory.DemoPassword);
        var sections = await (await manager.GetAsync("/api/sections")).ReadEnvelopeAsync<List<SectionDto>>();
        (await manager.PostAsJsonAsync("/api/tables", new CreateTableRequest { Code = code, SectionId = sections.Data!.First(s => s.IsActive).Id, Capacity = capacity }, PosJson.Options))
            .StatusCode.Should().Be(HttpStatusCode.Created);
        var map = await (await manager.GetAsync("/api/tables")).ReadEnvelopeAsync<TableMapDto>();
        return map.Data!.Sections.SelectMany(s => s.Tables).Single(t => t.Code == code);
    }

    private static Task<HttpResponseMessage> Post(HttpClient client, string url, object body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body, body.GetType(), options: PosJson.Options) };
        request.Headers.Add(PosHeaders.IdempotencyKey, Guid.NewGuid().ToString());
        return client.SendAsync(request);
    }

    [Fact]
    public async Task Join_OfATableWithOtherGuests_Is409WithTheNamedCode_AndOfTwoFreeTablesIs200()
    {
        var waiter = await _factory.CreateAuthenticatedClientAsync("waiter1", ApiFactory.DemoPassword);
        var a = await NewTableAsync("GJA", 4);
        var b = await NewTableAsync("GJB", 6);
        var c = await NewTableAsync("GJC", 4);
        (await Post(waiter, $"/api/tables/{c.Id}/occupy", new OccupyTableRequest { GuestCount = 2, RowVersion = c.RowVersion })).EnsureSuccessStatusCode();

        var refused = await Post(waiter, "/api/tables/join", new JoinTablesRequest { PrimaryTableId = a.Id, TableIds = new[] { c.Id } });
        var envelope = await refused.ReadEnvelopeAsync<TableJoinDto>();

        refused.StatusCode.Should().Be(HttpStatusCode.Conflict);
        envelope.Errors.Should().Contain(e => e.Code == ErrorCodes.TableHasOtherGuests);

        var joined = await Post(waiter, "/api/tables/join", new JoinTablesRequest { PrimaryTableId = a.Id, TableIds = new[] { b.Id } });
        joined.StatusCode.Should().Be(HttpStatusCode.OK);
        (await joined.ReadEnvelopeAsync<TableJoinDto>()).Data!.TableCodes.Should().Equal("GJA", "GJB");

        // the same join again changes nothing
        (await Post(waiter, "/api/tables/join", new JoinTablesRequest { PrimaryTableId = a.Id, TableIds = new[] { b.Id } })).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task OverridingABookingNeedsAManager_AndAWaiterAsking_IsForbidden()
    {
        var waiter = await _factory.CreateAuthenticatedClientAsync("waiter1", ApiFactory.DemoPassword);
        var a = await NewTableAsync("GJD", 4);
        var b = await NewTableAsync("GJE", 4);

        var refused = await Post(waiter, "/api/tables/join", new JoinTablesRequest { PrimaryTableId = a.Id, TableIds = new[] { b.Id }, OverrideReservation = true });

        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }
}
