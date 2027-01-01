using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using PfSearch.Core.Api;

namespace PfSearch.Core.Tests;

public sealed class BrowserSignInTests : IDisposable
{
    private static readonly PfSearchConnection Connection = new("https://pfsearch.example.com", "old-token");

    private readonly BrowserSignIn signIn = new("https://pfsearch.example");
    private readonly HttpClient browser = new() { Timeout = TimeSpan.FromSeconds(10) };
    private readonly CancellationTokenSource timeout = new(TimeSpan.FromSeconds(20));

    private Dictionary<string, string> Asked => new Uri(this.signIn.Url).Query.TrimStart('?').Split('&').Select(p => p.Split('=', 2)).ToDictionary(p => p[0], p => p[1]);

    private string Callback => $"http://127.0.0.1:{this.Asked["port"]}/";

    public void Dispose()
    {
        this.signIn.Dispose();
        this.browser.Dispose();
        this.timeout.Dispose();
    }

    [Fact]
    public async Task TheCodeIsSwappedWithTheVerifierOfTheChallenge()
    {
        (string Code, string Verifier)? given = null;
        var waiting = this.signIn.WaitAsync((code, verifier, _) =>
        {
            given = (code, verifier);
            return Task.FromResult("new-token");
        }, this.timeout.Token);

        var page = await this.browser.GetStringAsync($"{this.Callback}?code=the-code&state={this.Asked["state"]}");

        Assert.Equal("new-token", await waiting);
        Assert.Contains("<h1>Connected</h1>", page);
        Assert.DoesNotContain("new-token", page);
        Assert.Equal("the-code", given!.Value.Code);
        var challenge = Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(given.Value.Verifier))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        Assert.Equal(this.Asked["challenge"], challenge);
        Assert.DoesNotContain(given.Value.Verifier, this.signIn.Url);
    }

    [Fact]
    public async Task CancellingInTheBrowserGivesNoToken()
    {
        var waiting = this.signIn.WaitAsync((_, _, _) => throw new InvalidOperationException("Nothing to swap"), this.timeout.Token);

        var page = await this.browser.GetStringAsync($"{this.Callback}?error=access_denied&state={this.Asked["state"]}");

        Assert.Null(await waiting);
        Assert.Contains("Not connected", page);
    }

    [Theory]
    [InlineData("?code=forged&state=another")]
    [InlineData("?code=forged")]
    [InlineData("favicon.ico")]
    [InlineData("")]
    public async Task OtherRequestsAreIgnored(string request)
    {
        var waiting = this.signIn.WaitAsync((code, _, _) => Task.FromResult("token for " + code), this.timeout.Token);

        using var ignored = await this.browser.GetAsync(this.Callback + request);
        Assert.Equal(HttpStatusCode.NotFound, ignored.StatusCode);
        Assert.False(waiting.IsCompleted);

        await this.browser.GetStringAsync($"{this.Callback}?code=real&state={this.Asked["state"]}");
        Assert.Equal("token for real", await waiting);
    }

    [Fact]
    public async Task AConnectionTheBrowserDoesntUseHoldsNothingUp()
    {
        var waiting = this.signIn.WaitAsync((_, _, _) => Task.FromResult("new-token"), this.timeout.Token);
        using var unused = new TcpClient();
        await unused.ConnectAsync(IPAddress.Loopback, int.Parse(this.Asked["port"]));

        await this.browser.GetStringAsync($"{this.Callback}?code=the-code&state={this.Asked["state"]}");

        Assert.Equal("new-token", await waiting.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task AFailedSwapIsToldInBothPlaces()
    {
        var waiting = this.signIn.WaitAsync((_, _, _) => throw new PfSearchApiException(PfSearchErrorKind.BadRequest, "It <expired>."), this.timeout.Token);

        var page = await this.browser.GetStringAsync($"{this.Callback}?code=the-code&state={this.Asked["state"]}");

        Assert.Contains("It &lt;expired&gt;.", page);
        Assert.Equal("It <expired>.", (await Assert.ThrowsAsync<PfSearchApiException>(() => waiting)).Message);
    }

    [Fact]
    public async Task GivingUpClosesThePort()
    {
        using var stop = new CancellationTokenSource();
        var waiting = this.signIn.WaitAsync((_, _, _) => Task.FromResult("new-token"), stop.Token);

        stop.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        await Assert.ThrowsAsync<HttpRequestException>(() => this.browser.GetAsync(this.Callback));
    }

    [Fact]
    public async Task SwapsTheCodeWithoutTheTokenFromBefore()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.Created, """{ "token": "new-token" }""");

        var token = await new PfSearchApiClient(handler, "PfSearch-Tests/1.0").ExchangeCodeAsync(Connection, "the-code", "the-verifier", this.timeout.Token);

        Assert.Equal("new-token", token);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://pfsearch.example.com/api/plugin/token", request.RequestUri!.AbsoluteUri);
        Assert.Null(request.Headers.Authorization);
    }

    [Fact]
    public async Task AnExpiredCodeIsntCalledABug()
    {
        var handler = new StubHandler().Respond(HttpStatusCode.BadRequest, """{ "error": "This sign-in has expired." }""");

        var e = await Assert.ThrowsAsync<PfSearchApiException>(() => new PfSearchApiClient(handler, "PfSearch-Tests/1.0").ExchangeCodeAsync(Connection, "the-code", "the-verifier", this.timeout.Token));

        Assert.Equal("This sign-in has expired.", e.Message);
    }

    [Theory]
    [InlineData(HttpStatusCode.NoContent)]
    [InlineData(HttpStatusCode.Unauthorized)]
    public async Task DisconnectingRevokesTheTokenUnlessItsRevokedAlready(HttpStatusCode answer)
    {
        var handler = new StubHandler().Respond(answer);

        await new PfSearchApiClient(handler, "PfSearch-Tests/1.0").RevokeTokenAsync(Connection, this.timeout.Token);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Delete, request.Method);
        Assert.Equal("Bearer old-token", request.Headers.Authorization?.ToString());
    }
}
