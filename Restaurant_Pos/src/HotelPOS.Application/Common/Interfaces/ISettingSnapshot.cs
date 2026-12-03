namespace HotelPOS.Application.Common.Interfaces;

// PERF-005 (Phase 16 gap): a unit of work that reads several settings (an order, a bill, a payment) used to run one query per
// key. A context that implements this loads the whole (small) settings table once per scope and answers from memory; it drops the
// copy whenever the same context saves a Setting row. Other scopes see a change on their next request. SettingReader falls back
// to a plain query for a context that does not implement it (test doubles).
public interface ISettingSnapshot
{
    Task<string?> GetSettingAsync(string key, CancellationToken cancellationToken);
}
