using System;
using System.Net;

namespace Tenebris.Core.Api;

public enum TenebrisErrorKind
{
    /// <summary>Base URL or token missing or malformed; no request was made.</summary>
    NotConfigured,

    /// <summary>401: no token, or it's unknown or revoked.</summary>
    Unauthorized,

    /// <summary>403: the recruitment isn't led by the token's owner, or the owner isn't a member of the Discord server.</summary>
    Forbidden,

    /// <summary>404: no such registration.</summary>
    NotFound,

    /// <summary>409: the change conflicts with the current state (including: the recruitment closed), or with a concurrent change.</summary>
    Conflict,

    /// <summary>Any other non-2xx status.</summary>
    Server,

    /// <summary>DNS, TLS, connection refused, ...</summary>
    Network,

    Timeout,

    /// <summary>2xx with a body that isn't the documented JSON.</summary>
    InvalidResponse,
}

public sealed class TenebrisApiException : Exception
{
    public TenebrisApiException(TenebrisErrorKind kind, string userMessage, HttpStatusCode? statusCode = null, string? serverError = null, Exception? inner = null)
        : base(userMessage, inner)
    {
        this.Kind = kind;
        this.StatusCode = statusCode;
        this.ServerError = serverError;
    }

    public TenebrisErrorKind Kind { get; }

    public HttpStatusCode? StatusCode { get; }

    /// <summary>The <c>error</c> field of the response body, when there was one.</summary>
    public string? ServerError { get; }

    /// <summary>Errors that won't go away by retrying until the leader changes something (token, membership).</summary>
    public bool IsPermanent => this.Kind is TenebrisErrorKind.NotConfigured or TenebrisErrorKind.Unauthorized
        or TenebrisErrorKind.Forbidden or TenebrisErrorKind.NotFound;
}
