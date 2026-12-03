using System.Text.Json.Serialization;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Print;

namespace HotelPOS.Desktop.Services.Configuration;

public sealed class ClientSettings
{
    public string ApiBaseUrl { get; set; } = string.Empty;

    public Guid? DeviceId { get; set; }

    public string DeviceName { get; set; } = string.Empty;

    public DeviceType DeviceType { get; set; } = DeviceType.Waiter;

    public int? StationId { get; set; }

    public string Theme { get; set; } = "Light";

    // "Comfort" or "Compact"; null chooses from the terminal type (touch terminals get Comfort).
    public string? Density { get; set; }

    // Legacy (pre-BD-23 fixed sidebar); kept so existing settings files still load. See SidebarPreference.
    public bool SidebarCollapsed { get; set; }

    // BD-23 (Phase 14): null = automatic (compact rail below 1280 DIP), "Compact" or "Expanded" = the user pinned it with the toggle.
    public string? SidebarPreference { get; set; }

    // UIX-007 (Phase 14): sidebar groups the signed-in user folded, keyed by user name; a user with no entry gets the defaults (administrators: Devices and System folded).
    public Dictionary<string, List<string>> CollapsedNavGroups { get; set; } = new();

    public Dictionary<PrintDocumentType, PrinterProfile> Printers { get; set; } = new();

    // Phase 18 (PRN-008): one kitchen printer per preparation station, keyed by the station id; a station without an entry uses the Kot profile above.
    public Dictionary<int, PrinterProfile> KotPrinters { get; set; } = new();

    public bool AutoPrintKot { get; set; } = true;

    public bool AutoPrintInvoice { get; set; } = true;

    public bool AutoPrintReceipt { get; set; } = true;

    // Phase 22 P5: kitchen display shows the menu item's picture beside each ticket line. Off until a cook turns it on.
    public bool ShowTicketPictures { get; set; }

    // PF1/PF4: write start-up and screen-switch timings to the log (PERF lines). Off by default; HOTELPOS_PERF_TRACE=1 does the same.
    public bool PerformanceTrace { get; set; }

    [JsonIgnore]
    public bool IsConfigured => !string.IsNullOrWhiteSpace(ApiBaseUrl) && !string.IsNullOrWhiteSpace(DeviceName);

    public ClientSettings Clone()
    {
        var copy = (ClientSettings)MemberwiseClone();
        copy.Printers = new Dictionary<PrintDocumentType, PrinterProfile>(Printers);
        copy.KotPrinters = new Dictionary<int, PrinterProfile>(KotPrinters);
        copy.CollapsedNavGroups = CollapsedNavGroups.ToDictionary(p => p.Key, p => new List<string>(p.Value));
        return copy;
    }
}
