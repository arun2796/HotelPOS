using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HotelPOS.Contracts.Reports;
using HotelPOS.Desktop.Modules.Billing;
using HotelPOS.Desktop.Modules.Common;
using HotelPOS.Desktop.Services.Api;
using HotelPOS.Desktop.Services.Navigation;

namespace HotelPOS.Desktop.Modules.Reports;

/// <summary>One line of the outstanding screen: a bill or invoice with a balance, with its age in words.</summary>
public sealed record OutstandingRow(OutstandingBillRowDto Row)
{
    public string BillText => Row.InvoiceNumber is { Length: > 0 } invoice ? $"{invoice} · #{Row.BillNumber}" : $"#{Row.BillNumber}";

    public string PlaceText => string.IsNullOrWhiteSpace(Row.TableCode) ? "Counter" : Row.TableCode;

    public string StatusText => Row.Status;

    public string WaiterText => Row.WaiterName;

    public string DateText => (Row.FinalizedAtUtc ?? Row.RequestedAtUtc).ToLocalTime().ToString("dd MMM HH:mm", CultureInfo.CurrentCulture);

    public string TotalText => Money.Format(Row.GrandTotal);

    public string PaidText => Money.Format(Row.Paid);

    public string BalanceText => Money.Format(Row.Balance);

    public string AgeText => Row.AgeHours switch
    {
        < 1m => "under an hour",
        < 48m => $"{decimal.Round(Row.AgeHours, 0).ToString("0", CultureInfo.CurrentCulture)} h",
        _ => $"{decimal.Round(Row.AgeHours / 24m, 0).ToString("0", CultureInfo.CurrentCulture)} days",
    };

    /// <summary>Sort key of the AGE column: hours, so "30 h" sorts before "3 days".</summary>
    public decimal AgeKey => Row.AgeHours;

    public bool IsOld => Row.AgeHours >= 24m;
}

/// <summary>
/// Phase 10 / Phase 18 gap (RPT-007): the outstanding screen. Open bills and issued invoices that still have a balance, oldest first, with the
/// total owed, so the owner sees what the day-end bridge calls "unpaid on today's invoices" and anything older. Reads
/// <c>GET api/reports/outstanding</c> (reports.view, managers); the balance is live, the window only bounds when the bill was created.
/// Opened from the Day End summary; not a sidebar module (the same rows are in Reports as "Outstanding" with export).
/// </summary>
public sealed partial class OutstandingViewModel : ViewModelBase, INavigationAware, IRefreshable
{
    private readonly IReportsApi _reports;
    private readonly INavigationService _navigation;
    private List<OutstandingRow> _all = new();

    public OutstandingViewModel(IReportsApi reports, INavigationService navigation)
    {
        _reports = reports;
        _navigation = navigation;
    }

    public ObservableCollection<OutstandingRow> Rows { get; } = new();

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private DateTime _from = DateTime.Today.AddDays(-30);

    [ObservableProperty]
    private DateTime _to = DateTime.Today;

    public string TotalText => Rupees.Format(Rows.Sum(r => r.Row.Balance));

    public string CountText => Plural.Count(Rows.Count, "bill");

    public string OldestText => Rows.Count == 0 ? "—" : Rows.OrderByDescending(r => r.Row.AgeHours).First().AgeText;

    public string Summary => Rows.Count == 0 ? "Nothing is owed." : $"{CountText} · {TotalText} owed · oldest {OldestText}";

    public Task OnNavigatedToAsync(object? parameter) => LoadAsync();

    public void OnNavigatedFrom()
    {
    }

    public Task RefreshAsync() => LoadAsync();

    partial void OnSearchTextChanged(string value) => Apply();

    [RelayCommand]
    private Task LoadAsync() => ExecuteAsync(async () =>
    {
        if (To < From)
        {
            ErrorMessage = "The end date is before the start date.";
            return;
        }

        var rows = await FetchAsync(_reports.GetRowsAsync<OutstandingBillRowDto>(
            ReportKeys.Outstanding, DateOnly.FromDateTime(From), DateOnly.FromDateTime(To)));
        if (rows is null)
        {
            return;
        }

        _all = rows.OrderByDescending(r => r.AgeHours).Select(r => new OutstandingRow(r)).ToList();
        Apply();
    });

    private void Apply()
    {
        var search = SearchText.Trim();
        Rows.Clear();
        foreach (var row in _all.Where(r => search.Length == 0
                     || r.BillText.Contains(search, StringComparison.OrdinalIgnoreCase)
                     || r.PlaceText.Contains(search, StringComparison.OrdinalIgnoreCase)
                     || r.WaiterText.Contains(search, StringComparison.OrdinalIgnoreCase)))
        {
            Rows.Add(row);
        }

        OnPropertyChanged(nameof(TotalText));
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(OldestText));
        OnPropertyChanged(nameof(Summary));
    }

    [RelayCommand]
    private Task OpenReportsAsync() => _navigation.NavigateToAsync(ModuleRegistry.Reports);

    [RelayCommand]
    private Task OpenDayEndAsync() => _navigation.NavigateToAsync(ModuleRegistry.DayEnd);
}
