using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Tenebris.Core.Model;

namespace Tenebris.Core.Api;

/// <summary>A run together with the ETag tenebris sent for it.</summary>
public sealed record RunWithETag(Run Run, string ETag);

/// <summary>Result of a conditional <c>GET /api/plugin/runs/{id}</c>: either unchanged, or the new run.</summary>
public sealed record RunFetchResult(bool NotModified, RunWithETag? Fresh)
{
    public static RunFetchResult Unchanged { get; } = new(true, null);
}

public static class TenebrisJson
{
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web);
}

/// <summary>
/// The plugin API from docs/plugin-api.md: Bearer auth, ETag polling of one run, accept/decline.
/// Only ever talks to tenebris; nothing here touches the game.
/// </summary>
public sealed class TenebrisApiClient : IDisposable
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(15);

    private readonly HttpClient http;
    private readonly bool ownsHttpClient;

    public TenebrisApiClient(HttpMessageHandler handler, string userAgent, TimeSpan? timeout = null)
    {
        this.http = new HttpClient(handler, disposeHandler: true) { Timeout = timeout ?? DefaultTimeout };
        this.http.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
        this.http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        this.ownsHttpClient = true;
    }

    public void Dispose()
    {
        if (this.ownsHttpClient)
        {
            this.http.Dispose();
        }
    }

    public async Task<Me> GetMeAsync(TenebrisConnection connection, CancellationToken cancellationToken)
    {
        using var response = await this.SendAsync(connection, HttpMethod.Get, "/api/plugin/me", null, cancellationToken).ConfigureAwait(false);
        return await ReadBodyAsync<Me>(response, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<RunSummary>> GetRunsAsync(TenebrisConnection connection, CancellationToken cancellationToken)
    {
        using var response = await this.SendAsync(connection, HttpMethod.Get, "/api/plugin/runs", null, cancellationToken).ConfigureAwait(false);
        return await ReadBodyAsync<List<RunSummary>>(response, cancellationToken).ConfigureAwait(false);
    }

    /// <param name="etag">The ETag of the copy the caller already has (sent as <c>If-None-Match</c>), or null.</param>
    public async Task<RunFetchResult> GetRunAsync(TenebrisConnection connection, int runId, string? etag, CancellationToken cancellationToken)
    {
        var path = "/api/plugin/runs/" + runId.ToString(CultureInfo.InvariantCulture);
        using var response = await this.SendAsync(connection, HttpMethod.Get, path, etag, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotModified)
        {
            return RunFetchResult.Unchanged;
        }

        return new RunFetchResult(false, await ReadRunAsync(response, cancellationToken).ConfigureAwait(false));
    }

    public async Task<RunWithETag> AcceptRegistrationAsync(TenebrisConnection connection, int registrationId, CancellationToken cancellationToken)
    {
        var path = $"/api/plugin/registrations/{registrationId.ToString(CultureInfo.InvariantCulture)}/accept";
        using var response = await this.SendAsync(connection, HttpMethod.Post, path, null, cancellationToken).ConfigureAwait(false);
        return await ReadRunAsync(response, cancellationToken).ConfigureAwait(false);
    }

    public async Task<RunWithETag> DeclineRegistrationAsync(TenebrisConnection connection, int registrationId, CancellationToken cancellationToken)
    {
        var path = $"/api/plugin/registrations/{registrationId.ToString(CultureInfo.InvariantCulture)}/decline";
        using var response = await this.SendAsync(connection, HttpMethod.Post, path, null, cancellationToken).ConfigureAwait(false);
        return await ReadRunAsync(response, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Sends the request and throws <see cref="TenebrisApiException"/> for anything but 2xx/304.</summary>
    private async Task<HttpResponseMessage> SendAsync(TenebrisConnection connection, HttpMethod method, string path, string? ifNoneMatch, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(connection.Token))
        {
            throw new TenebrisApiException(TenebrisErrorKind.NotConfigured, "Paste your plugin token first (tenebris → Settings → Plugin tokens).");
        }

        using var request = new HttpRequestMessage(method, connection.Resolve(path));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", connection.Token.Trim());
        if (ifNoneMatch != null)
        {
            request.Headers.TryAddWithoutValidation("If-None-Match", ifNoneMatch);
        }

        if (method == HttpMethod.Post)
        {
            // The contract needs no body; send an explicit empty one so proxies don't reject a bodiless POST.
            request.Content = new ByteArrayContent([]);
        }

        HttpResponseMessage response;
        try
        {
            response = await this.http.SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException e)
        {
            throw new TenebrisApiException(TenebrisErrorKind.Timeout, $"tenebris didn't answer within {this.http.Timeout.TotalSeconds:0} s.", inner: e);
        }
        catch (HttpRequestException e)
        {
            throw new TenebrisApiException(TenebrisErrorKind.Network, $"Can't reach tenebris: {e.Message}", inner: e);
        }

        if (response.IsSuccessStatusCode || response.StatusCode == HttpStatusCode.NotModified)
        {
            return response;
        }

        using (response)
        {
            throw await ToExceptionAsync(response, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task<TenebrisApiException> ToExceptionAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        string? serverError = null;
        try
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(body))
            {
                serverError = JsonSerializer.Deserialize<ApiError>(body, TenebrisJson.Options)?.Error;
            }
        }
        catch (JsonException)
        {
            // Not the documented error body (a proxy's HTML page, say). The status code still tells us enough.
        }

        var status = response.StatusCode;
        var code = (int)status;
        return status switch
        {
            HttpStatusCode.Unauthorized => new TenebrisApiException(TenebrisErrorKind.Unauthorized,
                "Token invalid or revoked. Create a new one on your tenebris Settings page and paste it here.", status, serverError),
            HttpStatusCode.Forbidden => new TenebrisApiException(TenebrisErrorKind.Forbidden,
                "This run isn't led by the token's owner.", status, serverError),
            HttpStatusCode.NotFound => new TenebrisApiException(TenebrisErrorKind.NotFound,
                serverError ?? "Not found (was the run or registration deleted?).", status, serverError),
            HttpStatusCode.Conflict => new TenebrisApiException(TenebrisErrorKind.Conflict,
                serverError ?? "That conflicts with the run's current state.", status, serverError),
            _ => new TenebrisApiException(TenebrisErrorKind.Server,
                $"tenebris answered {code} {response.ReasonPhrase}" + (serverError != null ? $": {serverError}" : "."), status, serverError),
        };
    }

    private static async Task<RunWithETag> ReadRunAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var run = await ReadBodyAsync<Run>(response, cancellationToken).ConfigureAwait(false);

        // The contract builds the ETag from the revision as "<revision>"; fall back to that if a proxy stripped it.
        var etag = response.Headers.ETag?.ToString()
                   ?? "\"" + run.Revision.ToString(CultureInfo.InvariantCulture) + "\"";
        return new RunWithETag(run, etag);
    }

    private static async Task<T> ReadBodyAsync<T>(HttpResponseMessage response, CancellationToken cancellationToken)
        where T : class
    {
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            var value = await JsonSerializer.DeserializeAsync<T>(stream, TenebrisJson.Options, cancellationToken).ConfigureAwait(false);
            return value ?? throw new TenebrisApiException(TenebrisErrorKind.InvalidResponse, "tenebris sent an empty response.", response.StatusCode);
        }
        catch (JsonException e)
        {
            throw new TenebrisApiException(TenebrisErrorKind.InvalidResponse,
                "tenebris sent something that isn't the expected JSON. Is the URL right?", response.StatusCode, inner: e);
        }
    }
}
