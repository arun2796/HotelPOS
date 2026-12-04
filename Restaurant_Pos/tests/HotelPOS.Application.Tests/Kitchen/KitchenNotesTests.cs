using HotelPOS.Application.Features.Kitchen.Queries;
using HotelPOS.Application.Features.Orders.Commands;
using HotelPOS.Application.Features.Orders.Queries;
using HotelPOS.Application.Features.Print.Queries;
using HotelPOS.Application.Tests.Cash;
using HotelPOS.Application.Tests.Support;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Kitchen;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Security;

namespace HotelPOS.Application.Tests.Kitchen;

// FPG-KITCHEN: cooking notes. An order-level note ("no_ice", typed in the review sheet) and an item-level note ("less oil") must reach the
// kitchen ticket as the board reads it AND the printed KOT. The emulator run saw the order-level note missing from the board: the
// kitchen ticket carried only the item notes.
public class KitchenNotesTests : CashTestBase
{
    public KitchenNotesTests(DatabaseFixture fixture)
        : base(fixture)
    {
    }

    [Fact]
    public async Task OrderLevelAndItemLevelNotes_ReachTheBoardTicket_AndTheKot()
    {
        var v = await VenueAsync();
        var order = await CreateAsync(v, "no_ice", "less oil");

        CurrentUser.SignIn(v.Cook, "cook", Roles.Kitchen);
        var board = (await SendAsync(new ListKitchenTicketsQuery(new KitchenTicketQuery()))).Value.Tickets.Single(t => t.OrderId == order.Id);
        var single = (await SendAsync(new GetKitchenTicketQuery(board.Id))).Value;
        var kot = (await SendAsync(new GetKitchenTicketDocumentQuery(board.Id))).Value;

        foreach (var ticket in new[] { board, single })
        {
            ticket.OrderNotes.Should().Be("no_ice");
            ticket.Items.Single().Notes.Should().Be("less oil");
        }

        kot.OrderNotes.Should().Be("no_ice");
        kot.Items.Single().Notes.Should().Be("less oil");
    }

    [Fact]
    public async Task ATicketOfAnOrderWithoutNotes_HasNoOrderNotes()
    {
        var v = await VenueAsync();
        var order = await CreateAsync(v, null, null);

        CurrentUser.SignIn(v.Cook, "cook", Roles.Kitchen);
        var board = (await SendAsync(new ListKitchenTicketsQuery(new KitchenTicketQuery()))).Value.Tickets.Single(t => t.OrderId == order.Id);

        board.OrderNotes.Should().BeNull();
        board.Items.Single().Notes.Should().BeNull();
    }

    // An added batch has its own item notes on its own ticket; the order-level note stays visible on every ticket of the order.
    [Fact]
    public async Task AnAdditionalBatch_KeepsItsItemNotes_AndTheOrderNoteOnItsTicket()
    {
        var v = await VenueAsync();
        var order = await CreateAsync(v, "no_ice", "less oil");
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        var appended = await SendAsync(new AppendOrderItemsCommand(order.Id, new AppendOrderItemsRequest
        {
            Items = new[] { new OrderItemInput { MenuItemId = v.Biryani, Quantity = 1, Notes = "extra spicy" } },
        }, Guid.NewGuid()));
        appended.IsSuccess.Should().BeTrue(appended.Error?.Message);

        CurrentUser.SignIn(v.Cook, "cook", Roles.Kitchen);
        var tickets = (await SendAsync(new ListKitchenTicketsQuery(new KitchenTicketQuery()))).Value.Tickets.Where(t => t.OrderId == order.Id).OrderBy(t => t.BatchNumber).ToList();

        tickets.Select(t => t.Items.Single().Notes).Should().Equal("less oil", "extra spicy");
        tickets.Should().OnlyContain(t => t.OrderNotes == "no_ice");
    }

    // A held order (draft) edited and sent later: the note typed last is the one the kitchen reads, and a takeaway order carries it too.
    [Fact]
    public async Task AHeldOrder_SentLater_CarriesTheLatestOrderNote_AndSoDoesATakeaway()
    {
        var v = await VenueAsync();
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        var held = (await SendAsync(new CreateOrderCommand(new CreateOrderRequest
        {
            TableId = v.Tables[0], GuestCount = 2, Notes = "old note", Submit = false,
            Items = new[] { new OrderItemInput { MenuItemId = v.Biryani, Quantity = 1 } },
        }))).Value;
        var edited = await SendAsync(new UpdateOrderCommand(held.Id, new UpdateOrderRequest { GuestCount = 2, Notes = "no_ice", RowVersion = held.RowVersion }));
        edited.IsSuccess.Should().BeTrue(edited.Error?.Message);
        (await SendAsync(new SubmitOrderCommand(held.Id))).IsSuccess.Should().BeTrue();
        var takeaway = (await SendAsync(new CreateOrderCommand(new CreateOrderRequest
        {
            OrderType = OrderType.Takeaway, GuestCount = 1, Notes = "pack separately", Submit = true,
            Items = new[] { new OrderItemInput { MenuItemId = v.Biryani, Quantity = 1 } },
        }))).Value;

        CurrentUser.SignIn(v.Cook, "cook", Roles.Kitchen);
        var board = (await SendAsync(new ListKitchenTicketsQuery(new KitchenTicketQuery()))).Value.Tickets;

        board.Single(t => t.OrderId == held.Id).OrderNotes.Should().Be("no_ice");
        board.Single(t => t.OrderId == takeaway.Id).OrderNotes.Should().Be("pack separately");
    }

    private async Task<OrderDetailDto> CreateAsync(Venue v, string? orderNote, string? itemNote)
    {
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        var order = await SendAsync(new CreateOrderCommand(new CreateOrderRequest
        {
            TableId = v.Tables[0],
            GuestCount = 2,
            Notes = orderNote,
            Items = new[] { new OrderItemInput { MenuItemId = v.Biryani, Quantity = 1, Notes = itemNote } },
            Submit = true,
        }));
        order.IsSuccess.Should().BeTrue(order.Error?.Message);
        return order.Value;
    }
}
