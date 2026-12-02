using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HotelPOS.Contracts.Drafts;
using HotelPOS.Contracts.Enums;
using HotelPOS.Desktop.Modules.Common;
using HotelPOS.Desktop.Services.Api;
using HotelPOS.Desktop.Services.Navigation;
using HotelPOS.Desktop.Services.Orders;

namespace HotelPOS.Desktop.Modules.Orders;

/// <summary>One unsent order kept on this terminal, as the draft list shows it.</summary>
public sealed class DraftRowViewModel
{
    public DraftRowViewModel(DraftSummary summary)
    {
        Summary = summary;
    }

    public DraftSummary Summary { get; }

    public DraftKey Key => Summary.Key;

    public string Title => Summary.Title;

    public DraftState State => Summary.State;

    public string StateText => Summary.StateText;

    public string ItemsText => Plural.Count(Summary.ItemCount, "item");

    public string? Message => Summary.State == DraftState.Failed ? Summary.Message : null;

    public bool HasMessage => !string.IsNullOrWhiteSpace(Message);

    public bool NeedsReview => Summary.NeedsReview;

    public string NeedsReviewText => DraftTerms.NeedsReview.Replace("—", "-");

    // A send that may already be in the kitchen is retried or checked, never thrown away from the list.
    public bool CanRetry => State == DraftState.WaitingForConfirmation;

    public bool CanDiscard => State != DraftState.WaitingForConfirmation;
}

/// <summary>
/// The drafts on this terminal for the signed-in user (Phase 6): Unsent / Waiting for confirmation / Failed with its message, with Resume,
/// Retry (same key, same body), Check status and Discard. Twin of the Android <c>DraftList</c>.
/// </summary>
public sealed partial class DraftListViewModel : ObservableObject
{
    private readonly ILocalDraftStore _drafts;
    private readonly INavigationService _navigation;
    private readonly LocalDraftRecovery _recovery;
    private readonly int _userId;

    public DraftListViewModel(ILocalDraftStore drafts, IOrdersApi ordersApi, INavigationService navigation, int userId)
    {
        _drafts = drafts;
        _navigation = navigation;
        _recovery = new LocalDraftRecovery(drafts, ordersApi);
        _userId = userId;
    }

    public ObservableCollection<DraftRowViewModel> Rows { get; } = new();

    public bool HasDrafts => Rows.Count > 0;

    public string HeaderText => $"{Plural.Count(Rows.Count, "draft")} on this terminal";

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    public void Reload()
    {
        Rows.Clear();
        foreach (var summary in _drafts.List(_userId))
        {
            Rows.Add(new DraftRowViewModel(summary));
        }

        OnPropertyChanged(nameof(HasDrafts));
        OnPropertyChanged(nameof(HeaderText));
    }

    [RelayCommand]
    private async Task ResumeAsync(DraftRowViewModel? row)
    {
        if (row is null)
        {
            return;
        }

        var key = row.Key;
        var draft = _drafts.Load(key);
        if (draft is null)
        {
            Reload();
            return;
        }

        var guests = Math.Max(1, draft.GuestCount);
        var context = key.Kind switch
        {
            DraftKind.Takeaway => new OrderBuilderContext(null, string.Empty, OrderBuilderMode.NewOrder, guests, OrderType: OrderType.Takeaway, DraftId: key.LocalId),
            DraftKind.Delivery => new OrderBuilderContext(null, string.Empty, OrderBuilderMode.NewOrder, guests, OrderType: OrderType.Delivery, DraftId: key.LocalId),
            DraftKind.DineInAppend => new OrderBuilderContext(key.TableId, draft.TableCode, draft.Mode == OrderBuilderMode.EditDraft ? OrderBuilderMode.EditDraft : OrderBuilderMode.AppendItems,
                guests, key.OrderId, draft.OrderNumber),
            _ => new OrderBuilderContext(key.TableId, draft.TableCode, OrderBuilderMode.NewOrder, guests),
        };
        await _navigation.NavigateToPageAsync<OrderBuilderViewModel>(context);
    }

    [RelayCommand]
    private async Task RetryAsync(DraftRowViewModel? row)
    {
        if (row is not null)
        {
            Apply(await _recovery.RetryAsync(row.Key));
        }
    }

    [RelayCommand]
    private async Task CheckStatusAsync(DraftRowViewModel? row)
    {
        if (row is not null)
        {
            Apply(await _recovery.CheckStatusAsync(row.Key));
        }
    }

    [RelayCommand]
    private Task DiscardAsync(DraftRowViewModel? row)
    {
        if (row is not null)
        {
            // Guarded: a draft that is waiting for confirmation is never thrown away from here.
            StatusMessage = _drafts.TryDelete(row.Key) ? string.Empty : "This draft is waiting for confirmation. Retry it or check its status first.";
            Reload();
        }

        return Task.CompletedTask;
    }

    private void Apply(DraftRecoveryOutcome outcome)
    {
        StatusMessage = outcome.Message;
        Reload();
    }
}
