using HotelPOS.Contracts.Billing;

namespace HotelPOS.Desktop.Services.Api;

/// <summary>Phase 9 (BIL-011): the cashier workspace's extra lists (active and held orders, counter pickups).</summary>
public interface ICashierWorkspaceApi
{
    Task<ApiResult<CashierWorkspaceDto>> GetAsync(CancellationToken cancellationToken = default);
}

public sealed class CashierWorkspaceApi : ICashierWorkspaceApi
{
    private readonly IApiClient _api;

    public CashierWorkspaceApi(IApiClient api)
    {
        _api = api;
    }

    public Task<ApiResult<CashierWorkspaceDto>> GetAsync(CancellationToken cancellationToken = default) =>
        _api.GetAsync<CashierWorkspaceDto>("api/cashier/workspace", cancellationToken);
}
