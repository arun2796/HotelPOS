using HotelPOS.Contracts.Admin;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Kitchen;

namespace HotelPOS.Client.Services;

public enum TicketTiming
{
    Normal,
    Warn,
    Late,
}

public enum TicketColumn
{
    New,
    Preparing,
    Ready,
}

/// <summary>
/// Kitchen display rules shared with the desktop: tickets turn amber after the "warn" minutes and red after the "late"
/// minutes from Restaurant Settings (defaults 10 and 20); the three columns and the buttons each status offers.
/// Pure code so it can be unit-tested.
/// </summary>
public static class KitchenRules
{
    public const int DefaultWarnMinutes = 10;
    public const int DefaultLateMinutes = 20;

    public const string Accept = "accept";
    public const string Start = "start";
    public const string Ready = "ready";
    public const string Complete = "complete";
    public const string Recall = "recall";
    public const string Handover = "handover";

    // The kitchen screen's one-tap "Served" (kitchen.operate): the cook gave the Ready food out; clears the ticket, dine-in or takeaway.
    public const string Serve = "serve";

    public static (int Warn, int Late) ReadTiming(IEnumerable<SettingDto>? settings)
    {
        var warn = ReadInt(settings, SettingKeys.KitchenWarnMinutes, DefaultWarnMinutes);
        var late = Math.Max(warn, ReadInt(settings, SettingKeys.KitchenLateMinutes, DefaultLateMinutes));
        return (warn, late);
    }

    public static TicketTiming Timing(DateTime createdUtc, DateTime nowUtc, int warnMinutes, int lateMinutes)
    {
        var minutes = (nowUtc - createdUtc).TotalMinutes;
        return minutes >= lateMinutes ? TicketTiming.Late : minutes >= warnMinutes ? TicketTiming.Warn : TicketTiming.Normal;
    }

    public static string ElapsedText(DateTime createdUtc, DateTime nowUtc)
    {
        var span = nowUtc - createdUtc;
        if (span < TimeSpan.Zero)
        {
            span = TimeSpan.Zero;
        }

        // A day or more (a ticket left open overnight) reads "10 d 6 h", not "246 h 24 min"; same wording as the desktop KDS.
        if (span.TotalDays >= 1)
        {
            return $"{(int)span.TotalDays} d {span.Hours} h";
        }

        return span.TotalHours >= 1 ? $"{(int)span.TotalHours} h {span.Minutes} min" : $"{(int)span.TotalMinutes} min";
    }

    public static TicketColumn? ColumnOf(KitchenOrderStatus status) => status switch
    {
        KitchenOrderStatus.New => TicketColumn.New,
        // Accepted is only a persisted legacy value (Accept starts cooking since KT1): it is cooking, so it sits with Preparing.
        KitchenOrderStatus.Accepted or KitchenOrderStatus.Preparing => TicketColumn.Preparing,
        KitchenOrderStatus.Ready => TicketColumn.Ready,
        _ => null,
    };

    /// <summary>Simplified KDS flow: NEW → Accept (starts preparing); Preparing → Mark ready; Ready → Served (the kitchen gave it out) or Recall.</summary>
    public static IReadOnlyList<string> ActionsFor(KitchenOrderStatus status) => status switch
    {
        KitchenOrderStatus.New => new[] { Accept },
        KitchenOrderStatus.Accepted or KitchenOrderStatus.Preparing => new[] { Ready },
        KitchenOrderStatus.Ready => new[] { Serve, Recall },
        _ => Array.Empty<string>(),
    };

    /// <summary>
    /// Phase 8: the buttons of one ticket for this user. Recall needs kitchen.recall (KIT-005, asks for a reason); Hand over is
    /// offered for takeaway and delivery food only (BD-05, KIT-004) and needs kitchen.handover; dine-in food is collected by the waiter.
    /// </summary>
    public static IReadOnlyList<string> ActionsFor(KitchenTicketDto ticket, bool canOperate, bool canRecall, bool canHandover)
    {
        var list = new List<string>();
        if (canOperate)
        {
            foreach (var action in ActionsFor(ticket.Status))
            {
                if (action != Recall || canRecall)
                {
                    list.Add(action);
                }
            }
        }

        if (canHandover && ticket.Status == KitchenOrderStatus.Ready && ticket.OrderType != OrderType.DineIn)
        {
            // One primary action for takeaway/delivery: Hand over (records the counter handover and who collected) replaces the
            // generic Served, which would close the same ticket a second way. A viewer without kitchen.handover keeps Served.
            list.Remove(Serve);
            list.Insert(0, Handover);
        }

        return list;
    }

    public const string ReadyColumnSubtitle = "Ready to hand out";
    public const string WaitingHint = "Waiting for pickup / handover";
    public const string ReadyDineInHint = "Ready — tap Served when handed out, or waiter picks up";
    public const string ReadyTakeawayHint = "Ready — tap Served or Hand over at counter";
    public const string ReadyHandoverHint = "Ready — tap Hand over at counter";

    /// <summary>
    /// The note under a Ready ticket. An operator is told which button clears it (the kitchen can serve; a waiter can still pick up
    /// dine-in food); a read-only viewer (Admin monitoring) just sees that the food is waiting to go out.
    /// </summary>
    public static string PickupHint(KitchenTicketDto ticket, bool canOperate, bool canHandover)
    {
        var actions = ActionsFor(ticket, canOperate, canRecall: false, canHandover);
        var serve = actions.Contains(Serve);
        var handover = actions.Contains(Handover);
        if (ticket.OrderType == OrderType.DineIn)
        {
            return serve ? ReadyDineInHint : WaitingHint;
        }

        return serve ? ReadyTakeawayHint : handover ? ReadyHandoverHint : WaitingHint;
    }

    /// <summary>"B2" for the second batch of an order; null for the first.</summary>
    public static string? BatchLabel(KitchenTicketDto ticket) => ticket.BatchNumber > 1 ? "B" + ticket.BatchNumber : null;

    /// <summary>Cooking time of a Ready ticket ("12 min cook"), null before it is ready.</summary>
    public static string? PrepText(KitchenTicketDto ticket) => ticket.PrepSeconds is { } s ? $"{Math.Max(1, (s + 30) / 60)} min cook" : null;

    public static string EndpointAction(string action) => action == Accept ? Start : action;

    /// <summary>How a ticket was collected, for the detail pane and the Picked strip; empty for an unknown kind.</summary>
    public static string PickupText(PickupKind kind) => kind switch
    {
        PickupKind.WaiterPickup => "waiter pickup",
        PickupKind.CounterHandover => "counter handover",
        PickupKind.SettledHandover => "settled at the till",
        PickupKind.ManagerOverride => "manager",
        PickupKind.KitchenServed => "served by kitchen",
        _ => string.Empty,
    };

    /// <summary>One line of the amendment history: "Cancelled Paneer Tikka", "Paneer Tikka 3 to 2", "Note changed on Dal".</summary>
    public static string AmendmentText(KitchenAmendmentDto a) => a.Kind switch
    {
        AmendKind.Cancel => $"Cancelled {a.OldQuantity} x {a.ItemName}",
        AmendKind.QtyReduce => $"{a.ItemName}: {a.OldQuantity} to {a.NewQuantity}",
        AmendKind.NoteFix => $"Note changed on {a.ItemName}",
        AmendKind.ModifierFix => $"Options changed on {a.ItemName}",
        _ => a.ItemName,
    };

    public static string Label(string action) => action switch
    {
        Accept => "Accept",
        Start => "Start",
        Ready => "Ready",
        Complete => "Picked",
        Recall => "Recall",
        Handover => "Hand over",
        Serve => "Served",
        _ => action.ToUpperInvariant(),
    };

    /// <summary>Search by table code, order number or ticket number (case-insensitive, a leading "#" ignored); empty matches everything.</summary>
    public static bool Matches(KitchenTicketDto ticket, string? query)
    {
        var q = query?.Trim().TrimStart('#');
        return string.IsNullOrEmpty(q)
            || ticket.TableCode.Contains(q, StringComparison.OrdinalIgnoreCase)
            || ticket.OrderNumber.ToString(System.Globalization.CultureInfo.InvariantCulture).Contains(q, StringComparison.Ordinal)
            || ticket.TicketNumber.Contains(q, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The words on the big button (the status badge keeps the short "Ready").</summary>
    public static string ButtonLabel(string action) => action == Ready ? "Mark ready" : Label(action);

    /// <summary>Splits the server's "Seat 4A · no onion" into ("Seat 4A", "no onion"); notes without a leading seat segment come back as (null, notes).</summary>
    public static (string? Seat, string? Note) SplitSeat(string? notes)
    {
        if (string.IsNullOrWhiteSpace(notes) || !notes.StartsWith("Seat ", StringComparison.Ordinal))
        {
            return (null, notes);
        }

        const string separator = " · ";
        var cut = notes.IndexOf(separator, StringComparison.Ordinal);
        var seat = cut < 0 ? notes : notes[..cut];
        if (seat.Length <= 5 || seat.IndexOf(' ', 5) >= 0)
        {
            return (null, notes);
        }

        var rest = cut < 0 ? null : notes[(cut + separator.Length)..].Trim();
        return (seat, string.IsNullOrEmpty(rest) ? null : rest);
    }

    public static bool IsAddedItems(KitchenTicketDto ticket) => ticket.BatchNumber > 1;

    private static int ReadInt(IEnumerable<SettingDto>? settings, string key, int fallback) =>
        int.TryParse(settings?.FirstOrDefault(s => s.Key == key)?.Value, out var value) && value > 0 ? value : fallback;
}
