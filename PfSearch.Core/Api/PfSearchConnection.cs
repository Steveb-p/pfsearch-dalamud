using System;

namespace PfSearch.Core.Api;

/// <summary>Where pfsear.ch lives and which plugin token to use. Immutable, so a poll in flight keeps its settings.</summary>
public sealed record PfSearchConnection(string BaseUrl, string Token)
{
    /// <summary>There's a server to ask, which is enough for what anyone may look up; the rest takes <see cref="IsComplete"/>.</summary>
    public bool HasServer => this.TryGetBaseUri(out _);

    public bool HasToken => !string.IsNullOrWhiteSpace(this.Token);

    public bool IsComplete => this.HasServer && this.HasToken;

    /// <summary>True for plain http to anything but a loopback host: the token would travel unencrypted.</summary>
    public bool IsInsecure => this.TryGetBaseUri(out var uri) && uri.Scheme == Uri.UriSchemeHttp && !uri.IsLoopback;

    public bool TryGetBaseUri(out Uri uri)
    {
        var text = (this.BaseUrl ?? "").Trim();
        if (Uri.TryCreate(text, UriKind.Absolute, out var parsed)
            && (parsed.Scheme == Uri.UriSchemeHttps || parsed.Scheme == Uri.UriSchemeHttp)
            && string.IsNullOrEmpty(parsed.Query)
            && string.IsNullOrEmpty(parsed.Fragment))
        {
            uri = parsed;
            return true;
        }

        uri = null!;
        return false;
    }

    /// <summary>Joins the base URL (which may carry a path prefix) with an API path such as <c>/api/plugin/me</c>.</summary>
    public Uri Resolve(string path)
    {
        if (!this.TryGetBaseUri(out var baseUri))
        {
            throw new PfSearchApiException(PfSearchErrorKind.NotConfigured, "The pfsear.ch URL override isn't a valid http(s) URL (e.g. http://localhost:8124). Clear it to use pfsear.ch.");
        }

        var root = baseUri.GetLeftPart(UriPartial.Path).TrimEnd('/');
        return new Uri(root + "/" + path.TrimStart('/'), UriKind.Absolute);
    }
}
