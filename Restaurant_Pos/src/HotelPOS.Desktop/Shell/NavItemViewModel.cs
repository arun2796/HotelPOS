using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HotelPOS.Desktop.Services.Navigation;

namespace HotelPOS.Desktop.Shell;

public sealed partial class NavItemViewModel : ObservableObject
{
    private readonly Action<string>? _toggleGroup;

    public NavItemViewModel(ModuleDefinition module, bool showGroupHeader, bool showGroupDivider = false, Action<string>? toggleGroup = null)
    {
        Module = module;
        ShowGroupHeader = showGroupHeader;
        ShowGroupDivider = showGroupDivider;
        _toggleGroup = toggleGroup;
    }

    public ModuleDefinition Module { get; }

    public string Key => Module.Key;

    public string Title => Module.Title;

    public string Glyph => Module.Glyph;

    public string Group => Module.Group;

    /// <summary>The group header as the sidebar prints it: small capitals, like the mock-up's section labels.</summary>
    public string GroupLabel => Module.Group.ToUpperInvariant();

    /// <summary>The first visible item of a group carries the group's header.</summary>
    public bool ShowGroupHeader { get; }

    /// <summary>A divider above the header of every group but the first.</summary>
    public bool ShowGroupDivider { get; }

    /// <summary>False for modules that stay reachable (palette, links) but have no sidebar entry, e.g. Customers.</summary>
    public bool ShowInNav => Module.ShowInNav;

    public bool IsAvailable => Module.ViewModelType is not null;

    /// <summary>UIX-007: the group is folded (the shell sets it; never true in the compact rail, where there are no headers). The item itself is hidden.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsItemShown), nameof(ContainerVisible))]
    private bool _isFolded;

    /// <summary>Drives the chevron on the group header.</summary>
    [ObservableProperty]
    private bool _isGroupCollapsed;

    public bool IsItemShown => !IsFolded;

    /// <summary>The list container stays when it carries the group header, so a folded group can be unfolded again.</summary>
    public bool ContainerVisible => ShowInNav && (!IsFolded || ShowGroupHeader);

    /// <summary>Header tooltip and automation name.</summary>
    public string GroupToggleText => $"{Module.Group}: click to fold or unfold";

    [RelayCommand]
    private void ToggleGroup() => _toggleGroup?.Invoke(Module.Group);

    /// <summary>A count shown on the item (failed prints on Print Log); 0 hides it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBadge), nameof(BadgeText))]
    private int _badge;

    public bool HasBadge => Badge > 0;

    public string BadgeText => Badge > 99 ? "99+" : Badge.ToString(System.Globalization.CultureInfo.CurrentCulture);
}
