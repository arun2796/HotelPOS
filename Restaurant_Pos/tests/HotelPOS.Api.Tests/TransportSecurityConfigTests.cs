using System.Xml.Linq;

namespace HotelPOS.Api.Tests;

// Final gap closure (SEC-011, TLS): plain HTTP on the staff LAN is a DOCUMENTED design choice (a venue without certificates must work); HTTPS is
// supported by configuring a Kestrel HTTPS endpoint (HSTS follows it, see HstsTests). What must never loosen silently: the release Android build
// trusting user-installed CAs (anyone able to install a CA on the phone could read HTTPS traffic), and the LAN exception losing its documentation.
public class TransportSecurityConfigTests
{
    [Fact]
    public void AndroidReleaseConfig_TrustsOnlySystemCAs_UserCAsAreDebugOnly()
    {
        var path = Path.Combine(Root(), "src", "HotelPOS.Android", "Platforms", "Android", "Resources", "xml", "network_security_config.xml");
        var config = XDocument.Load(path).Root!;

        var baseAnchors = config.Element("base-config")!.Element("trust-anchors")!.Elements("certificates").Select(c => (string?)c.Attribute("src")).ToList();
        baseAnchors.Should().Contain("system").And.NotContain("user", "release builds must not trust user-installed CAs");

        var debugAnchors = config.Element("debug-overrides")!.Element("trust-anchors")!.Elements("certificates").Select(c => (string?)c.Attribute("src")).ToList();
        debugAnchors.Should().Contain("user", "development against an internal root CA keeps working (debug builds only)");
    }

    [Fact]
    public void TheCleartextLanException_IsDocumented_AndTheServerListensOnHttpByConfiguration()
    {
        var doc = File.ReadAllText(Path.Combine(Root(), "docs", "ops", "02-lan-and-firewall.md"));
        doc.Should().Contain("Cleartext on the LAN");

        var settings = File.ReadAllText(Path.Combine(Root(), "src", "HotelPOS.Api", "appsettings.json"));
        settings.Should().Contain("http://[::]:5000", "the supported LAN baseline is HTTP on IPv4 and IPv6 (dual-mode, so localhost never waits for an IPv6 retry); HTTPS is added through Kestrel:Endpoints:Https");
    }

    private static string Root()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "HotelPOS.sln")))
        {
            directory = directory.Parent;
        }

        return directory!.FullName;
    }
}
