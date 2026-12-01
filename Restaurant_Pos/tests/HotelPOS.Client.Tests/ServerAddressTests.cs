using HotelPOS.Client.Services;

namespace HotelPOS.Client.Tests;

/// <summary>Plain http carries the password and bearer tokens, so it is only accepted on the restaurant's own network.</summary>
public class ServerAddressTests
{
    [Theory]
    [InlineData("192.168.1.100:5000", "http://192.168.1.100:5000/")]
    [InlineData("http://10.0.0.5:5000", "http://10.0.0.5:5000/")]
    [InlineData("http://172.16.4.2:5000/", "http://172.16.4.2:5000/")]
    [InlineData("http://172.31.255.1:5000", "http://172.31.255.1:5000/")]
    [InlineData("http://169.254.10.10:5000", "http://169.254.10.10:5000/")]
    [InlineData("http://100.100.1.1:5000", "http://100.100.1.1:5000/")]
    [InlineData("http://localhost:5000", "http://localhost:5000/")]
    [InlineData("http://hotelpos-server:5000", "http://hotelpos-server:5000/")]
    [InlineData("http://pos.local:5000", "http://pos.local:5000/")]
    [InlineData("http://[fd00::10]:5000", "http://[fd00::10]:5000/")]
    [InlineData("https://hotelpos.example.com:5001", "https://hotelpos.example.com:5001/")]
    [InlineData("https://203.0.113.9:5001/ignored/path?x=1", null)]
    public void Accepts_LocalHttp_AndAnyHttps(string input, string? expected)
    {
        var ok = ServerAddress.TryNormalize(input, out var uri, out var error);

        if (expected is null)
        {
            ok.Should().BeFalse();
            error.Should().Contain("?");
        }
        else
        {
            ok.Should().BeTrue(error);
            uri.ToString().Should().Be(expected);
        }
    }

    [Theory]
    [InlineData("http://203.0.113.9:5000")]
    [InlineData("http://8.8.8.8")]
    [InlineData("http://172.32.0.1:5000")]
    [InlineData("http://192.169.1.1:5000")]
    [InlineData("http://pos.example.com")]
    [InlineData("pos.example.com:5000")]
    [InlineData("[2001:db8::1]:5000")]
    public void Rejects_PlainHttp_ToAnAddressOutsideTheLocalNetwork(string input)
    {
        ServerAddress.TryNormalize(input, out _, out var error).Should().BeFalse();
        error.Should().Contain("https");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("ftp://192.168.1.2")]
    public void Rejects_EmptyOrNonHttpAddresses(string input) =>
        ServerAddress.TryNormalize(input, out _, out var error).Should().BeFalse(error);
}
