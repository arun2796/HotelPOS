using HotelPOS.Contracts.Admin;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Kitchen;
using HotelPOS.Contracts.Menu;
using HotelPOS.Contracts.Realtime;
using HotelPOS.Desktop.Modules.Kitchen;
using HotelPOS.Desktop.Services.Api;
using HotelPOS.Desktop.Services.Menu;
using HotelPOS.Desktop.Services.Ui;
using HotelPOS.Desktop.Tests.Support;
using NSubstitute;

namespace HotelPOS.Desktop.Tests.Kitchen;

public sealed class KitchenDisplayViewModelTests : IDisposable
{
    private static readonly DateTime Now = DateTime.UtcNow;

    private readonly IKitchenApi _api = Substitute.For<IKitchenApi>();
    private readonly FakeRealtimeClient _realtime = new();
    private readonly INotificationRouter _router = Substitute.For<INotificationRouter>();
    private readonly InMemorySettings _settings = InMemorySettings.Configured();
    private readonly KitchenDisplayViewModel _vm;

    public KitchenDisplayViewModelTests()
    {
        var menu = Substitute.For<IMenuApi>();
        menu.GetStationsAsync(Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(ApiResult<List<StationDto>>.Ok(new List<StationDto>
        {
            new() { Id = 1, Name = "Main Kitchen", Code = "MAIN", IsActive = true },
            new() { Id = 2, Name = "Bar", Code = "BAR", IsActive = true },
        }));
        var system = Substitute.For<ISystemApi>();
        system.GetPublicSettingsAsync(Arg.Any<CancellationToken>()).Returns(ApiResult<List<SettingDto>>.Ok(new List<SettingDto>
        {
            new() { Key = SettingKeys.KitchenWarnMinutes, Value = "10" },
            new() { Key = SettingKeys.KitchenLateMinutes, Value = "20" },
        }));
        ReturnsOpen(Ticket(1, KitchenOrderStatus.New), Ticket(2, KitchenOrderStatus.Preparing, minutesAgo: 12));
        _vm = new KitchenDisplayViewModel(_api, menu, Substitute.For<IMenuCache>(), system, _realtime, _settings, _router, Substitute.For<INotificationService>());
    }

    public void Dispose() => _vm.Dispose();

    [Fact]
    public async Task Loading_PlacesTicketsInTheirColumns_WithTimerColours()
    {
        await _vm.OnNavigatedToAsync(null);

        _vm.NewTickets.Select(c => c.Id).Should().Equal(1);
        _vm.PreparingTickets.Select(c => c.Id).Should().Equal(2);
        _vm.NewTickets[0].Urgency.Should().Be(TicketUrgency.Normal);
        _vm.PreparingTickets[0].Urgency.Should().Be(TicketUrgency.Warn);
        _vm.NewHeader.Should().Be("NEW · 1");
    }

    [Fact]
    public void ATicketLine_ReadsThePortionWithTheDish_AndAParcelKeepsBoth()
    {
        var ticket = Ticket(9, KitchenOrderStatus.New) with
        {
            Items = new[]
            {
                new KitchenTicketItemDto { OrderItemId = 1, Name = "Chicken Biryani (Half)", PortionName = "Half", PortionQuantity = 500, PortionUnit = "GM", Quantity = 2 },
                new KitchenTicketItemDto { OrderItemId = 2, Name = "Chicken Biryani (Half) (Parcel)", PortionName = "Half", Quantity = 1, IsParcel = true },
                new KitchenTicketItemDto { OrderItemId = 3, Name = "Butter Naan", Quantity = 3 },
            },
        };

        var card = new TicketCardViewModel(ticket);

        card.Lines.Select(l => l.Text).Should().Equal("2 × Chicken Biryani (Half)", "1 × Chicken Biryani (Half) (Parcel)", "3 × Butter Naan");
    }

    // Phase 5 (MT5): one ticket for a party on joined tables; each line says which table the dish is served at.
    [Fact]
    public void ATicketLine_OfJoinedTables_NamesTheTableTheDishIsServedAt()
    {
        var ticket = Ticket(9, KitchenOrderStatus.New) with
        {
            Items = new[]
            {
                new KitchenTicketItemDto { OrderItemId = 1, Name = "Dosa", Quantity = 4, ServingTableCode = "T01" },
                new KitchenTicketItemDto { OrderItemId = 2, Name = "Idli", Quantity = 6, ServingTableCode = "T02" },
                new KitchenTicketItemDto { OrderItemId = 3, Name = "Tea", Quantity = 1 },
            },
        };

        new TicketCardViewModel(ticket).Lines.Select(l => l.Text).Should().Equal("T01 · 4 × Dosa", "T02 · 6 × Idli", "1 × Tea");
    }

    // FPG-KITCHEN: the order-level cooking note ("no_ice") is on the card of the board; no note, no row.
    [Fact]
    public void ACardShowsTheOrderLevelCookingNote_AndNothingWhenThereIsNone()
    {
        var noted = new TicketCardViewModel(Ticket(1, KitchenOrderStatus.New) with { OrderNotes = "  no_ice " });
        var plain = new TicketCardViewModel(Ticket(2, KitchenOrderStatus.New));

        noted.HasOrderNotes.Should().BeTrue();
        noted.OrderNotesText.Should().Be("Note: no_ice");
        plain.HasOrderNotes.Should().BeFalse();
        plain.OrderNotesText.Should().BeEmpty();
    }

    // The kitchen screen's one-tap "Served": on every Ready card for the kitchen, never on the read-only Admin board.
    [Fact]
    public void Served_IsOfferedOnReadyCards_OnlyWhenTheBoardIsNotReadOnly()
    {
        new TicketCardViewModel(Ticket(1, KitchenOrderStatus.Ready)).ShowServe.Should().BeTrue();
        new TicketCardViewModel(Ticket(2, KitchenOrderStatus.Ready) with { OrderType = OrderType.Takeaway }).ShowServe.Should().BeTrue();
        new TicketCardViewModel(Ticket(3, KitchenOrderStatus.Ready), isReadOnly: true).ShowServe.Should().BeFalse("Admin only monitors");
        new TicketCardViewModel(Ticket(4, KitchenOrderStatus.Preparing)).ShowServe.Should().BeFalse();
    }

    // Takeaway Ready offers ONE primary action: Hand over when the viewer holds kitchen.handover, otherwise Served.
    [Fact]
    public void TakeawayReady_ShowsHandoverInsteadOfServed_AndHonestPickupText()
    {
        var withHandover = new TicketCardViewModel(Ticket(5, KitchenOrderStatus.Ready) with { OrderType = OrderType.Takeaway }, canHandover: true);
        withHandover.ShowHandover.Should().BeTrue();
        withHandover.ShowServe.Should().BeFalse();
        withHandover.WaitingPickupText.Should().Be("Ready — tap Hand over at counter");

        var kitchenOnly = new TicketCardViewModel(Ticket(6, KitchenOrderStatus.Ready) with { OrderType = OrderType.Takeaway });
        kitchenOnly.WaitingPickupText.Should().Be("Ready — tap Served or Hand over at counter");

        new TicketCardViewModel(Ticket(7, KitchenOrderStatus.Ready), isReadOnly: true).WaitingPickupText.Should().Be("Waiting for pickup / handover");
        new TicketCardViewModel(Ticket(8, KitchenOrderStatus.Ready)).StatusText.Should().Be("Ready to hand out");
    }

    [Fact]
    public void TimerColour_FollowsTheWarnAndLateThresholds()
    {
        var card = new TicketCardViewModel(Ticket(9, KitchenOrderStatus.Preparing) with { CreatedAtUtc = Now });

        card.Tick(Now.AddMinutes(9), 10, 20);
        card.Urgency.Should().Be(TicketUrgency.Normal);
        card.Tick(Now.AddMinutes(10), 10, 20);
        card.Urgency.Should().Be(TicketUrgency.Warn);
        card.Tick(Now.AddMinutes(25), 10, 20);
        card.Urgency.Should().Be(TicketUrgency.Late);
        card.ElapsedText.Should().Be("25 min");
    }

    [Fact]
    public async Task ShowPictures_IsOffByDefault_AndTurningItOnLoadsThePicturesAndIsRemembered()
    {
        var menu = Substitute.For<IMenuCache>();
        menu.GetImageFileAsync("/images/menu/biryani.jpg").Returns("C:\\cache\\biryani.jpg");
        var system = Substitute.For<ISystemApi>();
        system.GetPublicSettingsAsync(Arg.Any<CancellationToken>()).Returns(ApiResult<List<SettingDto>>.Ok(new List<SettingDto>()));
        var menuApi = Substitute.For<IMenuApi>();
        menuApi.GetStationsAsync(Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(ApiResult<List<StationDto>>.Ok(new List<StationDto>()));
        ReturnsOpen(Ticket(1, KitchenOrderStatus.New) with
        {
            Items = new[] { new KitchenTicketItemDto { OrderItemId = 1, Name = "Chicken Biryani", Quantity = 2, ImageUrl = "/images/menu/biryani.jpg" } },
        });
        using var vm = new KitchenDisplayViewModel(_api, menuApi, menu, system, _realtime, _settings, _router, Substitute.For<INotificationService>());

        vm.ShowPictures.Should().BeFalse("pictures are off by default on the KDS");
        await vm.OnNavigatedToAsync(null);
        var line = vm.NewTickets.Single().Lines.Single();
        line.ImageUrl.Should().Be("/images/menu/biryani.jpg", "rows carry the image URL");
        line.HasPicture.Should().BeFalse();
        await menu.DidNotReceive().GetImageFileAsync(Arg.Any<string?>());

        vm.ShowPictures = true;
        await WaitUntilAsync(() => line.HasPicture);

        line.ImageFile.Should().Be("C:\\cache\\biryani.jpg");
        _settings.Current.ShowTicketPictures.Should().BeTrue();
        vm.ShowPictures = false;
        line.HasPicture.Should().BeFalse();
        _settings.Current.ShowTicketPictures.Should().BeFalse();
    }

    [Fact]
    public async Task AnUpdateEvent_MovesTheCard_AndADuplicateChangesNothing()
    {
        await _vm.OnNavigatedToAsync(null);
        _api.GetAsync(1, Arg.Any<CancellationToken>()).Returns(ApiResult<KitchenTicketDto>.Ok(Ticket(1, KitchenOrderStatus.Ready)));
        var change = new KitchenTicketUpdatedEvent { TicketId = 1, StationId = 1, Status = KitchenOrderStatus.Ready };

        _realtime.Publish(HubEvents.KitchenTicketUpdated, change);
        _realtime.Publish(HubEvents.KitchenTicketUpdated, change);
        await WaitUntilAsync(() => _vm.ReadyTickets.Count == 1);

        _vm.NewTickets.Should().BeEmpty();
        _vm.ReadyTickets.Should().ContainSingle().Which.Id.Should().Be(1);
        _vm.AllCards.Should().HaveCount(2);
    }

    [Fact]
    public async Task ANewTicket_AppearsOnce_AndCompletedTicketsLeaveTheBoard()
    {
        await _vm.OnNavigatedToAsync(null);
        _api.GetAsync(3, Arg.Any<CancellationToken>()).Returns(ApiResult<KitchenTicketDto>.Ok(Ticket(3, KitchenOrderStatus.New)));
        _api.GetAsync(2, Arg.Any<CancellationToken>()).Returns(ApiResult<KitchenTicketDto>.Ok(Ticket(2, KitchenOrderStatus.Completed)));

        _realtime.Publish(HubEvents.KitchenTicketCreated, new KitchenTicketCreatedEvent { TicketId = 3, StationId = 1 });
        _realtime.Publish(HubEvents.KitchenTicketCreated, new KitchenTicketCreatedEvent { TicketId = 3, StationId = 1 });
        _realtime.Publish(HubEvents.KitchenTicketUpdated, new KitchenTicketUpdatedEvent { TicketId = 2, StationId = 1 });
        await WaitUntilAsync(() => _vm.NewTickets.Count == 2 && _vm.PreparingTickets.Count == 0);

        _vm.NewTickets.Select(c => c.Id).Should().Equal(1, 3);
        _vm.NewTickets[1].IsHighlighted.Should().BeTrue();
    }

    [Fact]
    public async Task ATicketThatCrossesTheLateThreshold_RaisesTicketDelayedOnce_ButOneAlreadyLateOnLoadStaysQuiet()
    {
        ReturnsOpen(Ticket(5, KitchenOrderStatus.Preparing, minutesAgo: 25), Ticket(6, KitchenOrderStatus.Preparing, minutesAgo: 12));
        await _vm.OnNavigatedToAsync(null);
        _vm.TickCards();
        _router.DidNotReceiveWithAnyArgs().TicketDelayed(default, default!, default!);

        // Ticket 6 was amber; pretend the clock moved on until it is late.
        var card = _vm.PreparingTickets.Single(c => c.Id == 6);
        card.Urgency = TicketUrgency.Warn;
        card.Ticket = card.Ticket with { CreatedAtUtc = Now.AddMinutes(-21) };
        _vm.TickCards();
        _vm.TickCards();

        _router.Received(1).TicketDelayed(6, Arg.Any<string>(), Arg.Any<string>());
    }

    [Fact]
    public async Task ChoosingAStation_IsRemembered_JoinsItOnTheHub_AndIgnoresOtherStations()
    {
        await _vm.OnNavigatedToAsync(null);

        _vm.SelectedStation = _vm.Stations.Single(s => s.Name == "Bar");
        _realtime.Publish(HubEvents.KitchenTicketCreated, new KitchenTicketCreatedEvent { TicketId = 7, StationId = 1 });

        _settings.Current.StationId.Should().Be(2);
        _realtime.StationId.Should().Be(2);
        await _api.Received().GetOpenAsync(2, Arg.Any<CancellationToken>());
        await _api.DidNotReceive().GetAsync(7, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Refresh_ReplacesTheBoardWithTheServersState()
    {
        await _vm.OnNavigatedToAsync(null);
        ReturnsOpen(Ticket(5, KitchenOrderStatus.Ready));

        await _vm.RefreshAsync();

        _vm.AllCards.Select(c => c.Id).Should().Equal(5);
        _vm.ReadyTickets.Should().ContainSingle();
    }

    private void ReturnsOpen(params KitchenTicketDto[] tickets) =>
        _api.GetOpenAsync(Arg.Any<int?>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult<KitchenTicketListDto>.Ok(new KitchenTicketListDto { Tickets = tickets, ServerTimeUtc = DateTime.UtcNow }));

    private static KitchenTicketDto Ticket(int id, KitchenOrderStatus status, int minutesAgo = 1) => new()
    {
        Id = id,
        TicketNumber = $"10{id:00}-1",
        TableCode = "T0" + id,
        StationId = 1,
        Status = status,
        CreatedAtUtc = Now.AddMinutes(-minutesAgo).AddSeconds(id),
        Items = new[] { new KitchenTicketItemDto { OrderItemId = id, Name = "Chicken Biryani", Quantity = 2 } },
    };

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 50 && !condition(); i++)
        {
            await Task.Delay(20);
        }

        condition().Should().BeTrue();
    }
}
