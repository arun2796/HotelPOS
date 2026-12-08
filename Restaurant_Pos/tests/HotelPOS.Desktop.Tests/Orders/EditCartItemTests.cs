using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Menu;
using HotelPOS.Desktop.Modules.Orders;
using HotelPOS.Desktop.Services.Menu;
using NSubstitute;

namespace HotelPOS.Desktop.Tests.Orders;

// Owner UAT 2026-12-08, defect UAT-02: the pencil on a cart line only edited the note. Edit item now reopens the full picker with the
// line's portion, extras, quantity, note and parcel flag chosen, and updates the SAME line (no delete and re-add, no silent merge).
public sealed partial class OrderBuilderViewModelTests
{
    private static readonly MenuItemPortionDto MbHalf = new() { Id = 41, Name = "Half", Price = 280m, IsDefault = true, SortOrder = 1, IsActive = true };
    private static readonly MenuItemPortionDto MbFull = new() { Id = 42, Name = "Full", Price = 500m, SortOrder = 2, IsActive = true };

    private static MenuDto ExtrasMenu(bool soldOut = false, int? stock = null) => new()
    {
        Version = 7,
        Categories = new[] { new MenuCategoryDto(1, "Mains", 1) },
        Items = new[]
        {
            new MenuEntryDto
            {
                Id = 40, CategoryId = 1, Name = "Mutton Biryani", Price = 280m, IsAvailable = !soldOut, PackagingCharge = 10m, ModifierGroupIds = new[] { 5 },
                Portions = new[] { MbHalf, MbFull }, StockRemaining = stock, StockMode = stock is null ? StockTrackingMode.None : StockTrackingMode.Exact,
            },
            new MenuEntryDto { Id = 43, CategoryId = 1, Name = "Veg Pulao", Price = 150m, IsAvailable = true, ModifierGroupIds = new[] { 6 } },
        },
        ModifierGroups = new[]
        {
            new MenuModifierGroupDto { Id = 5, Name = "Extras", MinSelections = 0, MaxSelections = 2, Options = new[] { new MenuModifierOptionDto(501, "Raita", 20m), new MenuModifierOptionDto(502, "Boiled egg", 15m) } },
            new MenuModifierGroupDto { Id = 6, Name = "Spice level", MinSelections = 1, MaxSelections = 1, Options = new[] { new MenuModifierOptionDto(601, "Mild", 0m), new MenuModifierOptionDto(602, "Hot", 0m) } },
        },
    };

    private IMenuCache? _lastMenuCache;

    // The menu as the cache now has it (another terminal marked a dish sold out).
    private Task SwitchMenuAsync(OrderBuilderViewModel _, MenuDto menu)
    {
        _lastMenuCache!.Menu.Returns(menu);
        return Task.CompletedTask;
    }

    private static void AddHalfBiryani(OrderBuilderViewModel vm)
    {
        vm.AddItemCommand.Execute(vm.Items.Single(i => i.Name == "Mutton Biryani"));
        vm.ConfirmPickerCommand.Execute(null);
    }

    [Fact]
    public async Task UAT02_EditItem_AddsRaitaToTheHalfBiryani_OnTheSameLine()
    {
        var vm = await OpenAsync(null, ExtrasMenu());
        AddHalfBiryani(vm);
        var line = vm.Cart.Single();
        line.LineTotal.Should().Be(280m);

        vm.EditItemCommand.Execute(line);

        vm.Picker.Should().NotBeNull();
        vm.Picker!.IsEditing.Should().BeTrue();
        vm.Picker.ConfirmText.Should().Be("Update item");
        vm.Picker.SelectedPortion!.Name.Should().Be("Half", "the line's portion is preselected");
        vm.Picker.Groups.SelectMany(g => g.Options).Should().OnlyContain(o => !o.IsSelected);

        vm.ToggleOptionCommand.Execute(vm.Picker.Groups[0].Options.Single(o => o.Name == "Raita"));
        vm.Picker.LineTotal.Should().Be(300m, "â‚¹280 Half + â‚¹20 Raita, before packaging and tax");
        vm.ConfirmPickerCommand.Execute(null);

        vm.Picker.Should().BeNull();
        vm.Cart.Should().ContainSingle().Which.Should().BeSameAs(line, "the line is updated in place, never deleted and added again");
        line.ModifierNames.Should().Equal("Raita");
        line.LineTotal.Should().Be(300m);
        vm.ApproxTotal.Should().Be(300m);
    }

    [Fact]
    public async Task UAT02_EditItem_ChangesPortionAndQuantity_AndRecalculates()
    {
        var vm = await OpenAsync(null, ExtrasMenu());
        AddHalfBiryani(vm);
        var line = vm.Cart.Single();

        vm.EditItemCommand.Execute(line);
        vm.ToggleOptionCommand.Execute(vm.Picker!.Groups[0].Options.Single(o => o.Name == "Raita"));
        vm.SelectPortionCommand.Execute(vm.Picker.Portions.Single(p => p.Portion.Name == "Full"));
        vm.PickerQuantityCommand.Execute("1");
        vm.Picker.LineTotal.Should().Be(1040m);
        vm.ConfirmPickerCommand.Execute(null);

        (line.PortionId, line.PortionName, line.UnitPrice, line.Quantity).Should().Be((42, "Full", 500m, 2));
        line.DisplayName.Should().Be("Mutton Biryani (Full)");
        line.LineTotal.Should().Be(1040m, "(â‚¹500 + â‚¹20) Ã— 2");
        vm.ItemCount.Should().Be(2);
        line.ToInput().PortionId.Should().Be(42);
        line.ToInput().ModifierOptionIds.Should().Equal(501);
    }

    [Fact]
    public async Task UAT02_CancellingTheEdit_KeepsTheLineAsItWas()
    {
        var vm = await OpenAsync(null, ExtrasMenu());
        AddHalfBiryani(vm);
        var line = vm.Cart.Single();

        vm.EditItemCommand.Execute(line);
        vm.ToggleOptionCommand.Execute(vm.Picker!.Groups[0].Options.Single(o => o.Name == "Raita"));
        vm.SelectPortionCommand.Execute(vm.Picker.Portions.Single(p => p.Portion.Name == "Full"));
        vm.PickerQuantityCommand.Execute("1");
        vm.CancelPickerCommand.Execute(null);

        (line.PortionName, line.Quantity, line.LineTotal).Should().Be(("Half", 1, 280m));
        line.ModifierNames.Should().BeEmpty();
    }

    [Fact]
    public async Task UAT02_EditItem_KeepsAndEditsTheNoteAndParcel_PackagingOncePerLine()
    {
        var vm = await OpenAsync(null, ExtrasMenu());
        AddHalfBiryani(vm);
        var line = vm.Cart.Single();
        vm.EditNoteCommand.Execute(line);
        vm.NoteText = "less oil";
        vm.ApplyNoteCommand.Execute(null);

        vm.EditItemCommand.Execute(line);
        vm.Picker!.Notes.Should().Be("less oil");
        vm.Picker.ShowParcelChoice.Should().BeTrue("a dine-in line can be packed");
        vm.Picker.IsParcel = true;
        vm.PickerQuantityCommand.Execute("1");
        vm.ConfirmPickerCommand.Execute(null);

        line.Notes.Should().Be("less oil");
        line.IsParcel.Should().BeTrue();
        line.LineTotal.Should().Be(570m, "â‚¹280 Ã— 2 + â‚¹10 packing once for the line");
    }

    [Fact]
    public async Task UAT02_AnEditedLine_NeverMergesIntoAnotherLine()
    {
        var vm = await OpenAsync(null, ExtrasMenu());
        AddHalfBiryani(vm);
        vm.AddItemCommand.Execute(vm.Items.Single(i => i.Name == "Mutton Biryani"));
        vm.ToggleOptionCommand.Execute(vm.Picker!.Groups[0].Options.Single(o => o.Name == "Raita"));
        vm.ConfirmPickerCommand.Execute(null);
        vm.Cart.Should().HaveCount(2);
        var plain = vm.Cart[0];

        vm.EditItemCommand.Execute(plain);
        vm.ToggleOptionCommand.Execute(vm.Picker!.Groups[0].Options.Single(o => o.Name == "Raita"));
        vm.ConfirmPickerCommand.Execute(null);

        vm.Cart.Should().HaveCount(2, "the edit made the lines alike, but the waiter did not ask to merge them");
        vm.Cart[0].Should().BeSameAs(plain);
        vm.ItemCount.Should().Be(2);
    }

    [Fact]
    public async Task UAT02_EditItem_ChecksRequiredChoicesStockAndAvailability()
    {
        var vm = await OpenAsync(null, ExtrasMenu(stock: 2));
        vm.AddItemCommand.Execute(vm.Items.Single(i => i.Name == "Veg Pulao"));
        vm.ToggleOptionCommand.Execute(vm.Picker!.Groups[0].Options.Single(o => o.Name == "Mild"));
        vm.ConfirmPickerCommand.Execute(null);
        var pulao = vm.Cart.Single();

        vm.EditItemCommand.Execute(pulao);
        vm.ToggleOptionCommand.Execute(vm.Picker!.Groups[0].Options.Single(o => o.Name == "Mild"));
        vm.ConfirmPickerCommand.Execute(null);
        vm.Picker!.ErrorMessage.Should().Contain("Spice level", "a required choice cannot be taken away");
        pulao.ModifierNames.Should().Equal("Mild");
        vm.CancelPickerCommand.Execute(null);

        AddHalfBiryani(vm);
        var biryani = vm.Cart.Last();
        vm.EditItemCommand.Execute(biryani);
        vm.PickerQuantityCommand.Execute("2");
        vm.ConfirmPickerCommand.Execute(null);
        vm.Picker!.ErrorMessage.Should().Contain("Only 2 Mutton Biryani left");
        biryani.Quantity.Should().Be(1);
    }

    [Fact]
    public async Task UAT02_ASoldOutDish_CannotBeEdited_OnlyKeptOrRemoved()
    {
        var vm = await OpenAsync(null, ExtrasMenu());
        AddHalfBiryani(vm);
        var line = vm.Cart.Single();
        await SwitchMenuAsync(vm, ExtrasMenu(soldOut: true));

        vm.EditItemCommand.Execute(line);

        vm.Picker.Should().BeNull();
        vm.ErrorMessage.Should().Contain("sold out");
        vm.Cart.Should().ContainSingle();
    }
}
