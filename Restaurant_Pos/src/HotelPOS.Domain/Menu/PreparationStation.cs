using HotelPOS.Domain.Common;

namespace HotelPOS.Domain.Menu;

public sealed class PreparationStation : BaseEntity
{
    private PreparationStation()
    {
    }

    public PreparationStation(string name, string code, int sortOrder)
    {
        Update(name, code, sortOrder);
        IsActive = true;
    }

    public string Name { get; private set; } = string.Empty;
    public string Code { get; private set; } = string.Empty;
    public int SortOrder { get; private set; }
    public bool IsActive { get; private set; }

    // Phase 49 (KIT-008): minutes Ready food may wait before the reminder; null = the Kitchen.PickupReminderMinutes setting, 0 = no reminder here.
    public int? PickupReminderMinutes { get; private set; }

    // Request semantics: null keeps, a negative value clears the override, 0 switches the reminder off, above 0 sets the minutes.
    public void SetPickupReminder(int? requested)
    {
        if (requested is null)
        {
            return;
        }

        PickupReminderMinutes = requested < 0 ? null : Math.Min(requested.Value, 240);
    }

    public void Update(string name, string code, int sortOrder)
    {
        Name = MenuGuard.Name(name, "Station name");
        Code = MenuGuard.Code(code, "Station code") ?? throw new DomainException("Station code is required.");
        SortOrder = sortOrder;
    }

    public void Activate() => IsActive = true;

    public void Deactivate() => IsActive = false;
}
