using FluentAssertions;
using HotelPOS.Client.Services;
using HotelPOS.Contracts.Menu;
using Xunit;

namespace HotelPOS.Client.Tests;

/// <summary>
/// Owner UAT 2026-12-08, UAT-02 on Android: editing a cart line used to remove it and add it again when the extras changed, which moved it
/// to the end of the cart and merged it into an identical line. Edit now changes the same line in place, as on Windows.
/// </summary>
public class CustomizeCartLineTests
{
    private static readonly MenuItemPortionDto Half = new() { Id = 41, Name = "Half", Price = 280, IsDefault = true, SortOrder = 1, IsActive = true };
    private static readonly MenuItemPortionDto Full = new() { Id = 42, Name = "Full", Price = 500, SortOrder = 2, IsActive = true };
    private static readonly MenuModifierOptionDto Raita = new(501, "Raita", 20);

    private static readonly MenuEntryDto Biryani = new()
    {
        Id = 40, Name = "Mutton Biryani", Price = 280, IsAvailable = true, PackagingCharge = 10, ModifierGroupIds = new[] { 5 }, Portions = new[] { Half, Full },
    };

    private static readonly MenuEntryDto Naan = new() { Id = 6, Name = "Butter Naan", Price = 50, IsAvailable = true };

    [Fact]
    public void AddingRaitaToTheHalfBiryani_UpdatesTheSameLine_AtItsPlace()
    {
        var cart = new OrderComposer();
        cart.Add(Biryani, Array.Empty<MenuModifierOptionDto>(), 1, null, isParcel: true, portion: Half, chairId: 13, chairNumber: 3);
        cart.Add(Naan, Array.Empty<MenuModifierOptionDto>(), 2, null);
        var line = cart.Lines[0];

        cart.Customize(line, Biryani, new[] { Raita }, Half, 1, "less oil");

        cart.Lines.Should().HaveCount(2);
        cart.Lines[0].Should().BeSameAs(line);
        line.ModifierNames.Should().Equal("Raita");
        (line.UnitPrice + line.ModifierTotal).Should().Be(300, "₹280 Half + ₹20 Raita");
        line.LineTotal.Should().Be(310, "plus ₹10 packing once, the line is still a parcel");
        (line.ChairId, line.ChairNumber, line.Notes).Should().Be((13, 3, "less oil"));
    }

    [Fact]
    public void ChangingPortionAndQuantity_Recalculates_AndKeepsTheExtras()
    {
        var cart = new OrderComposer();
        cart.Add(Biryani, new[] { Raita }, 1, null, portion: Half);
        var line = cart.Lines[0];

        cart.Customize(line, Biryani, new[] { Raita }, Full, 2, null);

        (line.PortionId, line.PortionName, line.UnitPrice, line.Quantity).Should().Be((42, "Full", 500m, 2));
        line.LineTotal.Should().Be(1040);
        cart.ApproxTotal.Should().Be(1040);
    }

    [Fact]
    public void AnEditThatMakesTwoLinesAlike_DoesNotMergeThem()
    {
        var cart = new OrderComposer();
        cart.Add(Biryani, Array.Empty<MenuModifierOptionDto>(), 1, null, portion: Half);
        cart.Add(Biryani, new[] { Raita }, 1, null, portion: Half);

        cart.Customize(cart.Lines[0], Biryani, new[] { Raita }, null, 1, null);

        cart.Lines.Should().HaveCount(2);
        cart.ItemCount.Should().Be(2);
    }
}
