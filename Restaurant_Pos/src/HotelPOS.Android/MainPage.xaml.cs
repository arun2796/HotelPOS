namespace HotelPOS.Android;

public partial class MainPage : ContentPage
{
    public MainPage()
    {
        InitializeComponent();
        // BlazorWebView hosts the app under https://0.0.0.0/, while the restaurant LAN server runs on http://:5000.
        // Without AlwaysAllow, Android WebView blocks http:// menu dish images as mixed content.
        blazorWebView.BlazorWebViewInitialized += (_, e) =>
        {
#if ANDROID
            e.WebView.Settings.MixedContentMode = global::Android.Webkit.MixedContentHandling.AlwaysAllow;

            // AND-005: follow the system font size (capped at 130 % so the fixed-height bars keep fitting) and let staff
            // pinch-zoom; rem type in responsive.css scales with both. The page keeps double-tap zoom off (touch-action).
            var fontScale = e.WebView.Context?.Resources?.Configuration?.FontScale ?? 1f;
            e.WebView.Settings.TextZoom = Math.Clamp((int)Math.Round(fontScale * 100), 100, 130);
            e.WebView.Settings.SetSupportZoom(true);
            e.WebView.Settings.BuiltInZoomControls = true;
            e.WebView.Settings.DisplayZoomControls = false;
#endif
        };
    }
}
