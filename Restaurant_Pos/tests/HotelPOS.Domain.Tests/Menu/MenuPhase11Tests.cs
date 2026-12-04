using HotelPOS.Contracts.Enums;
using HotelPOS.Domain.Common;
using HotelPOS.Domain.Menu;

namespace HotelPOS.Domain.Tests.Menu;

// Phase 19 wave A: menu rules added in Phases 11 and 49 (STK-004/012, BD-19, BD-20, DEC-2, BIL-009, KIT-008).
public class MenuPhase11Tests
{
    private static MenuItem NewItem() =>
        new(categoryId: 1, "Chicken Biryani", "CB", null, 180m, taxId: 2, preparationStationId: 3, sortOrder: 1);

    // ---- sold-out switch (STK-004, BD-20) ----

    [Fact]
    public void ASwitchedOffDish_StaysOff_WhenStockIsLoadedRefilledOrRestored()
    {
        var item = NewItem();
        item.SetAvailability(false);
        item.ManuallyUnavailable.Should().BeTrue();
        item.IsAvailable.Should().BeFalse();

        item.ConfigureStock(StockTrackingMode.Exact, 10);
        item.IsAvailable.Should().BeFalse("loading a batch must not switch back on what a person switched off");

        item.AddStock(5);
        item.IsAvailable.Should().BeFalse();

        item.TryConsumeStock(3).Should().BeTrue();
        item.RestoreStock(3);
        item.IsAvailable.Should().BeFalse();

        item.SetAvailability(true);
        item.IsAvailable.Should().BeTrue("only the switch turns it back on");
        item.ManuallyUnavailable.Should().BeFalse();
    }

    [Fact]
    public void ADishThatSoldOutByCount_ComesBackWithARefill_ButNotWhenTheSwitchIsOff()
    {
        var item = NewItem();
        item.ConfigureStock(StockTrackingMode.Exact, 2);
        item.TryConsumeStock(2).Should().BeTrue();
        item.IsAvailable.Should().BeFalse();
        item.ManuallyUnavailable.Should().BeFalse("it ran out; nobody switched it off");

        item.AddStock(4);

        item.IsAvailable.Should().BeTrue();
    }

    [Fact]
    public void SwitchingOnADishWithNothingLeft_KeepsItUnavailableByCount()
    {
        var item = NewItem();
        item.ConfigureStock(StockTrackingMode.Exact, 0);
        item.SetAvailability(false);

        item.SetAvailability(true);

        item.IsAvailable.Should().BeFalse("the stock count is zero");
    }

    [Fact]
    public void TurningTheCountOff_DoesNotReopenADishThatSoldOutByCount()
    {
        var item = NewItem();
        item.ConfigureStock(StockTrackingMode.Exact, 1);
        item.TryConsumeStock(1);
        item.IsAvailable.Should().BeFalse();

        item.ConfigureStock(StockTrackingMode.None, null);

        item.IsStockTracked.Should().BeFalse();
        item.ManuallyUnavailable.Should().BeTrue("DEC-2: the sold-out state becomes a manual switch");
        item.IsAvailable.Should().BeFalse();
    }

    [Theory]
    [InlineData(StockTrackingMode.Exact, 0, false, null, true)]
    [InlineData(StockTrackingMode.Exact, 0, false, null, false)]
    public void RestoreStockState_DerivesTheSwitchWhenTheCallerDoesNotSayAndHonoursItWhenItDoes(StockTrackingMode mode, int remaining, bool available, bool? manual, bool _)
    {
        var item = NewItem();
        item.RestoreStockState(mode, 5, remaining, available, manual);
        item.ManuallyUnavailable.Should().BeFalse("unavailable because the count is zero, not because of the switch");

        item.RestoreStockState(StockTrackingMode.None, null, null, false);
        item.ManuallyUnavailable.Should().BeTrue("unavailable with no count to explain it");

        item.RestoreStockState(StockTrackingMode.None, null, null, false, manuallyUnavailable: false);
        item.ManuallyUnavailable.Should().BeFalse("an explicit value wins");
    }

    [Fact]
    public void RequiresPreparation_DefaultsToTrue_AndCanBeSwitchedOffForPackedItems()
    {
        var item = NewItem();
        item.RequiresPreparation.Should().BeTrue("every existing item still goes to its station");

        item.SetRequiresPreparation(false);

        item.RequiresPreparation.Should().BeFalse();
    }

    // ---- portions: stock units per portion (BD-19) ----

    [Fact]
    public void Portion_StockUnitsDefaultToOne_AndSetPortionsStoresWhatIsGiven()
    {
        var item = NewItem();
        item.Portions.Single().StockUnitsPerPortion.Should().Be(1m);

        item.SetPortions(new[]
        {
            Spec("Half", 100m, units: 0.5m, isDefault: true, sort: 1),
            Spec("Full", 180m, units: 1m, sort: 2),
            Spec("250 g", 60m, units: 0.25m, sort: 3),
        });

        item.Portions.Select(p => (p.Name, p.StockUnitsPerPortion)).Should().Equal(("Half", 0.5m), ("Full", 1m), ("250 g", 0.25m));
    }

    [Fact]
    public void Portion_ANullStockUnitsKeepsWhatIsStored_BecauseAnImportOrAnOldClientNeverSendsIt()
    {
        var item = NewItem();
        item.SetPortions(new[] { Spec("Half", 100m, units: 0.5m, isDefault: true, sort: 1) });
        var id = item.Portions.Single().Id;

        item.SetPortions(new[] { Spec("Half", 110m, units: null, isDefault: true, sort: 1, id: id) });

        item.Portions.Single().StockUnitsPerPortion.Should().Be(0.5m);
        item.Portions.Single().Price.Should().Be(110m);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(1000.5)]
    [InlineData(0.0001)]
    public void Portion_StockUnitsMustBeAboveZero_AtMost1000_AndHaveAtMostThreeDecimals(double units)
    {
        var item = NewItem();

        item.Invoking(i => i.SetPortions(new[] { Spec("Half", 100m, units: (decimal)units, isDefault: true, sort: 1) }))
            .Should().Throw<DomainException>().WithMessage("*Stock units per portion*");
    }

    [Theory]
    [InlineData(0.001)]
    [InlineData(1000)]
    [InlineData(2.125)]
    public void Portion_StockUnitsAtTheLimitsAreAccepted(double units)
    {
        var item = NewItem();

        item.SetPortions(new[] { Spec("Half", 100m, units: (decimal)units, isDefault: true, sort: 1) });

        item.Portions.Single().StockUnitsPerPortion.Should().Be((decimal)units);
    }

    // ---- stations and categories ----

    [Theory]
    [InlineData(null, null, null)]
    [InlineData(10, 10, 10)]
    [InlineData(0, 0, 0)]
    [InlineData(-1, 15, null)]
    [InlineData(500, null, 240)]
    public void Station_PickupReminder_NullKeeps_NegativeClears_ZeroSwitchesOff_AboveZeroSetsTheMinutesCappedAt240(int? request, int? before, int? after)
    {
        var station = new PreparationStation("Tandoor", "TND", 1);
        station.SetPickupReminder(before);

        station.SetPickupReminder(request);

        station.PickupReminderMinutes.Should().Be(request is null ? before : after);
    }

    [Fact]
    public void Category_ParentCanBeSetAndCleared_ButNeverToItself()
    {
        var category = new Category("Starters", 1) { Id = 7 };

        category.SetParent(3);
        category.ParentId.Should().Be(3);

        category.Invoking(c => c.SetParent(7)).Should().Throw<DomainException>().WithMessage("*own parent*");
        category.ParentId.Should().Be(3);

        category.SetParent(null);
        category.ParentId.Should().BeNull();
    }

    private static PortionSpec Spec(string name, decimal price, decimal? units, bool isDefault = false, int sort = 1, int? id = null) =>
        new(id, name, null, null, price, isDefault, true, sort, units);
}
