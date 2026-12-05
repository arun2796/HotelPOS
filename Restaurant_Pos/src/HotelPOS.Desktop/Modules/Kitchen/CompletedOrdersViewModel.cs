using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Kitchen;
using HotelPOS.Contracts.Print;
using HotelPOS.Contracts.Security;
using HotelPOS.Desktop.Modules.Common;
using HotelPOS.Desktop.Services.Api;
using HotelPOS.Desktop.Services.Auth;
using HotelPOS.Desktop.Services.Navigation;
using HotelPOS.Desktop.Services.Printing;
using HotelPOS.Desktop.Services.Configuration;
using HotelPOS.Desktop.Services.Ui;

namespace HotelPOS.Desktop.Modules.Kitchen;

public sealed record CompletedTicketRow(KitchenTicketDto Ticket)
{
    public string StatusText => Ticket.Status == KitchenOrderStatus.Completed ? "Picked" : Ticket.Status.ToString();

    public string ItemsText => string.Join(", ", Ticket.Items.Where(i => !i.IsCancelled).Select(i => $"{i.Quantity} × {i.Name}"));

    // KIT-003/004: how the food left the pass. Null for tickets that were not picked (cancelled, or recalled and not yet done).
    public string PickupText => PickupKindText(Ticket.PickupKind);

    public static string PickupKindText(PickupKind? kind) => kind switch
    {
        PickupKind.WaiterPickup => "Waiter picked up",
        PickupKind.CounterHandover => "Handed over at the counter",
        PickupKind.SettledHandover => "Handed over (paid)",
        PickupKind.ManagerOverride => "Manager confirmed",
        PickupKind.KitchenServed => "Served by kitchen",
        _ => "—",
    };

    // KIT-006: the CANCEL / AMEND slips this ticket had after it was sent.
    public bool HasChanges => Ticket.AmendmentCount > 0;

    public string ChangesText => Ticket.AmendmentCount switch { 0 => "—", 1 => "1 change", var n => $"{n} changes" };

    public string CreatedText => Ticket.CreatedAtUtc.ToLocalTime().ToString("HH:mm", CultureInfo.CurrentCulture);

    public string WaitText => Minutes(Ticket.CreatedAtUtc, Ticket.AcceptedAtUtc ?? Ticket.StartedAtUtc);

    public string PrepText => Minutes(Ticket.StartedAtUtc, Ticket.ReadyAtUtc);

    public string TotalText => Minutes(Ticket.CreatedAtUtc, Ticket.CompletedAtUtc ?? Ticket.CancelledAtUtc);

    // UIX-008: numeric sort keys for the IN / WAIT / PREP / TOTAL columns (the text columns would sort "10 min" before "9 min").
    public DateTime CreatedSort => Ticket.CreatedAtUtc;

    public double WaitMinutes => Span(Ticket.CreatedAtUtc, Ticket.AcceptedAtUtc ?? Ticket.StartedAtUtc);

    public double PrepMinutes => Span(Ticket.StartedAtUtc, Ticket.ReadyAtUtc);

    public double TotalMinutes => Span(Ticket.CreatedAtUtc, Ticket.CompletedAtUtc ?? Ticket.CancelledAtUtc);

    private static double Span(DateTime? from, DateTime? to) => from is { } a && to is { } b ? Math.Max(0, (b - a).TotalMinutes) : -1;

    private static string Minutes(DateTime? from, DateTime? to) =>
        from is { } a && to is { } b ? $"{Math.Max(0, (int)Math.Round((b - a).TotalMinutes))} min" : "—";
}

public sealed partial class CompletedOrdersViewModel : ViewModelBase, INavigationAware, ISafetyPolled
{
    private readonly IKitchenApi _kitchenApi;
    private readonly IDocumentPrinter _printer;
    private readonly IAuthSession? _session;
    private readonly IClientSettingsService? _settings;
    private readonly IDialogService? _dialogs;

    public CompletedOrdersViewModel(
        IKitchenApi kitchenApi,
        IDocumentPrinter printer,
        IAuthSession? session = null,
        IClientSettingsService? settings = null,
        IDialogService? dialogs = null)
    {
        _dialogs = dialogs;
        _kitchenApi = kitchenApi;
        _printer = printer;
        _session = session;
        _settings = settings;
    }

    public bool IsReadOnlyMonitoring => _session?.User is { } user
        && (!user.Permissions.Contains(Permissions.KitchenOperate)
            || (user.Roles.Contains(Roles.Admin) && _settings?.Current.DeviceType == DeviceType.Admin));

    public ObservableCollection<CompletedTicketRow> Rows { get; } = new();

    [ObservableProperty]
    private string _summaryText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection), nameof(DetailTitle), nameof(DetailItems), nameof(DetailPickup))]
    private CompletedTicketRow? _selectedRow;

    public bool HasSelection => SelectedRow is not null;

    public string DetailTitle => SelectedRow is { } r ? $"{r.Ticket.TicketNumber} · {r.Ticket.TableCode} · {r.StatusText}" : string.Empty;

    public string DetailPickup => SelectedRow?.PickupText ?? string.Empty;

    public IReadOnlyList<string> DetailItems => SelectedRow is { } r
        ? r.Ticket.Items.Select(i => $"{(i.IsCancelled ? "(cancelled) " : string.Empty)}{i.Quantity} × {i.Name}{(string.IsNullOrWhiteSpace(i.Notes) ? string.Empty : " · " + i.Notes)}").ToList()
        : new List<string>();

    /// <summary>The amendment history of the selected ticket (empty when it has none or the server does not list them).</summary>
    public ObservableCollection<AmendmentLine> Amendments { get; } = new();

    [ObservableProperty]
    private string _amendmentsNote = string.Empty;

    partial void OnSelectedRowChanged(CompletedTicketRow? value) => _ = LoadAmendmentsAsync(value);

    private async Task LoadAmendmentsAsync(CompletedTicketRow? row)
    {
        Amendments.Clear();
        AmendmentsNote = string.Empty;
        if (row is null || !row.HasChanges)
        {
            return;
        }

        var result = await _kitchenApi.GetAmendmentsAsync(row.Ticket.Id);
        if (SelectedRow != row)
        {
            return;
        }

        if (!result.Success || result.Data is null)
        {
            AmendmentsNote = $"{row.ChangesText} after it was sent. The list of changes is not available from this server.";
            return;
        }

        foreach (var amendment in result.Data.OrderBy(a => a.CreatedAtUtc))
        {
            Amendments.Add(new AmendmentLine(amendment));
        }
    }

    public Task OnNavigatedToAsync(object? parameter) => RefreshAsync();

    public void OnNavigatedFrom()
    {
    }

    public async Task RefreshAsync()
    {
        var today = await FetchAsync(_kitchenApi.GetCompletedAsync(null));
        if (today is null)
        {
            return;
        }

        ErrorMessage = null;
        Rows.Clear();
        foreach (var ticket in today.Tickets)
        {
            Rows.Add(new CompletedTicketRow(ticket));
        }

        var completed = today.Tickets.Where(t => t.Status == KitchenOrderStatus.Completed && t.StartedAtUtc is not null && t.ReadyAtUtc is not null).ToList();
        var average = completed.Count == 0 ? 0 : completed.Average(t => (t.ReadyAtUtc!.Value - t.StartedAtUtc!.Value).TotalMinutes);
        SummaryText = $"{Rows.Count} tickets today · average preparation {Math.Round(average)} min";
    }

    [RelayCommand]
    private Task RefreshListAsync() => RefreshAsync();

    [RelayCommand]
    private async Task ReprintAsync(CompletedTicketRow? row)
    {
        if (row is null)
        {
            return;
        }

        // KOT reprint reason: the kitchen is told it is not a new order and the reason goes to the audit log. Without a dialog service
        // (tests, headless) the ticket is printed as before.
        if (_dialogs is null)
        {
            await _printer.PrintAsync(PrintDocumentType.Kot, row.Ticket.Id);
            return;
        }

        var reason = await _dialogs.PromptAsync("Reprint kitchen ticket", "Why is the ticket printed again? It prints as REPRINT - NOT A NEW ORDER and the reason is recorded.", "Reprint");
        if (!string.IsNullOrWhiteSpace(reason))
        {
            await _printer.ReprintAsync(PrintDocumentType.Kot, row.Ticket.Id, reason.Trim());
        }
    }
}

/// <summary>One CANCEL / AMEND slip of a ticket, in words: what changed, when, why and whether the portions were written off.</summary>
public sealed record AmendmentLine(KitchenAmendmentDto Amendment)
{
    public string Title => Amendment.Kind switch
    {
        AmendKind.Cancel => $"Cancelled {Amendment.OldQuantity} × {Amendment.ItemName}",
        AmendKind.QtyReduce => $"{Amendment.ItemName}: {Amendment.OldQuantity} → {Amendment.NewQuantity}",
        AmendKind.NoteFix => $"{Amendment.ItemName}: note changed",
        AmendKind.ModifierFix => $"{Amendment.ItemName}: options changed",
        _ => Amendment.ItemName,
    };

    public string Detail => string.Join(" · ", new[]
    {
        Amendment.SlipNumber,
        Amendment.CreatedAtUtc.ToLocalTime().ToString("HH:mm", CultureInfo.CurrentCulture),
        Amendment.Kind == AmendKind.NoteFix ? $"\"{Amendment.OldNote}\" → \"{Amendment.NewNote}\"" : null,
        string.IsNullOrWhiteSpace(Amendment.Reason) ? null : Amendment.Reason,
        Amendment.WasteRecorded ? "written off" : null,
    }.Where(part => !string.IsNullOrEmpty(part)));
}
