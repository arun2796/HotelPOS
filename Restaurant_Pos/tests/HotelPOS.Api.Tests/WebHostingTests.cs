using System.Net;
using FluentAssertions;
using HotelPOS.Api.Tests.Support;
using Xunit;

namespace HotelPOS.Api.Tests;

/// <summary>The product has two clients (WPF desktop, Android app). The API must not host a browser client: no /app shell,
/// no catch-all HTML fallback that could shadow an API, hub, media or update route.</summary>
public class WebHostingTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _factory;

    public WebHostingTests(ApiFactory factory)
    {
        _factory = factory;
    }

    [Theory]
    [InlineData("/app")]
    [InlineData("/app/")]
    [InlineData("/app/tables")]
    [InlineData("/app/kitchen/station")]
    [InlineData("/api/does-not-exist")]
    [InlineData("/hubs/does-not-exist")]
    [InlineData("/not-the-app")]
    public async Task NoRoute_ServesABrowserClientShell(string path)
    {
        var response = await _factory.CreateClient().GetAsync(path);

        response.StatusCode.Should().NotBe(HttpStatusCode.OK);
        if (response.Content.Headers.ContentType is { } type)
        {
            type.MediaType.Should().NotBe("text/html");
        }
    }

    [Theory]
    [InlineData("/api/auth/web/login")]
    [InlineData("/api/auth/web/refresh")]
    public async Task TheBrowserCookieSignInEndpoints_AreGone(string path)
    {
        var admin = await _factory.CreateAuthenticatedClientAsync("admin", ApiFactory.AdminPassword);
        var response = await admin.PostAsync(path, content: null);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
