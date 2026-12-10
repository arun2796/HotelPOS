using FluentAssertions;
using HotelPOS.Client.Services;
using HotelPOS.Contracts.Menu;
using Xunit;

namespace HotelPOS.Client.Tests;

// Client UAT 2026-12-10: a dish may be served to one chair, several chairs or the whole party. Several chairs share ONE line: two Dosas for
// chairs 1 and 3 is quantity two, never four, and the charge and the request say so.
public class ServingChairsComposerTests
{
    private static readonly MenuEntryDto Dosa = new() { Id = 1, Name = "Masala Dosa", Price = 70, IsAvailable = true, PackagingCharge = 5 };

    [Fact]
    public void TwoDosasForChairs1And3_AreOneLineOfTwo_SentWithBothChairs()
    {
        var cart = new OrderComposer();

        cart.Add(Dosa, Array.Empty<MenuModifierOptionDto>(), 2, null, servingChairIds: new[] { 43, 41 }, servingLabel: "T01-C1, T01-C3");

        cart.Lines.Should().ContainSingle();
        var line = cart.Lines[0];
        (line.Quantity, line.LineTotal).Should().Be((2, 140m));
        line.ServingChairIds.Should().Equal(41, 43);
        line.ChairId.Should().BeNull("a dish shared by two chairs is not one chair's");
        var input = cart.ToInputs().Single();
        (input.Quantity, input.ChairId).Should().Be((2, (int?)null));
        input.ServingChairIds.Should().Equal(41, 43);
    }

    [Fact]
    public void SameChairsMerge_DifferentChairsOrInstructionsStaySeparate_AndParcelIsChargedOncePerLine()
    {
        var cart = new OrderComposer();

        cart.Add(Dosa, Array.Empty<MenuModifierOptionDto>(), 1, null, servingChairIds: new[] { 41, 43 });
        cart.Add(Dosa, Array.Empty<MenuModifierOptionDto>(), 1, null, servingChairIds: new[] { 43, 41 });
        cart.Add(Dosa, Array.Empty<MenuModifierOptionDto>(), 1, null, servingChairIds: new[] { 42 });
        cart.Add(Dosa, Array.Empty<MenuModifierOptionDto>(), 1, "No onion", servingChairIds: new[] { 42 });
        cart.Add(Dosa, Array.Empty<MenuModifierOptionDto>(), 3, null, isParcel: true, servingChairIds: new[] { 41, 42 });

        cart.Lines.Select(l => (l.Quantity, string.Join(",", l.ServingChairIds), l.Notes)).Should().Equal(
            (2, "41,43", null), (1, "42", null), (1, "42", "No onion"), (3, "41,42", null));
        cart.Lines[1].ChairId.Should().Be(42);
        cart.Lines[3].LineTotal.Should().Be(215m, "3 x 70 + one packing charge, whatever the number of chairs");
        cart.ItemCount.Should().Be(7);
    }

    [Fact]
    public void AnOlderDraftWithChairIdAlone_StillSendsThatChair_AndClearingSeatsClearsServing()
    {
        var cart = new OrderComposer();
        cart.Add(Dosa, Array.Empty<MenuModifierOptionDto>(), 1, null, chairId: 42, chairNumber: 2);

        cart.ToInputs().Single().ServingChairIds.Should().Equal(42);

        cart.ClearSeats();
        cart.Lines.Single().ServingChairIds.Should().BeEmpty();
        cart.ToInputs().Single().ServingChairIds.Should().BeEmpty();
    }
}
