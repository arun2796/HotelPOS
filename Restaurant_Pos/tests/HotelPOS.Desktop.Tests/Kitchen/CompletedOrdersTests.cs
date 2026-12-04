using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Kitchen;
using HotelPOS.Contracts.Print;
using HotelPOS.Desktop.Modules.Kitchen;
using HotelPOS.Desktop.Services.Api;
using HotelPOS.Desktop.Services.Printing;
using HotelPOS.Desktop.Services.Ui;
using NSubstitute;

namespace HotelPOS.Desktop.Tests.Kitchen;

// Phase 19 wave B: the Completed list as the Phase 8/49 gaps left it - how each ticket left the pass, the amendment history, the reprint reason.
public sealed class CompletedOrdersTests
{
    private readonly IKitchenApi _kitchen = Substitute.For<IKitchenApi>();
    private readonly IDocumentPrinter _printer = Substitute.For<IDocumentPrinter>();
    private readonly IDialogService _dialogs = Substitute.For<IDialogService>();

    [Theory]
    [InlineData(PickupKind.WaiterPickup, "Waiter picked up")]
    [InlineData(PickupKind.CounterHandover, "Handed over at the counter")]
    [InlineData(PickupKind.SettledHandover, "Handed over (paid)")]
    [InlineData(PickupKind.ManagerOverride, "Manager confirmed")]
    public void ThePickupKind_IsSaidInWords(PickupKind kind, string expected) =>
        new CompletedTicketRow(Ticket(1) with { PickupKind = kind }).PickupText.Should().Be(expected);

    [Fact]
    public void ATicketThatWasNeverPicked_HasNoPickupKind()
    {
        CompletedTicketRow.PickupKindText(null).Should().Be("—");
    }

    [Fact]
    public async Task Selecting_ATicketWithChanges_LoadsItsAmendmentHistory_OldestFirst_InWords()
    {
        var started = DateTime.UtcNow.AddMinutes(-30);
        _kitchen.GetCompletedAsync(null, Arg.Any<CancellationToken>()).Returns(ApiResult<KitchenTicketListDto>.Ok(new KitchenTicketListDto
        {
            Tickets = new[] { Ticket(7) with { AmendmentCount = 3, PickupKind = PickupKind.CounterHandover, CompletedByName = "Asha", CollectedBy = "Ravi" } },
        }));
        _kitchen.GetAmendmentsAsync(7, Arg.Any<CancellationToken>()).Returns(ApiResult<List<KitchenAmendmentDto>>.Ok(new List<KitchenAmendmentDto>
        {
            new() { SlipNumber = "A-2", Kind = AmendKind.QtyReduce, ItemName = "Biryani", OldQuantity = 3, NewQuantity = 2, CreatedAtUtc = started.AddMinutes(10), Reason = "guest left" },
            new() { SlipNumber = "A-1", Kind = AmendKind.Cancel, ItemName = "Naan", OldQuantity = 2, CreatedAtUtc = started.AddMinutes(5), WasteRecorded = true },
            new() { SlipNumber = "A-3", Kind = AmendKind.NoteFix, ItemName = "Dosa", OldNote = "plain", NewNote = "crispy", CreatedAtUtc = started.AddMinutes(12) },
        }));
        var vm = Create();
        await vm.OnNavigatedToAsync(null);

        vm.SelectedRow = vm.Rows.Single();
        await Task.Delay(50);

        vm.Rows[0].ChangesText.Should().Be("3 changes");
        vm.DetailPickup.Should().Be("Handed over at the counter");
        vm.Amendments.Select(a => a.Amendment.SlipNumber).Should().Equal("A-1", "A-2", "A-3");
        vm.Amendments[0].Title.Should().Be("Cancelled 2 × Naan");
        vm.Amendments[0].Detail.Should().EndWith("written off");
        vm.Amendments[1].Title.Should().Be("Biryani: 3 → 2");
        vm.Amendments[1].Detail.Should().Contain("guest left");
        vm.Amendments[2].Detail.Should().Contain("\"plain\" → \"crispy\"");
        vm.AmendmentsNote.Should().BeEmpty();
    }

    [Fact]
    public async Task WhenTheServerCannotListTheChanges_TheCountIsStillShown_NotAnEmptyList()
    {
        _kitchen.GetCompletedAsync(null, Arg.Any<CancellationToken>()).Returns(ApiResult<KitchenTicketListDto>.Ok(new KitchenTicketListDto { Tickets = new[] { Ticket(7) with { AmendmentCount = 1 } } }));
        _kitchen.GetAmendmentsAsync(7, Arg.Any<CancellationToken>()).Returns(ApiResult<List<KitchenAmendmentDto>>.Fail(ErrorCodes.NotFound, "Not found"));
        var vm = Create();
        await vm.OnNavigatedToAsync(null);

        vm.SelectedRow = vm.Rows.Single();
        await Task.Delay(50);

        vm.Amendments.Should().BeEmpty();
        vm.AmendmentsNote.Should().Contain("1 change").And.Contain("not available");
    }

    [Fact]
    public async Task ATicketWithoutChanges_NeverAsksTheServerForHistory()
    {
        _kitchen.GetCompletedAsync(null, Arg.Any<CancellationToken>()).Returns(ApiResult<KitchenTicketListDto>.Ok(new KitchenTicketListDto { Tickets = new[] { Ticket(7) } }));
        var vm = Create();
        await vm.OnNavigatedToAsync(null);

        vm.SelectedRow = vm.Rows.Single();
        await Task.Delay(30);

        await _kitchen.DidNotReceiveWithAnyArgs().GetAmendmentsAsync(default);
        vm.Rows[0].ChangesText.Should().Be("—");
    }

    [Fact]
    public async Task Reprint_AsksWhy_AndSendsTheReasonToThePrinter()
    {
        _kitchen.GetCompletedAsync(null, Arg.Any<CancellationToken>()).Returns(ApiResult<KitchenTicketListDto>.Ok(new KitchenTicketListDto { Tickets = new[] { Ticket(7) } }));
        _dialogs.PromptAsync("Reprint kitchen ticket", Arg.Any<string>(), "Reprint", Arg.Any<bool>(), Arg.Any<string>()).Returns("  paper jam ");
        var vm = Create(withDialogs: true);
        await vm.OnNavigatedToAsync(null);

        await vm.ReprintCommand.ExecuteAsync(vm.Rows[0]);

        await _printer.Received(1).ReprintAsync(PrintDocumentType.Kot, 7, "paper jam");
    }

    [Fact]
    public async Task Reprint_WithoutAReason_PrintsNothing()
    {
        _kitchen.GetCompletedAsync(null, Arg.Any<CancellationToken>()).Returns(ApiResult<KitchenTicketListDto>.Ok(new KitchenTicketListDto { Tickets = new[] { Ticket(7) } }));
        _dialogs.PromptAsync(Arg.Any<string>(), Arg.Any<string>(), "Reprint", Arg.Any<bool>(), Arg.Any<string>()).Returns((string?)null);
        var vm = Create(withDialogs: true);
        await vm.OnNavigatedToAsync(null);

        await vm.ReprintCommand.ExecuteAsync(vm.Rows[0]);

        await _printer.DidNotReceiveWithAnyArgs().ReprintAsync(default, default, default!);
        await _printer.DidNotReceiveWithAnyArgs().PrintAsync(default, default);
    }

    private CompletedOrdersViewModel Create(bool withDialogs = false) =>
        new(_kitchen, _printer, dialogs: withDialogs ? _dialogs : null);

    private static KitchenTicketDto Ticket(int id) => new()
    {
        Id = id, TicketNumber = $"K-{id}", OrderId = 10, OrderNumber = 100, TableCode = "T05", WaiterName = "Asha", StationId = 1, Status = KitchenOrderStatus.Completed,
        CreatedAtUtc = DateTime.UtcNow.AddMinutes(-40), StartedAtUtc = DateTime.UtcNow.AddMinutes(-30), ReadyAtUtc = DateTime.UtcNow.AddMinutes(-20), CompletedAtUtc = DateTime.UtcNow.AddMinutes(-18),
    };
}
