using Tenebris.Core.Api;

namespace Tenebris.Core.Tests;

public class TenebrisServersTests
{
    [Theory]
    [InlineData(TenebrisServer.Production, "https://pfsear.ch", "pfsear.ch")]
    [InlineData(TenebrisServer.Test, "https://test.pfsear.ch", "test.pfsear.ch")]
    public void EachServerHasItsUrl(TenebrisServer server, string url, string name)
    {
        Assert.Equal(url, TenebrisServers.Url(server));
        Assert.Equal(name, TenebrisServers.Name(server));
    }

    [Theory]
    [InlineData(null, "https://test.pfsear.ch")]
    [InlineData("", "https://test.pfsear.ch")]
    [InlineData("   ", "https://test.pfsear.ch")]
    [InlineData(" http://localhost:8124 ", "http://localhost:8124")]
    public void AnOverrideReplacesTheServersUrl(string? overrideUrl, string expected)
        => Assert.Equal(expected, TenebrisServers.ApiUrl(TenebrisServer.Test, overrideUrl));

    [Theory]
    [InlineData("https://pfsear.ch", TenebrisServer.Production)]
    [InlineData("https://PFSEAR.ch/ ", TenebrisServer.Production)]
    [InlineData("https://test.pfsear.ch/", TenebrisServer.Test)]
    [InlineData("http://pfsear.ch", null)]
    [InlineData("http://localhost:8124", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void OnlyTheServersOwnUrlsMatch(string? url, TenebrisServer? expected)
        => Assert.Equal(expected, TenebrisServers.Match(url));

    [Fact]
    public void AServersUrlIsACompleteConnection()
        => Assert.True(new TenebrisConnection(TenebrisServers.ApiUrl(TenebrisServer.Production, null), "token").IsComplete);
}
