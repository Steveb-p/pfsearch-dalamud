using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using PfSearch.Core.Ui;

namespace PfSearch.Core.Api;

/// <summary>
/// One sign-in through the browser: listens on a free port of this computer, for pfsear.ch to send the browser back to
/// with a code once the player allowed it (docs/plugin-api.md in tenebris-server). Nobody else can use the code: it
/// takes the verifier, which never leaves the plugin before the code is swapped for a token.
/// </summary>
public sealed class BrowserSignIn : IDisposable
{
    public static readonly TimeSpan Patience = TimeSpan.FromMinutes(5);

    private const int LongestRequest = 8192;
    private static readonly TimeSpan RequestPatience = TimeSpan.FromSeconds(10);

    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly string state = Random();
    private readonly string verifier = Random();

    /// <exception cref="SocketException">No port to listen on.</exception>
    public BrowserSignIn(string websiteBase)
    {
        this.listener.Start();
        var port = ((IPEndPoint)this.listener.LocalEndpoint).Port;
        this.Url = WebsiteLinks.Connect(websiteBase, port, this.state, Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(this.verifier))));
    }

    /// <summary>The page to open in the browser.</summary>
    public string Url { get; }

    /// <summary>Waits for the browser to come back, and tells the player there how it went.</summary>
    /// <param name="exchange">Swaps the code and the verifier for a token.</param>
    /// <returns>The token, or null when the player said no.</returns>
    /// <exception cref="PfSearchApiException">The exchange failed.</exception>
    public async Task<string?> WaitAsync(Func<string, string, CancellationToken, Task<string>> exchange, CancellationToken cancellationToken)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var answer = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var answering = 0;

        async Task HandleAsync(TcpClient client)
        {
            using (client)
            {
                try
                {
                    var stream = client.GetStream();
                    var query = await ReadQueryAsync(stream, stop.Token).ConfigureAwait(false);
                    if (query == null || !this.IsOurs(query) || Interlocked.Exchange(ref answering, 1) != 0)
                    {
                        await RespondAsync(stream, "404 Not Found", "Nothing here", "This address only takes one answer from pfsear.ch.", stop.Token).ConfigureAwait(false);
                        return;
                    }

                    if (!query.TryGetValue("code", out var code))
                    {
                        answer.TrySetResult(null);
                        await RespondAsync(stream, "200 OK", "Not connected", "You can close this tab and go back to the game.", cancellationToken).ConfigureAwait(false);
                        return;
                    }

                    string token;
                    try
                    {
                        token = await exchange(code, this.verifier, cancellationToken).ConfigureAwait(false);
                    }
                    catch (PfSearchApiException e)
                    {
                        answer.TrySetException(e);
                        await RespondAsync(stream, "200 OK", "Couldn't connect", e.Message, cancellationToken).ConfigureAwait(false);
                        return;
                    }

                    answer.TrySetResult(token);
                    await RespondAsync(stream, "200 OK", "Connected", "You can close this tab and go back to the game.", cancellationToken).ConfigureAwait(false);
                }
                catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
                {
                    // The browser went away, or sent nothing: it opens connections it may not use.
                }
                catch (Exception e)
                {
                    answer.TrySetException(e);
                }
            }
        }

        var handling = new List<Task>();
        try
        {
            while (!answer.Task.IsCompleted)
            {
                var accepting = this.listener.AcceptTcpClientAsync(stop.Token).AsTask();
                if (await Task.WhenAny(accepting, answer.Task).ConfigureAwait(false) == accepting)
                {
                    handling.Add(HandleAsync(await accepting.ConfigureAwait(false)));
                }
            }

            return await answer.Task.ConfigureAwait(false);
        }
        finally
        {
            stop.Cancel();
            this.listener.Stop();
            await Task.WhenAll(handling).ConfigureAwait(false);
        }
    }

    public void Dispose() => this.listener.Dispose();

    private bool IsOurs(Dictionary<string, string> query)
        => query.TryGetValue("state", out var given)
           && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given), Encoding.UTF8.GetBytes(this.state));

    /// <summary>The query of a <c>GET /</c>, or null for any other request.</summary>
    private static async Task<Dictionary<string, string>?> ReadQueryAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        patience.CancelAfter(RequestPatience);
        var buffer = new byte[LongestRequest];
        var length = 0;
        while (length < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(length), patience.Token).ConfigureAwait(false);
            length += read;
            if (read == 0 || buffer.AsSpan(0, length).IndexOf("\r\n\r\n"u8) >= 0)
            {
                break;
            }
        }

        var line = Encoding.ASCII.GetString(buffer, 0, length).Split("\r\n", 2)[0].Split(' ');
        if (line is not ["GET", var target, _] || !target.StartsWith("/?", StringComparison.Ordinal))
        {
            return null;
        }

        var query = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in target[2..].Split('&'))
        {
            var parts = pair.Split('=', 2);
            query[Uri.UnescapeDataString(parts[0])] = parts.Length == 2 ? Uri.UnescapeDataString(parts[1]) : "";
        }

        return query;
    }

    private static async Task RespondAsync(NetworkStream stream, string status, string title, string text, CancellationToken cancellationToken)
    {
        var body = Encoding.UTF8.GetBytes($$"""
            <!DOCTYPE html>
            <html lang="en">
            <head>
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width">
            <link rel="icon" href="data:,">
            <title>{{WebUtility.HtmlEncode(title)}} | pfsear.ch</title>
            <style>
            :root { color-scheme: light dark }
            body { display: grid; place-content: center; min-height: 90vh; margin: 0 1rem; font: 1.1rem/1.5 system-ui, sans-serif; text-align: center }
            h1 { margin: 0; font-size: 1.8rem }
            </style>
            </head>
            <body><h1>{{WebUtility.HtmlEncode(title)}}</h1><p>{{WebUtility.HtmlEncode(text)}}</p></body>
            </html>
            """);
        var head = Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\n"
                                           + "Cache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nConnection: close\r\n\r\n");
        await stream.WriteAsync(head, cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(body, cancellationToken).ConfigureAwait(false);
    }

    private static string Random() => Base64Url(RandomNumberGenerator.GetBytes(32));

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
