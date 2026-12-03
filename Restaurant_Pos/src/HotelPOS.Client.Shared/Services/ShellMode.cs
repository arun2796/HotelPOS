using HotelPOS.Contracts.Security;

namespace HotelPOS.Client.Services;

/// <summary>Which set of screens (start page and bottom navigation) the signed-in user gets.</summary>
public enum ShellMode
{
    None,
    Waiter,
    Kitchen,
}

public static class ShellModes
{
    /// <summary>
    /// Decided from the server's roles and permissions, never the device type. The default Kitchen role also holds
    /// TablesView (to see where a ticket goes), so the Kitchen role wins over TablesView; a manager with both
    /// permissions but no Kitchen role works the floor.
    /// </summary>
    public static ShellMode For(WebAuthState auth)
    {
        if (auth.Has(Permissions.KitchenOperate) && (auth.IsInRole(Roles.Kitchen) || !auth.Has(Permissions.TablesView)))
        {
            return ShellMode.Kitchen;
        }

        return auth.Has(Permissions.TablesView) ? ShellMode.Waiter : ShellMode.None;
    }

    /// <summary>
    /// AND-006: the shell chrome follows the screen being shown. A kitchen route (when the user may operate the kitchen)
    /// draws the kitchen bar, a floor route (when the user may see tables) draws the waiter bar; a neutral page (settings,
    /// menu setup) keeps whichever shell the user came from, and the default is <see cref="For"/>.
    /// </summary>
    public static ShellMode ForRoute(WebAuthState auth, string relativePath, ShellMode last)
    {
        switch (FamilyOf(relativePath))
        {
            case ShellMode.Kitchen when auth.Has(Permissions.KitchenOperate):
                return ShellMode.Kitchen;
            case ShellMode.Waiter when auth.Has(Permissions.TablesView):
                return ShellMode.Waiter;
        }

        return last != ShellMode.None && CanUse(auth, last) ? last : For(auth);
    }

    /// <summary>Which screen family a route belongs to; neutral pages answer <see cref="ShellMode.None"/>.</summary>
    public static ShellMode FamilyOf(string relativePath)
    {
        var path = (relativePath ?? string.Empty).Split('?', '#')[0].Trim('/');
        var first = path.Split('/', 2)[0];
        return first switch
        {
            "kitchen" => ShellMode.Kitchen,
            "home" or "tables" or "my-orders" or "orders" => ShellMode.Waiter,
            _ => ShellMode.None,
        };
    }

    /// <summary>The permission check behind a "not available for your role" screen; neutral pages are open to any signed-in user.</summary>
    public static bool MayOpen(WebAuthState auth, string relativePath)
    {
        var path = (relativePath ?? string.Empty).Split('?', '#')[0].Trim('/');
        if (path == "menu-admin")
        {
            return auth.Has(Permissions.MenuManage) || auth.Has(Permissions.ImportRun)
                || auth.Has(Permissions.BillingSetupManage) || auth.Has(Permissions.MenuStationsManage);
        }

        return FamilyOf(path) switch
        {
            ShellMode.Kitchen => auth.Has(Permissions.KitchenOperate),
            ShellMode.Waiter => auth.Has(Permissions.TablesView),
            _ => true,
        };
    }

    /// <summary>The mode's screens are usable at all for this user.</summary>
    public static bool CanUse(WebAuthState auth, ShellMode mode) => mode switch
    {
        ShellMode.Kitchen => auth.Has(Permissions.KitchenOperate),
        ShellMode.Waiter => auth.Has(Permissions.TablesView),
        _ => false,
    };

    /// <summary>
    /// Whether the user is offered a switch to this mode: the Kitchen role also holds TablesView, so a cook is not offered
    /// the floor unless the role carries the waiter workspace permission as well.
    /// </summary>
    public static bool CanSwitchTo(WebAuthState auth, ShellMode mode) => mode switch
    {
        ShellMode.Kitchen => auth.Has(Permissions.KitchenOperate),
        ShellMode.Waiter => auth.Has(Permissions.TablesView) && (auth.Has(Permissions.WaiterWorkspace) || !auth.Has(Permissions.KitchenOperate)),
        _ => false,
    };

    /// <summary>Avatar letters from the display name: "Asha Rao" is "AR"; a bracketed label is not a surname, so "Arun (Waiter)" is "A".</summary>
    public static string Initials(string? displayName)
    {
        var name = displayName ?? string.Empty;
        var bracket = name.IndexOf('(', StringComparison.Ordinal);
        if (bracket > 0)
        {
            name = name[..bracket];
        }

        var words = name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => char.IsLetterOrDigit(w[0])).ToList();
        return words.Count switch
        {
            0 => "?",
            1 => words[0][..1].ToUpperInvariant(),
            _ => $"{words[0][0]}{words[1][0]}".ToUpperInvariant(),
        };
    }
}
