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
