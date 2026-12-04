using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Content.Res;
using Android.OS;
using Android.Views;
using AndroidX.Activity;
using AndroidX.Core.View;

namespace HotelPOS.Android;

[Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, LaunchMode = LaunchMode.SingleTask, WindowSoftInputMode = SoftInput.AdjustResize,
    ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
public class MainActivity : MauiAppCompatActivity
{
    // The shell's page background (tokens.css --bg), light and dark: the strip behind the status bar is painted with it.
    private const string LightBackground = "#F4F7FB";
    private const string DarkBackground = "#0F1623";

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        // A POS screen must not go dark mid-service: kitchen tablets stay on, phones follow when the app is in front.
        Window?.AddFlags(WindowManagerFlags.KeepScreenOn);
        ApplySystemBarInsets();
        TakeRoute(Intent);
        // The hardware Back button walks back through the pages the web view has shown; only at the first page does it
        // send the app to the background (it used to leave the app from any depth).
        OnBackPressedDispatcher.AddCallback(this, new BackThroughWebHistory(this));
    }

    // The Back key is taken here, before the view tree sees it. The web view answers a Back key itself by walking its own page
    // history whenever it has any, so on every page but the first the callback above never ran: Back left the page and an open
    // sheet or menu stayed on screen (AND-007 only worked on the first page). Routing the key to the dispatcher gives the
    // callback its order: open sheet, then page history, then the background. (The keyboard, if shown, takes Back first.)
    public override bool DispatchKeyEvent(KeyEvent? e)
    {
        if (e is { KeyCode: Keycode.Back })
        {
            if (e.Action == KeyEventActions.Up && !e.IsCanceled)
            {
                OnBackPressedDispatcher.OnBackPressed();
            }

            return true;
        }

        return base.DispatchKeyEvent(e);
    }

    // A tapped system notification carries the page to open; Routes.razor picks it up once the app is in front.
    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        TakeRoute(intent);
    }

    protected override void OnResume()
    {
        base.OnResume();
        Services.AppState.InForeground = true;
        Services.AppState.RouteRequested?.Invoke();
    }

    protected override void OnPause()
    {
        Services.AppState.InForeground = false;
        base.OnPause();
    }

    private static void TakeRoute(Intent? intent)
    {
        var route = intent?.GetStringExtra(Services.AppState.RouteExtra);
        if (!string.IsNullOrEmpty(route))
        {
            Services.AppState.PendingRoute = route;
            intent!.RemoveExtra(Services.AppState.RouteExtra);
        }
    }

    public override void OnConfigurationChanged(Configuration newConfig)
    {
        base.OnConfigurationChanged(newConfig);
        PaintSystemBars();
    }

    // Android 15+ (target SDK 35+) draws the app edge to edge. The web view does not see the safe areas, so without
    // this the top bar sits under the status bar and the bottom navigation under the gesture bar: the content view is
    // padded by the system bars instead, and the strips behind them take the page background.
    private void ApplySystemBarInsets()
    {
        var content = FindViewById(global::Android.Resource.Id.Content);
        if (content is null || Window is null)
        {
            return;
        }

        ViewCompat.SetOnApplyWindowInsetsListener(content, new SystemBarsPadding());
        PaintSystemBars();
    }

    private void PaintSystemBars()
    {
        if (Window is null)
        {
            return;
        }

        var dark = (Resources?.Configuration?.UiMode & UiMode.NightMask) == UiMode.NightYes;
        var background = global::Android.Graphics.Color.ParseColor(dark ? DarkBackground : LightBackground);
        Window.DecorView.SetBackgroundColor(background);
        var controller = WindowCompat.GetInsetsController(Window, Window.DecorView);
        if (controller is not null)
        {
            controller.AppearanceLightStatusBars = !dark;
            controller.AppearanceLightNavigationBars = !dark;
        }
    }

    private sealed class BackThroughWebHistory : OnBackPressedCallback
    {
        private readonly MainActivity _activity;

        public BackThroughWebHistory(MainActivity activity)
            : base(true)
        {
            _activity = activity;
        }

        public override void HandleOnBackPressed()
        {
            // AND-007: an open sheet or drawer takes the first Back.
            if (Services.AppState.BackHandler?.Invoke() == true)
            {
                return;
            }

            if (FindWebView(_activity.Window?.DecorView) is { } web && web.CanGoBack())
            {
                web.GoBack();
                return;
            }

            _activity.MoveTaskToBack(true);
        }

        private static global::Android.Webkit.WebView? FindWebView(global::Android.Views.View? view)
        {
            if (view is global::Android.Webkit.WebView web)
            {
                return web;
            }

            if (view is ViewGroup group)
            {
                for (var i = 0; i < group.ChildCount; i++)
                {
                    if (FindWebView(group.GetChildAt(i)) is { } found)
                    {
                        return found;
                    }
                }
            }

            return null;
        }
    }

    private sealed class SystemBarsPadding : Java.Lang.Object, IOnApplyWindowInsetsListener
    {
        public WindowInsetsCompat? OnApplyWindowInsets(global::Android.Views.View? view, WindowInsetsCompat? insets)
        {
            if (view is null || insets is null)
            {
                return insets;
            }

            var bars = insets.GetInsets(WindowInsetsCompat.Type.SystemBars() | WindowInsetsCompat.Type.DisplayCutout());
            // AND-004: the on-screen keyboard is an inset too. While it is up the bottom padding is the keyboard's height
            // (it already covers the gesture bar), so the web view shrinks above it and the focused field and the sheet's
            // primary button stay visible; the page scrolls the focused field into view (viewport.js).
            // Older Android (before 15, which forces edge to edge) shrinks the window itself for the keyboard (adjustResize), so
            // adding the keyboard height again would leave a gap above it: the inset is applied only where the system does not.
            var ime = (int)global::Android.OS.Build.VERSION.SdkInt >= 30 ? insets.GetInsets(WindowInsetsCompat.Type.Ime()) : null;
            if (bars is not null)
            {
                view.SetPadding(bars.Left, bars.Top, bars.Right, Math.Max(bars.Bottom, ime?.Bottom ?? 0));
            }
            return WindowInsetsCompat.Consumed;
        }
    }
}
