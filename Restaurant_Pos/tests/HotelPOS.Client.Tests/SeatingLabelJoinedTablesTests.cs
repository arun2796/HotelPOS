using FluentAssertions;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using Xunit;

namespace HotelPOS.Client.Tests;

// Client UAT 2026-12-09 (merged tables): one seating label for a party on joined tables - both tables, each with its own chairs - stored and
// read back the same way on the bill and the KOT. A party on one table keeps the old label and the old stored "1,2".
public sealed class SeatingLabelJoinedTablesTests
{
    private static ChairRef[] TenOnT05AndT06() =>
        Enumerable.Range(1, 4).Select(n => new ChairRef("T05", n)).Concat(Enumerable.Range(1, 6).Select(n => new ChairRef("T06", n))).ToArray();

    [Fact]
    public void JoinedTables_NameBothTables_AndTheirOwnChairs()
    {
        var label = SeatingLabel.FromOrder(OrderType.DineIn, "T05", "a", TenOnT05AndT06());

        label.SpansTables.Should().BeTrue();
        label.FormatHeader().Should().Be("Tables T05 + T06 - Bill A - Chairs T05: 1-4; T06: 1-6");
        label.StoredChairs.Should().Be("T05:1,2,3,4;T06:1,2,3,4,5,6");
        label.FormatDetailRows().Should().Contain(("Tables", "T05 + T06"));
    }

    [Fact]
    public void TheStoredForm_ReadsBack_AsTheSameChairs()
    {
        var stored = SeatingLabel.FromOrder(OrderType.DineIn, "T05", "A", TenOnT05AndT06()).StoredChairs;

        SeatingLabel.ParseChairRefs(stored, "T05").Should().BeEquivalentTo(TenOnT05AndT06());
        SeatingLabel.ParseChairsCsv(stored).Should().Equal(1, 2, 3, 4, 5, 6);
        SeatingLabel.ParseChairRefs("1,3", "T04").Should().Equal(new ChairRef("T04", 1), new ChairRef("T04", 3));
    }

    [Fact]
    public void OneTable_KeepsThePlainLabel()
    {
        var label = SeatingLabel.FromOrder(OrderType.DineIn, "T04", "A", new[] { new ChairRef("T04", 2), new ChairRef("T04", 1) });

        label.SpansTables.Should().BeFalse();
        label.FormatHeader().Should().Be("Table T04 - Bill A - Chairs 1,2");
        label.StoredChairs.Should().Be("1,2");
    }

    [Fact]
    public void ShortRuns_StayAsNumbers()
    {
        var label = SeatingLabel.Create("T01", "B", new[] { new ChairRef("T01", 1), new ChairRef("T01", 2), new ChairRef("T02", 1), new ChairRef("T02", 3), new ChairRef("T02", 4), new ChairRef("T02", 5) });

        label.ChairsPart.Should().Be("Chairs T01: 1,2; T02: 1,3-5");
    }
}
