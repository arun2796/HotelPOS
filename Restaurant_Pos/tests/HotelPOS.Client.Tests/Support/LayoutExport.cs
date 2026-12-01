namespace HotelPOS.Client.Tests.Support;

/// <summary>Phase 6: when HOTELPOS_MARKUP_EXPORT names a folder, selected page tests save the rendered markup there so that
/// tools/layout-audit can load it with the real CSS in headless Chromium at phone and tablet viewports. Does nothing otherwise.</summary>
internal static class LayoutExport
{
    public const string Variable = "HOTELPOS_MARKUP_EXPORT";

    public static void Save(string name, string markup)
    {
        if (Environment.GetEnvironmentVariable(Variable) is not { Length: > 0 } folder)
        {
            return;
        }

        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, name + ".html"), markup);
    }
}
