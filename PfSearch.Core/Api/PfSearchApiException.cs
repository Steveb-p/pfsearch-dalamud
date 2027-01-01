using System;
using System.Collections.Generic;
using System.Net;
using PfSearch.Core.Model;

namespace PfSearch.Core.Api;

public enum PfSearchErrorKind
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

    /// <summary>400 (body isn't JSON) or 415 (no <c>Content-Type: application/json</c>): the plugin sent something malformed.</summary>
    BadRequest,

    /// <summary>422: the request body doesn't hold up; see <see cref="PfSearchApiException.Violations"/>.</summary>
    Invalid,

    /// <summary>404 on an endpoint the server doesn't have yet: this pfsear.ch doesn't support it.</summary>
    Unsupported,
}

public sealed class PfSearchApiException : Exception
{
    public PfSearchApiException(
        PfSearchErrorKind kind,
        string userMessage,
        HttpStatusCode? statusCode = null,
        string? serverError = null,
        Exception? inner = null,
        IReadOnlyList<Violation>? violations = null)
        : base(userMessage, inner)
    {
        this.Kind = kind;
        this.StatusCode = statusCode;
        this.ServerError = serverError;
        this.Violations = violations ?? [];
    }

    public PfSearchErrorKind Kind { get; }

    public HttpStatusCode? StatusCode { get; }

    /// <summary>The <c>error</c> field of the response body, when there was one.</summary>
    public string? ServerError { get; }

    /// <summary>On a 422: what's wrong with the request body, field by field.</summary>
    public IReadOnlyList<Violation> Violations { get; }

    /// <summary>Errors that won't go away by retrying until the leader changes something (token, membership).</summary>
    public bool IsPermanent => this.Kind is PfSearchErrorKind.NotConfigured or PfSearchErrorKind.Unauthorized
        or PfSearchErrorKind.Forbidden or PfSearchErrorKind.NotFound;
}
