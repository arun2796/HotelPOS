using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Contracts.Admin;
using HotelPOS.Domain.Billing;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Infrastructure.Persistence;

public sealed class InvoiceNumberService : IInvoiceNumberService
{
    private readonly AppDbContext _db;

    public InvoiceNumberService(AppDbContext db)
    {
        _db = db;
    }

    public async Task<string> NextAsync(DateTime nowUtc, CancellationToken cancellationToken = default)
    {
        if (_db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("Invoice numbers are gap-free only inside the finalisation transaction.");
        }

        var settings = await _db.Settings.AsNoTracking()
            .Where(s => s.Key == SettingKeys.InvoicePrefix || s.Key == SettingKeys.InvoiceResetPolicy
                || s.Key == SettingKeys.BillingInvoiceResetPeriod || s.Key == SettingKeys.BusinessTimeZoneId
                || s.Key == SettingKeys.BusinessDayStartTime)
            .ToDictionaryAsync(s => s.Key, s => s.Value, cancellationToken);
        // The venue's zone (BD-24, BIL-008), not the server's: the invoice month and period follow the business, wherever the server is.
        var local = TimeZoneInfo.ConvertTimeFromUtc(nowUtc, HotelPOS.Domain.Common.BusinessTimeZone.Resolve(settings.GetValueOrDefault(SettingKeys.BusinessTimeZoneId)));
        // RPT-010: an invoice issued at 01:30 on 1 April belongs to business day 31 March (the day GSTR-1 dates it), so its number carries March.
        var start = TimeOnly.TryParseExact(settings.GetValueOrDefault(SettingKeys.BusinessDayStartTime), "HH:mm", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var parsedStart)
            ? parsedStart
            : HotelPOS.Domain.Common.BusinessDay.DefaultStart;
        local = HotelPOS.Domain.Common.BusinessDay.Of(local, start).ToDateTime(TimeOnly.FromDateTime(local));
        var period = InvoiceNumberFormatter.PeriodKey(settings.GetValueOrDefault(SettingKeys.InvoiceResetPolicy), local, settings.GetValueOrDefault(SettingKeys.BillingInvoiceResetPeriod));

        // The upsert locks the period's row until commit, so concurrent finalisations take numbers one after another
        // and a rollback hands the number back. Changing the reset period mid-year restarts the count under a new key;
        // the loop skips a number that already exists so it never collides with one issued under the old key.
        for (var attempt = 0; attempt < 1000; attempt++)
        {
            var numbers = await _db.Database.SqlQuery<long>($"""
                INSERT INTO "InvoiceCounters" ("Period", "LastNumber") VALUES ({period}, 1)
                ON CONFLICT ("Period") DO UPDATE SET "LastNumber" = "InvoiceCounters"."LastNumber" + 1
                RETURNING "LastNumber" AS "Value"
                """).ToListAsync(cancellationToken);
            var number = InvoiceNumberFormatter.Format(settings.GetValueOrDefault(SettingKeys.InvoicePrefix), local, numbers.Single());
            if (!await _db.Bills.AnyAsync(b => b.InvoiceNumber == number, cancellationToken))
            {
                return number;
            }
        }

        throw new InvalidOperationException("Could not find a free invoice number.");
    }
}
