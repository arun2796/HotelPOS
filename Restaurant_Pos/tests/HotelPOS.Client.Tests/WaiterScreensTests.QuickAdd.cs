using Bunit;
using HotelPOS.Client.Pages.Waiter;

namespace HotelPOS.Client.Tests;

public sealed partial class WaiterScreensTests
{
    // 2026-12-07: the first tap on a plain dish adds it with no sheet; dishes with options or several portions still open one.
    private static async Task ConfirmSheetIfOpenAsync(IRenderedComponent<OrderBuilderPage> page)
    {
        if (page.FindAll("[data-testid=options-confirm]").FirstOrDefault() is { } confirm)
        {
            await page.InvokeAsync(() => confirm.Click());
        }
    }
}
