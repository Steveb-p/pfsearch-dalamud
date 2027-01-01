using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using PfSearch.Core.Model;

namespace PfSearch.Core.Api;

public sealed partial class PfSearchApiClient
{
    /// <summary><c>POST /api/plugin/token</c>: swaps the code from the browser for a plugin token.</summary>
    public async Task<string> ExchangeCodeAsync(PfSearchConnection connection, string code, string verifier, CancellationToken cancellationToken)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(new { code, verifier }, PfSearchJson.Options);
        try
        {
            // Without the token from before: pfsear.ch turns down a request with a revoked one.
            using var response = await this.SendAsync(connection with { Token = "" }, HttpMethod.Post, "/api/plugin/token", null, json, cancellationToken, needsToken: false).ConfigureAwait(false);
            return (await ReadBodyAsync<NewPluginToken>(response, cancellationToken).ConfigureAwait(false)).Token;
        }
        catch (PfSearchApiException e) when (e is { Kind: PfSearchErrorKind.BadRequest, ServerError: { } why })
        {
            throw new PfSearchApiException(e.Kind, why, e.StatusCode, why, e);
        }
    }

    /// <summary><c>DELETE /api/plugin/token</c>: revokes the connection's token. One that doesn't work any more is fine too.</summary>
    public async Task RevokeTokenAsync(PfSearchConnection connection, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await this.SendAsync(connection, HttpMethod.Delete, "/api/plugin/token", null, null, cancellationToken).ConfigureAwait(false);
        }
        catch (PfSearchApiException e) when (e.Kind == PfSearchErrorKind.Unauthorized)
        {
        }
    }
}
