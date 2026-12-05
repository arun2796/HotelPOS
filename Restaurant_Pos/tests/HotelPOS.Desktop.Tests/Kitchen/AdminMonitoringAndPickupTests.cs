using FluentAssertions;
using HotelPOS.Contracts.Auth;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Kitchen;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Realtime;
using HotelPOS.Contracts.Security;
using HotelPOS.Contracts.Users;
using HotelPOS.Desktop.Modules.Kitchen;
using HotelPOS.Desktop.Modules.Tables;
using HotelPOS.Desktop.Services.Api;
using HotelPOS.Desktop.Services.Auth;
using HotelPOS.Desktop.Services.Configuration;
using HotelPOS.Desktop.Services.Menu;
using HotelPOS.Desktop.Services.Navigation;
using HotelPOS.Desktop.Services.Orders;
using HotelPOS.Desktop.Services.Realtime;
using HotelPOS.Desktop.Services.Ui;
using NSubstitute;
using Xunit;

namespace HotelPOS.Desktop.Tests.Kitchen;

public sealed class AdminMonitoringAndPickupTests
{
    private static KitchenTicketDto Ticket(int id, KitchenOrderStatus status) => new()
    {
        Id = id,
        TicketNumber = $"TKT-{id:000}",
        OrderId = 10 + id,
        OrderNumber = 100 + id,
        BatchNumber = 1,
        TableCode = $"T0{id}",
        WaiterName = "Asha",
        StationId = 1,
        StationCode = "MAIN",
        Status = status,
        CreatedAtUtc = DateTime.UtcNow.AddMinutes(-5),
        ReadyAtUtc = status == KitchenOrderStatus.Ready ? DateTime.UtcNow.AddMinutes(-1) : null,
        CompletedAtUtc = status == KitchenOrderStatus.Completed ? DateTime.UtcNow : null,
    };

    private static KitchenDisplayViewModel CreateKds(
        IKitchenApi api,
        IAuthSession? session,
        DeviceType deviceType = DeviceType.Admin,
        IRealtimeClient? realtime = null)
    {
        var menuApi = Substitute.For<IMenuApi>();
        menuApi.GetStationsAsync(false, Arg.Any<CancellationToken>())
            .Returns(ApiResult<List<Contracts.Menu.StationDto>>.Ok(new()));
        var sysApi = Substitute.For<ISystemApi>();
        sysApi.GetPublicSettingsAsync(Arg.Any<CancellationToken>())
            .Returns(ApiResult<List<Contracts.Admin.SettingDto>>.Ok(new()));
        var settings = Substitute.For<IClientSettingsService>();
        settings.Current.Returns(new ClientSettings { DeviceType = deviceType });
        var rt = realtime ?? Substitute.For<IRealtimeClient>();
        rt.Subscribe<KitchenTicketCreatedEvent>(Arg.Any<string>(), Arg.Any<Action<KitchenTicketCreatedEvent>>()).Returns(Substitute.For<IDisposable>());
        rt.Subscribe<KitchenTicketUpdatedEvent>(Arg.Any<string>(), Arg.Any<Action<KitchenTicketUpdatedEvent>>()).Returns(Substitute.For<IDisposable>());
        rt.Subscribe<MenuChangedEvent>(Arg.Any<string>(), Arg.Any<Action<MenuChangedEvent>>()).Returns(Substitute.For<IDisposable>());

        return new KitchenDisplayViewModel(
            api,
            menuApi,
            Substitute.For<IMenuCache>(),
            sysApi,
            rt,
            settings,
            Substitute.For<INotificationRouter>(),
            Substitute.For<INotificationService>(),
            session);
    }

    [Fact]
    public async Task AdminSession_IsReadOnlyMonitoring_WithNoMutationActions()
    {
        var api = Substitute.For<IKitchenApi>();
        api.GetOpenAsync(Arg.Any<int?>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult<KitchenTicketListDto>.Ok(new KitchenTicketListDto
            {
                ServerTimeUtc = DateTime.UtcNow,
                Tickets = new[]
                {
                    Ticket(1, KitchenOrderStatus.New),
                    Ticket(2, KitchenOrderStatus.Preparing),
                    Ticket(3, KitchenOrderStatus.Ready),
                },
            }));
        api.GetCompletedAsync(null, Arg.Any<CancellationToken>())
            .Returns(ApiResult<KitchenTicketListDto>.Ok(new KitchenTicketListDto
            {
                ServerTimeUtc = DateTime.UtcNow,
                Tickets = new[] { Ticket(4, KitchenOrderStatus.Completed) },
            }));

        var session = Substitute.For<IAuthSession>();
        session.User.Returns(new CurrentUserDto
        {
            Id = 1,
            Username = "admin",
            DisplayName = "Owner",
            Roles = new[] { Roles.Admin },
            Permissions = new[] { Permissions.KitchenView },
        });

        using var vm = CreateKds(api, session, DeviceType.Admin);
        await vm.OnNavigatedToAsync(null);

        vm.IsReadOnlyMonitoring.Should().BeTrue();
        vm.CanMutateTickets.Should().BeFalse();
        vm.NewTickets.Should().ContainSingle();
        vm.PreparingTickets.Should().ContainSingle();
        vm.ReadyTickets.Should().ContainSingle();
        vm.PickedTickets.Should().ContainSingle();
        vm.PickedTickets[0].StatusText.Should().Be("Picked");

        foreach (var card in vm.AllCards)
        {
            card.IsReadOnly.Should().BeTrue();
            card.ShowAccept.Should().BeFalse();
            card.ShowReady.Should().BeFalse();
            card.ShowDone.Should().BeFalse();
            card.ShowRecall.Should().BeFalse();
            vm.AcceptCommand.CanExecute(card).Should().BeFalse();
            vm.ReadyCommand.CanExecute(card).Should().BeFalse();
            vm.RecallCommand.CanExecute(card).Should().BeFalse();
        }

        await vm.AcceptCommand.ExecuteAsync(vm.NewTickets[0]);
        await api.DidNotReceive().ActAsync(Arg.Any<int>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public void MultiRoleAdminAndKitchen_IsReadOnlyOnAdminDevice_AndOperableOnKitchenDevice()
    {
        var api = Substitute.For<IKitchenApi>();
        var session = Substitute.For<IAuthSession>();
        session.User.Returns(new CurrentUserDto
        {
            Id = 2,
            Username = "ownerchef",
            DisplayName = "Owner Chef",
            Roles = new[] { Roles.Admin, Roles.Kitchen },
            Permissions = new[] { Permissions.KitchenView, Permissions.KitchenOperate },
        });

        using var adminTerminal = CreateKds(api, session, DeviceType.Admin);
        adminTerminal.IsReadOnlyMonitoring.Should().BeTrue();

        using var kitchenTerminal = CreateKds(api, session, DeviceType.Kitchen);
        kitchenTerminal.IsReadOnlyMonitoring.Should().BeFalse();
        kitchenTerminal.CanMutateTickets.Should().BeTrue();
    }

    [Fact]
    public async Task KitchenSession_AcceptMovesToStart_ReadyShowsWaitingPickup_AndNoDoneButton()
    {
        var api = Substitute.For<IKitchenApi>();
        api.GetOpenAsync(Arg.Any<int?>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult<KitchenTicketListDto>.Ok(new KitchenTicketListDto
            {
                ServerTimeUtc = DateTime.UtcNow,
                Tickets = new[] { Ticket(1, KitchenOrderStatus.New), Ticket(2, KitchenOrderStatus.Ready) },
            }));
        api.ActAsync(1, KitchenActions.Start, Arg.Any<CancellationToken>())
            .Returns(ApiResult<KitchenTicketDto>.Ok(Ticket(1, KitchenOrderStatus.Preparing)));

        var session = Substitute.For<IAuthSession>();
        session.User.Returns(new CurrentUserDto
        {
            Id = 3,
            Username = "cook",
            DisplayName = "Cook",
            Roles = new[] { Roles.Kitchen },
            Permissions = new[] { Permissions.KitchenView, Permissions.KitchenOperate },
        });

        using var vm = CreateKds(api, session, DeviceType.Kitchen);
        await vm.OnNavigatedToAsync(null);

        var newCard = vm.NewTickets.Single();
        newCard.ShowAccept.Should().BeTrue();

        var readyCard = vm.ReadyTickets.Single();
        readyCard.ShowDone.Should().BeFalse();
        readyCard.ShowWaitingForPickup.Should().BeTrue();
        readyCard.WaitingPickupText.Should().Be("Ready — tap Served when handed out, or waiter picks up");

        await vm.AcceptCommand.ExecuteAsync(newCard);
        await api.Received(1).ActAsync(1, KitchenActions.Start, Arg.Any<CancellationToken>());
        vm.PreparingTickets.Should().ContainSingle(t => t.Id == 1);
    }

    // KIT-009 / KT1: Accept is the only step before cooking, so there is no Start button; a ticket persisted as Accepted is cooking.
    [Fact]
    public async Task KitchenBoard_HasNoStartButton_AndShowsAcceptedInPreparing()
    {
        var api = Substitute.For<IKitchenApi>();
        api.GetOpenAsync(Arg.Any<int?>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult<KitchenTicketListDto>.Ok(new KitchenTicketListDto
            {
                ServerTimeUtc = DateTime.UtcNow,
                Tickets = new[] { Ticket(1, KitchenOrderStatus.New), Ticket(2, KitchenOrderStatus.Accepted) },
            }));
        api.ActAsync(2, KitchenActions.Ready, Arg.Any<CancellationToken>())
            .Returns(ApiResult<KitchenTicketDto>.Ok(Ticket(2, KitchenOrderStatus.Ready)));
        var session = Substitute.For<IAuthSession>();
        session.User.Returns(new CurrentUserDto
        {
            Id = 3,
            Username = "cook",
            DisplayName = "Cook",
            Roles = new[] { Roles.Kitchen },
            Permissions = new[] { Permissions.KitchenView, Permissions.KitchenOperate },
        });

        using var vm = CreateKds(api, session, DeviceType.Kitchen);
        await vm.OnNavigatedToAsync(null);

        vm.NewTickets.Select(c => c.Id).Should().Equal(1);
        vm.PreparingTickets.Select(c => c.Id).Should().Equal(2);
        var legacy = vm.PreparingTickets.Single();
        legacy.ShowReady.Should().BeTrue();
        legacy.ShowAccept.Should().BeFalse();
        typeof(TicketCardViewModel).GetProperty("ShowStart").Should().BeNull("there is no separate Start step any more");
        typeof(KitchenDisplayViewModel).GetProperty("StartCommand").Should().BeNull();

        await vm.ReadyCommand.ExecuteAsync(legacy);
        await api.Received(1).ActAsync(2, KitchenActions.Ready, Arg.Any<CancellationToken>());
    }

    // KIT-009: the server only lets a waiter or a manager confirm pickup, so a cashier is not offered the button.
    [Fact]
    public async Task TableDetails_ConfirmPickup_IsNotOfferedToARoleTheServerRejects()
    {
        var ordersApi = Substitute.For<IOrdersApi>();
        ordersApi.GetAsync(11, Arg.Any<CancellationToken>())
            .Returns(ApiResult<OrderDetailDto>.Ok(new OrderDetailDto
            {
                Id = 11,
                OrderNumber = 101,
                TableId = 1,
                TableCode = "T01",
                Status = OrderStatus.Ready,
                Tickets = new[]
                {
                    new OrderTicketDto { Id = 55, TicketNumber = "TKT-055", BatchNumber = 1, StationCode = "MAIN", Status = KitchenOrderStatus.Ready },
                },
                Items = Array.Empty<OrderItemDto>(),
            }));
        var vm = new TableDetailsViewModel(
            Substitute.For<IFloorApi>(),
            ordersApi,
            Substitute.For<ILocalDraftStore>(),
            Substitute.For<INavigationService>(),
            Substitute.For<IDialogService>(),
            Substitute.For<INotificationService>(),
            _ => { },
            () => Task.CompletedTask,
            canTakeOrders: true,
            isCashier: true,
            canConfirmPickup: false);

        vm.Show(new TableTileViewModel(new TableDto { Id = 1, Code = "T01", Status = TableStatus.Ready, CurrentOrderId = 11 }, DateTime.UtcNow));
        await Task.Delay(50);

        var row = vm.Tickets.Single();
        row.IsWaitingForPickup.Should().BeTrue();
        row.CanConfirmPickup.Should().BeFalse();
        await vm.ConfirmPickupCommand.ExecuteAsync(row);
        await ordersApi.DidNotReceive().ConfirmTicketPickupAsync(Arg.Any<int>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task WaiterTableDetails_ShowsWaitingForPickup_AndConfirmsPickupPerTicket()
    {
        var ordersApi = Substitute.For<IOrdersApi>();
        ordersApi.GetAsync(11, Arg.Any<CancellationToken>())
            .Returns(ApiResult<OrderDetailDto>.Ok(new OrderDetailDto
            {
                Id = 11,
                OrderNumber = 101,
                TableId = 1,
                TableCode = "T01",
                Status = OrderStatus.Ready,
                Tickets = new[]
                {
                    new OrderTicketDto { Id = 55, TicketNumber = "TKT-055", BatchNumber = 1, StationCode = "MAIN", Status = KitchenOrderStatus.Ready, SeatCode = "A" },
                },
                Items = Array.Empty<OrderItemDto>(),
            }));
        ordersApi.ConfirmTicketPickupAsync(55, Arg.Any<CancellationToken>())
            .Returns(ApiResult<KitchenTicketDto>.Ok(Ticket(55, KitchenOrderStatus.Completed)));

        var vm = new TableDetailsViewModel(
            Substitute.For<IFloorApi>(),
            ordersApi,
            Substitute.For<ILocalDraftStore>(),
            Substitute.For<INavigationService>(),
            Substitute.For<IDialogService>(),
            Substitute.For<INotificationService>(),
            _ => { },
            () => Task.CompletedTask,
            canTakeOrders: true);

        vm.Show(new TableTileViewModel(new TableDto
        {
            Id = 1,
            Code = "T01",
            Status = TableStatus.Ready,
            CurrentOrderId = 11,
        }, DateTime.UtcNow));

        await Task.Delay(50);

        vm.HasTickets.Should().BeTrue();
        var row = vm.Tickets.Single();
        row.StatusText.Should().Be("Waiting for pickup");
        row.CanConfirmPickup.Should().BeTrue();

        await vm.ConfirmPickupCommand.ExecuteAsync(row);
        await ordersApi.Received(1).ConfirmTicketPickupAsync(55, Arg.Any<CancellationToken>());
    }
}
