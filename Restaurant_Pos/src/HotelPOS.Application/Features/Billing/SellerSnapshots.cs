using System.Text.Json;
using HotelPOS.Application.Common;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Contracts.Admin;
using HotelPOS.Contracts.Billing;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Billing;

// The seller block of an invoice is frozen when the invoice is issued (BIL-007, RPT-006): changing the restaurant name,
// address or GSTIN later must not rewrite an old invoice. Bills issued before Phase 10 have no snapshot and read live values.
internal static class SellerSnapshots
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public static async Task<string> CaptureAsync(IAppDbContext db, CancellationToken cancellationToken)
    {
        var settings = await db.Settings.AsNoTracking()
            .Where(s => s.Key == SettingKeys.RestaurantName || s.Key == SettingKeys.Address || s.Key == SettingKeys.Phone || s.Key == SettingKeys.Gstin)
            .ToDictionaryAsync(s => s.Key, s => s.Value, cancellationToken);
        var gstin = Contracts.Gst.Gstin.Normalize(settings.GetValueOrDefault(SettingKeys.Gstin));
        return JsonSerializer.Serialize(new BillSellerSnapshot
        {
            Name = settings.GetValueOrDefault(SettingKeys.RestaurantName),
            Address = settings.GetValueOrDefault(SettingKeys.Address),
            Phone = settings.GetValueOrDefault(SettingKeys.Phone),
            Gstin = string.IsNullOrEmpty(gstin) ? null : gstin,
            StateCode = Contracts.Gst.Gstin.StateCode(gstin),
        }, Options);
    }

    public static BillSellerSnapshot? Read(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<BillSellerSnapshot>(json, Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
