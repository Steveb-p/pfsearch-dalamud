using Tenebris.Core.Api;

namespace Tenebris.Core.Tests;

public class TenebrisServerTests
{
    [Theory]
    [InlineData(null, "https://pfsear.ch")]
    [InlineData("", "https://pfsear.ch")]
    [InlineData("   ", "https://pfsear.ch")]
    [InlineData(" http://localhost:8124 ", "http://localhost:8124")]
    public void AnOverrideReplacesTheServersUrl(string? overrideUrl, string expected)
        => Assert.Equal(expected, TenebrisServer.ApiUrl(overrideUrl));

    [Theory]
    [InlineData("https://pfsear.ch", true)]
    [InlineData("https://PFSEAR.ch/ ", true)]
    [InlineData("https://test.pfsear.ch", false)]
    [InlineData("http://pfsear.ch", false)]
    [InlineData("http://localhost:8124", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void OnlyItsOwnUrlIsTheServers(string? url, bool expected)
        => Assert.Equal(expected, TenebrisServer.IsUrl(url));

    [Theory]
    [InlineData(null, "token", true, true)]
    [InlineData(null, "", true, false)]
    [InlineData(null, "  ", true, false)]
    [InlineData("nonsense", "token", false, false)]
    public void TheServerIsReachableWithoutATokenButTheConnectionIsntComplete(string? overrideUrl, string token, bool hasServer, bool complete)
    {
        var connection = new TenebrisConnection(TenebrisServer.ApiUrl(overrideUrl), token);

        Assert.Equal(hasServer, connection.HasServer);
        Assert.Equal(complete, connection.IsComplete);
    }
}
