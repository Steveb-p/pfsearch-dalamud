using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using PfSearch.Core.Browsing;
using PfSearch.Core.Model;
using PfSearch.Core.Reconciliation;

namespace PfSearch.Core.Api;

/// <summary>A recruitment together with the ETag pfsear.ch sent for it (<c>"&lt;id&gt;-&lt;revision&gt;"</c>).</summary>
public sealed record RecruitmentWithETag(Recruitment Recruitment, string ETag);

public enum RecruitmentFetchKind
{
    /// <summary>200: the open recruitment (new, or changed since the ETag sent).</summary>
    Fresh,

    /// <summary>304: still the same open recruitment, unchanged.</summary>
    NotModified,

    /// <summary>204: the leader has no open recruitment.</summary>
    NoneOpen,
}

/// <summary>The outcome of a call-in: how many were messaged and the recruitment as it is now; null when none is open (204).</summary>
public sealed record CallInResult(int CalledIn, RecruitmentWithETag? Recruitment)
{
    public bool NoneOpen => this.Recruitment == null;
}

/// <summary>Result of a conditional <c>GET /api/plugin/recruitment</c>.</summary>
public sealed record RecruitmentFetchResult(RecruitmentFetchKind Kind, RecruitmentWithETag? Fresh)
{
    public static RecruitmentFetchResult Unchanged { get; } = new(RecruitmentFetchKind.NotModified, null);

    public static RecruitmentFetchResult None { get; } = new(RecruitmentFetchKind.NoneOpen, null);
}

public static class PfSearchJson
{
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web);
}

/// <summary>
/// The plugin API from docs/plugin-api.md: Bearer auth, ETag polling of the leader's open recruitment, accept/decline.
/// Only ever talks to pfsear.ch; nothing here touches the game.
/// </summary>
public sealed partial class PfSearchApiClient : IDisposable
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(15);

    private readonly HttpClient http;
    private readonly bool ownsHttpClient;

    public PfSearchApiClient(HttpMessageHandler handler, string userAgent, TimeSpan? timeout = null)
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

    public async Task<Me> GetMeAsync(PfSearchConnection connection, CancellationToken cancellationToken)
    {
        using var response = await this.SendAsync(connection, HttpMethod.Get, "/api/plugin/me", null, null, cancellationToken).ConfigureAwait(false);
        return await ReadBodyAsync<Me>(response, cancellationToken).ConfigureAwait(false);
    }

    /// <summary><c>GET /api/plugin/parties</c>: the saved parties the token owner owns or that are shared with them, by name, empty ones too.</summary>
    public async Task<SavedParties> GetPartiesAsync(PfSearchConnection connection, CancellationToken cancellationToken)
    {
        using var response = await this.SendAsync(connection, HttpMethod.Get, "/api/plugin/parties", null, null, cancellationToken).ConfigureAwait(false);
        return await ReadBodyAsync<SavedParties>(response, cancellationToken).ConfigureAwait(false);
    }

    /// <summary><c>POST /api/plugin/parties</c>: a new party, nobody in it yet.</summary>
    public Task<SavedParty> CreatePartyAsync(PfSearchConnection connection, string name, CancellationToken cancellationToken)
        => this.PartyCallAsync<SavedParty>(connection, "/api/plugin/parties", new PartyNameRequest(name), cancellationToken);

    /// <summary><c>POST /api/plugin/parties/{id}/rename</c>, for its owner and co-owners.</summary>
    public Task<SavedParty> RenamePartyAsync(PfSearchConnection connection, int partyId, string name, CancellationToken cancellationToken)
        => this.PartyCallAsync<SavedParty>(connection, $"/api/plugin/parties/{partyId}/rename", new PartyNameRequest(name), cancellationToken);

    /// <summary><c>POST /api/plugin/parties/{id}/delete</c>, for its owner.</summary>
    public Task DeletePartyAsync(PfSearchConnection connection, int partyId, CancellationToken cancellationToken)
        => this.PartyCallAsync(connection, $"/api/plugin/parties/{partyId}/delete", cancellationToken);

    /// <summary><c>POST /api/plugin/parties/{id}/members</c>: the party with them in it.</summary>
    public Task<SavedParty> AddPartyMemberAsync(PfSearchConnection connection, int partyId, PartyMemberRequest member, CancellationToken cancellationToken)
        => this.PartyCallAsync<SavedParty>(connection, $"/api/plugin/parties/{partyId}/members", member, cancellationToken);

    /// <summary><c>POST /api/plugin/parties/{id}/members/{member}</c>: the party as it is after the change.</summary>
    public Task<SavedParty> ChangePartyMemberAsync(PfSearchConnection connection, int partyId, int memberId, PartyMemberRequest member, CancellationToken cancellationToken)
        => this.PartyCallAsync<SavedParty>(connection, $"/api/plugin/parties/{partyId}/members/{memberId}", member, cancellationToken);

    /// <summary><c>POST /api/plugin/parties/{id}/members/{member}/remove</c>: the party without them.</summary>
    public Task<SavedParty> RemovePartyMemberAsync(PfSearchConnection connection, int partyId, int memberId, CancellationToken cancellationToken)
        => this.PartyCallAsync<SavedParty>(connection, $"/api/plugin/parties/{partyId}/members/{memberId}/remove", null, cancellationToken);

    /// <summary><c>GET /api/plugin/parties/{id}/invites</c>: its links that still let someone in, for its owner and co-owners.</summary>
    public async Task<SavedPartyInvites> GetPartyInvitesAsync(PfSearchConnection connection, int partyId, CancellationToken cancellationToken)
    {
        using var response = await this.SendAsync(connection, HttpMethod.Get, $"/api/plugin/parties/{partyId}/invites", null, null, cancellationToken).ConfigureAwait(false);
        return await ReadBodyAsync<SavedPartyInvites>(response, cancellationToken).ConfigureAwait(false);
    }

    /// <summary><c>POST /api/plugin/parties/{id}/invites</c>: a new link, shown this once.</summary>
    public Task<NewSavedPartyInvite> CreatePartyInviteAsync(PfSearchConnection connection, int partyId, PartyInviteRequest invite, CancellationToken cancellationToken)
        => this.PartyCallAsync<NewSavedPartyInvite>(connection, $"/api/plugin/parties/{partyId}/invites", invite, cancellationToken);

    /// <summary><c>POST /api/plugin/parties/{id}/invites/{invite}/revoke</c></summary>
    public Task RevokePartyInviteAsync(PfSearchConnection connection, int partyId, int inviteId, CancellationToken cancellationToken)
        => this.PartyCallAsync(connection, $"/api/plugin/parties/{partyId}/invites/{inviteId}/revoke", cancellationToken);

    /// <summary><c>POST /api/plugin/parties/join</c>: the party the link is for, as the token owner has it now.</summary>
    public Task<SavedParty> JoinPartyAsync(PfSearchConnection connection, string token, CancellationToken cancellationToken)
        => this.PartyCallAsync<SavedParty>(connection, "/api/plugin/parties/join", new PartyJoinRequest(token), cancellationToken);

    /// <summary><c>POST /api/plugin/parties/{id}/access/{user}/remove</c>: the party without their access.</summary>
    public Task<SavedParty> RemovePartyAccessAsync(PfSearchConnection connection, int partyId, int userId, CancellationToken cancellationToken)
        => this.PartyCallAsync<SavedParty>(connection, $"/api/plugin/parties/{partyId}/access/{userId}/remove", null, cancellationToken);

    /// <summary><c>POST /api/plugin/parties/{id}/access/{user}/role</c>, for its owner.</summary>
    public Task<SavedParty> ChangePartyRoleAsync(PfSearchConnection connection, int partyId, int userId, string role, CancellationToken cancellationToken)
        => this.PartyCallAsync<SavedParty>(connection, $"/api/plugin/parties/{partyId}/access/{userId}/role", new PartyRoleRequest(role), cancellationToken);

    /// <summary><c>POST /api/plugin/parties/{id}/leave</c>, for anyone but its owner.</summary>
    public Task LeavePartyAsync(PfSearchConnection connection, int partyId, CancellationToken cancellationToken)
        => this.PartyCallAsync(connection, $"/api/plugin/parties/{partyId}/leave", cancellationToken);

    /// <summary>
    /// The token owner's open recruitment, or <see cref="RecruitmentFetchKind.NoneOpen"/> when there's none (or the one
    /// asked for isn't open, or theirs, any more).
    /// </summary>
    /// <param name="recruitmentId">Which one, or null for the one that starts first.</param>
    /// <param name="etag">The ETag of the copy the caller already has (sent as <c>If-None-Match</c>), or null.</param>
    public async Task<RecruitmentFetchResult> GetRecruitmentAsync(PfSearchConnection connection, Guid? recruitmentId, string? etag, CancellationToken cancellationToken, ListingState? listing = null)
    {
        var path = recruitmentId is { } id ? RecruitmentPath("", id) : "/api/plugin/recruitment";
        if (listing is { } state)
        {
            path += (recruitmentId == null ? "?" : "&") + "listing=" + state.ToString().ToLowerInvariant();
        }

        using var response = await this.SendAsync(connection, HttpMethod.Get, path, etag, null, cancellationToken).ConfigureAwait(false);
        return response.StatusCode switch
        {
            HttpStatusCode.NotModified => RecruitmentFetchResult.Unchanged,
            HttpStatusCode.NoContent => RecruitmentFetchResult.None,
            _ => new RecruitmentFetchResult(RecruitmentFetchKind.Fresh, await ReadRecruitmentAsync(response, cancellationToken).ConfigureAwait(false)),
        };
    }

    /// <summary><c>GET /api/plugin/recruitments</c>: the open recruitments the token owner leads or co-leads, the one that starts first first.</summary>
    public async Task<LedRecruitments> GetLedRecruitmentsAsync(PfSearchConnection connection, CancellationToken cancellationToken)
    {
        using var response = await this.SendAsync(connection, HttpMethod.Get, "/api/plugin/recruitments", null, null, cancellationToken).ConfigureAwait(false);
        return await ReadBodyAsync<LedRecruitments>(response, cancellationToken).ConfigureAwait(false);
    }

    /// <summary><c>GET /api/plugin/updates</c>: where to hear of changes to the recruitments the token owner leads or co-leads.</summary>
    public async Task<UpdatesSubscription> GetUpdatesAsync(PfSearchConnection connection, CancellationToken cancellationToken)
    {
        using var response = await this.SendAsync(connection, HttpMethod.Get, "/api/plugin/updates", null, null, cancellationToken).ConfigureAwait(false);
        return await ReadBodyAsync<UpdatesSubscription>(response, cancellationToken).ConfigureAwait(false);
    }

    private static string RecruitmentPath(string action, Guid recruitmentId) => $"/api/plugin/recruitment{action}?recruitment={recruitmentId:D}";

    /// <param name="position">
    /// The open slot to accept it into: required for a registration waiting without a slot (sent as
    /// <c>{ "position": n }</c>), null otherwise (no body).
    /// </param>
    public async Task<RecruitmentWithETag> AcceptRegistrationAsync(PfSearchConnection connection, int registrationId, int? position, CancellationToken cancellationToken)
    {
        var path = $"/api/plugin/registrations/{registrationId.ToString(CultureInfo.InvariantCulture)}/accept";
        var body = position is { } p ? JsonSerializer.SerializeToUtf8Bytes(new AcceptRequest(p), PfSearchJson.Options) : null;
        using var response = await this.SendAsync(connection, HttpMethod.Post, path, null, body, cancellationToken).ConfigureAwait(false);
        return await ReadRecruitmentAsync(response, cancellationToken).ConfigureAwait(false);
    }

    public Task<RecruitmentWithETag> AcceptRegistrationAsync(PfSearchConnection connection, int registrationId, CancellationToken cancellationToken)
        => this.AcceptRegistrationAsync(connection, registrationId, null, cancellationToken);

    public Task<RecruitmentWithETag> DeclineRegistrationAsync(PfSearchConnection connection, int registrationId, CancellationToken cancellationToken)
        => this.DeclineRegistrationAsync(connection, registrationId, null, cancellationToken);

    /// <param name="block">
    /// Also keep them from asking again (sent as the JSON body), or null to only decline (no body). A block on the
    /// leader's own registration is a 409.
    /// </param>
    public async Task<RecruitmentWithETag> DeclineRegistrationAsync(PfSearchConnection connection, int registrationId, DeclineBlock? block, CancellationToken cancellationToken)
    {
        var path = $"/api/plugin/registrations/{registrationId.ToString(CultureInfo.InvariantCulture)}/decline";
        var body = block == null ? null : JsonSerializer.SerializeToUtf8Bytes(block.ToBody(), PfSearchJson.Options);
        using var response = await this.SendAsync(connection, HttpMethod.Post, path, null, body, cancellationToken).ConfigureAwait(false);
        return await ReadRecruitmentAsync(response, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Records an accepted member on the job they play in the party (<c>POST /api/plugin/registrations/{id}/job</c>):
    /// their registration's job becomes it, and their slot takes it and the jobs they flex to alone. Only on the leader's confirmation.
    /// </summary>
    public async Task<RecruitmentWithETag> RecordJobAsync(PfSearchConnection connection, int registrationId, string job, IReadOnlyList<string> flexJobs, CancellationToken cancellationToken)
    {
        var path = $"/api/plugin/registrations/{registrationId.ToString(CultureInfo.InvariantCulture)}/job";
        var body = JsonSerializer.SerializeToUtf8Bytes(new JobRequest(job, flexJobs), PfSearchJson.Options);
        using var response = await this.SendAsync(connection, HttpMethod.Post, path, null, body, cancellationToken).ConfigureAwait(false);
        return await ReadRecruitmentAsync(response, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Opens a recruitment for the token's owner (<c>POST /api/plugin/recruitments</c>). 201 returns it with its ETag;
    /// 409 (they already lead one that is on now) and 422 (the body doesn't hold up, see <see cref="PfSearchApiException.Violations"/>)
    /// throw.
    /// </summary>
    public async Task<RecruitmentWithETag> CreateRecruitmentAsync(PfSearchConnection connection, CreateRecruitmentRequest body, CancellationToken cancellationToken)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(body, PfSearchJson.Options);
        using var response = await this.SendAsync(connection, HttpMethod.Post, "/api/plugin/recruitments", null, json, cancellationToken).ConfigureAwait(false);
        return await ReadRecruitmentAsync(response, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// <c>GET /api/plugin/recruitments/by-listing</c>: the open recruitments for a Party Finder listing, by its owner and,
    /// when known, its id. 422 (no owner, an id that isn't the game's) throws.
    /// </summary>
    public async Task<ListingRecruitments> FindListingRecruitmentsAsync(PfSearchConnection connection, CharacterName owner, ulong? listingId, CancellationToken cancellationToken)
    {
        var path = $"/api/plugin/recruitments/by-listing?name={Uri.EscapeDataString(owner.Name)}&world={Uri.EscapeDataString(owner.World)}";
        if (ListingIds.Format(listingId) is { } id)
        {
            path += $"&listingId={id}";
        }

        using var response = await this.SendAsync(connection, HttpMethod.Get, path, null, null, cancellationToken).ConfigureAwait(false);
        return await ReadBodyAsync<ListingRecruitments>(response, cancellationToken).ConfigureAwait(false);
    }

    /// <summary><c>POST /api/plugin/recruitments/by-listings</c>: the open recruitments for up to <see cref="ListingLookups.BatchSize"/> browsed listings; without a token, only those open to everyone.</summary>
    public async Task<BrowsedListings> FindBrowsedListingsAsync(PfSearchConnection connection, IReadOnlyList<ReceivedListing> listings, CancellationToken cancellationToken)
    {
        var body = new BrowsedListingsRequest(listings.Select(l => $"{ListingIds.Format(l.Id)}:{l.Recruiter}@{l.World}").ToList());
        var json = JsonSerializer.SerializeToUtf8Bytes(body, PfSearchJson.Options);
        using var response = await this.SendAsync(connection, HttpMethod.Post, "/api/plugin/recruitments/by-listings", null, json, cancellationToken, needsToken: false).ConfigureAwait(false);
        return await ReadBodyAsync<BrowsedListings>(response, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// <c>POST /api/plugin/recruitments/{id}/co-leaders/me</c> (no body): makes the token's owner a co-leader of a
    /// recruitment whose party they're in. 403 (not in its party, blocked), 404 and 409 (closed, already leading one) throw.
    /// </summary>
    public async Task<RecruitmentWithETag> JoinAsCoLeaderAsync(PfSearchConnection connection, Guid recruitmentId, CancellationToken cancellationToken)
    {
        var path = $"/api/plugin/recruitments/{recruitmentId:D}/co-leaders/me";
        using var response = await this.SendAsync(connection, HttpMethod.Post, path, null, null, cancellationToken).ConfigureAwait(false);
        return await ReadRecruitmentAsync(response, cancellationToken).ConfigureAwait(false);
    }

    /// <summary><c>POST /api/plugin/recruitments/{id}/reopen</c>: opens a closed one again; 409 when it's too late or they lead another.</summary>
    public async Task<RecruitmentWithETag> ReopenRecruitmentAsync(PfSearchConnection connection, Guid recruitmentId, CancellationToken cancellationToken)
    {
        using var response = await this.SendAsync(connection, HttpMethod.Post, $"/api/plugin/recruitments/{recruitmentId:D}/reopen", null, null, cancellationToken).ConfigureAwait(false);
        return await ReadRecruitmentAsync(response, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// <c>POST /api/plugin/recruitment/live</c>: starts a planned one, its party being up in the game.
    /// <see cref="RecruitmentFetchKind.Fresh"/> on 200, <see cref="RecruitmentFetchKind.NoneOpen"/> on 204; 409 when
    /// one of its leaders has another live one.
    /// </summary>
    public async Task<RecruitmentFetchResult> StartRecruitmentAsync(PfSearchConnection connection, Guid recruitmentId, CancellationToken cancellationToken)
    {
        using var response = await this.SendAsync(connection, HttpMethod.Post, RecruitmentPath("/live", recruitmentId), null, null, cancellationToken).ConfigureAwait(false);
        return response.StatusCode == HttpStatusCode.NoContent
            ? RecruitmentFetchResult.None
            : new RecruitmentFetchResult(RecruitmentFetchKind.Fresh, await ReadRecruitmentAsync(response, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>
    /// <c>POST /api/plugin/recruitment/open-to-everyone</c>: ends asking the party first.
    /// <see cref="RecruitmentFetchKind.Fresh"/> on 200, <see cref="RecruitmentFetchKind.NoneOpen"/> on 204; 409 when it
    /// isn't asking them any more.
    /// </summary>
    public async Task<RecruitmentFetchResult> OpenToEveryoneAsync(PfSearchConnection connection, Guid recruitmentId, CancellationToken cancellationToken)
    {
        using var response = await this.SendAsync(connection, HttpMethod.Post, RecruitmentPath("/open-to-everyone", recruitmentId), null, null, cancellationToken).ConfigureAwait(false);
        return response.StatusCode == HttpStatusCode.NoContent
            ? RecruitmentFetchResult.None
            : new RecruitmentFetchResult(RecruitmentFetchKind.Fresh, await ReadRecruitmentAsync(response, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>
    /// <c>POST /api/plugin/invitations/{id}/answer</c>: answers for someone who's asked (one of
    /// <see cref="Invitation.Choices"/>); 409 when their slot isn't held for them any more.
    /// </summary>
    public async Task<RecruitmentFetchResult> AnswerForAsync(PfSearchConnection connection, int invitationId, string answer, CancellationToken cancellationToken)
    {
        var path = $"/api/plugin/invitations/{invitationId.ToString(CultureInfo.InvariantCulture)}/answer";
        var json = JsonSerializer.SerializeToUtf8Bytes(new AnswerRequest(answer), PfSearchJson.Options);
        using var response = await this.SendAsync(connection, HttpMethod.Post, path, null, json, cancellationToken).ConfigureAwait(false);
        return new RecruitmentFetchResult(RecruitmentFetchKind.Fresh, await ReadRecruitmentAsync(response, cancellationToken).ConfigureAwait(false));
    }

    /// <summary><c>GET /api/plugin/recruitments/{id}/history</c>: what was done in it, as much of it as the token owner may see, the latest first.</summary>
    public async Task<RecruitmentHistory> GetHistoryAsync(PfSearchConnection connection, Guid recruitmentId, CancellationToken cancellationToken)
    {
        using var response = await this.SendAsync(connection, HttpMethod.Get, $"/api/plugin/recruitments/{recruitmentId:D}/history", null, null, cancellationToken).ConfigureAwait(false);
        return await ReadBodyAsync<RecruitmentHistory>(response, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// <c>POST /api/plugin/recruitment/listing</c>: records the listing the open recruitment fills now, once its owner
    /// posted it again. <see cref="RecruitmentFetchKind.Fresh"/> on 200, <see cref="RecruitmentFetchKind.NoneOpen"/> on
    /// 204; 409 and 422 throw.
    /// </summary>
    public async Task<RecruitmentFetchResult> RecordListingAsync(PfSearchConnection connection, Guid recruitmentId, ListingRequest body, CancellationToken cancellationToken)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(body, PfSearchJson.Options);
        using var response = await this.SendAsync(connection, HttpMethod.Post, RecruitmentPath("/listing", recruitmentId), null, json, cancellationToken).ConfigureAwait(false);
        return response.StatusCode == HttpStatusCode.NoContent
            ? RecruitmentFetchResult.None
            : new RecruitmentFetchResult(RecruitmentFetchKind.Fresh, await ReadRecruitmentAsync(response, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>
    /// <c>POST /api/plugin/recruitment/sync</c>: reshapes the open recruitment to the listing's seats as they are in
    /// game. <see cref="RecruitmentFetchKind.Fresh"/> on 200, <see cref="RecruitmentFetchKind.NoneOpen"/> on 204;
    /// 409 (a concurrent change) and 422 (the body doesn't hold up) throw.
    /// </summary>
    public async Task<RecruitmentFetchResult> SyncRecruitmentAsync(PfSearchConnection connection, Guid recruitmentId, SyncRequest body, CancellationToken cancellationToken)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(body, PfSearchJson.Options);
        using var response = await this.SendAsync(connection, HttpMethod.Post, RecruitmentPath("/sync", recruitmentId), null, json, cancellationToken).ConfigureAwait(false);
        return response.StatusCode == HttpStatusCode.NoContent
            ? RecruitmentFetchResult.None
            : new RecruitmentFetchResult(RecruitmentFetchKind.Fresh, await ReadRecruitmentAsync(response, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>
    /// <c>POST /api/plugin/recruitment/password</c>: sets the open recruitment's password (1000-9999), or clears it with
    /// null. <see cref="RecruitmentFetchKind.Fresh"/> on 200, <see cref="RecruitmentFetchKind.NoneOpen"/> on 204; 422
    /// (not 1000-9999) and 409 (a concurrent change; fetch it again) throw.
    /// </summary>
    public Task<RecruitmentFetchResult> SetPasswordAsync(PfSearchConnection connection, Guid recruitmentId, string? password, CancellationToken cancellationToken)
        => this.PostPasswordAsync(connection, recruitmentId, JsonSerializer.SerializeToUtf8Bytes(new SetPasswordRequest(password), PfSearchJson.Options), cancellationToken);

    /// <summary><c>POST /api/plugin/recruitment/password</c> with <c>{ "random": true }</c>: pfsear.ch generates one (1000-9999).</summary>
    public Task<RecruitmentFetchResult> GeneratePasswordAsync(PfSearchConnection connection, Guid recruitmentId, CancellationToken cancellationToken)
        => this.PostPasswordAsync(connection, recruitmentId, JsonSerializer.SerializeToUtf8Bytes(new RandomPasswordRequest(), PfSearchJson.Options), cancellationToken);

    private async Task<RecruitmentFetchResult> PostPasswordAsync(PfSearchConnection connection, Guid recruitmentId, byte[] json, CancellationToken cancellationToken)
    {
        using var response = await this.SendAsync(connection, HttpMethod.Post, RecruitmentPath("/password", recruitmentId), null, json, cancellationToken).ConfigureAwait(false);
        return response.StatusCode == HttpStatusCode.NoContent
            ? RecruitmentFetchResult.None
            : new RecruitmentFetchResult(RecruitmentFetchKind.Fresh, await ReadRecruitmentAsync(response, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>
    /// <c>POST /api/plugin/recruitment/audience</c>: changes who sees the open recruitment.
    /// <see cref="RecruitmentFetchKind.Fresh"/> on 200, <see cref="RecruitmentFetchKind.NoneOpen"/> on 204; 409 (a
    /// concurrent change) and 422 (a character it can't be shared with) throw, and so does a 404, as
    /// <see cref="PfSearchErrorKind.Unsupported"/>.
    /// </summary>
    public async Task<RecruitmentFetchResult> SetAudienceAsync(PfSearchConnection connection, Guid recruitmentId, AudienceRequest audience, CancellationToken cancellationToken)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(audience, PfSearchJson.Options);
        try
        {
            using var response = await this.SendAsync(connection, HttpMethod.Post, RecruitmentPath("/audience", recruitmentId), null, json, cancellationToken).ConfigureAwait(false);
            return response.StatusCode == HttpStatusCode.NoContent
                ? RecruitmentFetchResult.None
                : new RecruitmentFetchResult(RecruitmentFetchKind.Fresh, await ReadRecruitmentAsync(response, cancellationToken).ConfigureAwait(false));
        }
        catch (PfSearchApiException e) when (e.Kind == PfSearchErrorKind.NotFound)
        {
            throw AudienceUnsupported(e);
        }
    }

    /// <summary>
    /// <c>GET /api/plugin/shareable-characters</c>: who a private recruitment can be shared with, the token owner's friends
    /// or, with a <paramref name="query"/>, others by name.
    /// </summary>
    public async Task<ShareableCharacters> GetShareableCharactersAsync(PfSearchConnection connection, string query, CancellationToken cancellationToken)
    {
        var path = "/api/plugin/shareable-characters" + (query.Length > 0 ? "?query=" + Uri.EscapeDataString(query) : "");
        try
        {
            using var response = await this.SendAsync(connection, HttpMethod.Get, path, null, null, cancellationToken).ConfigureAwait(false);
            return await ReadBodyAsync<ShareableCharacters>(response, cancellationToken).ConfigureAwait(false);
        }
        catch (PfSearchApiException e) when (e.Kind == PfSearchErrorKind.NotFound)
        {
            throw AudienceUnsupported(e);
        }
    }

    private static PfSearchApiException AudienceUnsupported(PfSearchApiException e)
        => new(PfSearchErrorKind.Unsupported, "pfsear.ch doesn't support changing a recruitment's visibility from the plugin yet. Change it on the website.",
            e.StatusCode, e.ServerError, inner: e);

    /// <summary>
    /// <c>POST /api/plugin/recruitment/labels</c>: sets each listed slot's position (null for none); pfsear.ch takes a
    /// position given here off any other slot. <see cref="RecruitmentFetchKind.Fresh"/> on 200,
    /// <see cref="RecruitmentFetchKind.NoneOpen"/> on 204; 409 (a concurrent change) and 422 (an unknown label, a position
    /// that doesn't exist, a label twice) throw, and so does a 404, as <see cref="PfSearchErrorKind.Unsupported"/>: a
    /// pfsear.ch that doesn't have the endpoint yet.
    /// </summary>
    public async Task<RecruitmentFetchResult> SetLabelsAsync(PfSearchConnection connection, Guid recruitmentId, IReadOnlyList<SlotLabelChange> labels, CancellationToken cancellationToken)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(new SetLabelsRequest(labels), PfSearchJson.Options);
        HttpResponseMessage response;
        try
        {
            response = await this.SendAsync(connection, HttpMethod.Post, RecruitmentPath("/labels", recruitmentId), null, json, cancellationToken).ConfigureAwait(false);
        }
        catch (PfSearchApiException e) when (e.Kind == PfSearchErrorKind.NotFound)
        {
            throw new PfSearchApiException(PfSearchErrorKind.Unsupported,
                "This pfsear.ch server doesn't support changing positions from the plugin yet. Change them on the website.", e.StatusCode, e.ServerError, inner: e);
        }

        using (response)
        {
            return response.StatusCode == HttpStatusCode.NoContent
                ? RecruitmentFetchResult.None
                : new RecruitmentFetchResult(RecruitmentFetchKind.Fresh, await ReadRecruitmentAsync(response, cancellationToken).ConfigureAwait(false));
        }
    }

    /// <summary>
    /// <c>POST /api/plugin/recruitment/held</c>: records who the slot at a position is held for, by name and home world
    /// (it was held under part of their name, another world, or by job alone). Only on the leader's confirmation.
    /// <see cref="RecruitmentFetchKind.Fresh"/> on 200, <see cref="RecruitmentFetchKind.NoneOpen"/> on 204; 409 (the
    /// slot isn't held for <paramref name="heldFor"/> any more, a concurrent change) and 422 throw.
    /// </summary>
    /// <param name="heldFor">Who the slot is held for, as the leader saw it.</param>
    public async Task<RecruitmentFetchResult> NameHeldAsync(PfSearchConnection connection, Guid recruitmentId, int position, Occupant heldFor, string name, string world, CancellationToken cancellationToken)
    {
        var request = new HeldNameRequest(position, name, world, new HeldForRequest(heldFor.Name, heldFor.World, heldFor.Job));
        var json = JsonSerializer.SerializeToUtf8Bytes(request, PfSearchJson.Options);
        using var response = await this.SendAsync(connection, HttpMethod.Post, RecruitmentPath("/held", recruitmentId), null, json, cancellationToken).ConfigureAwait(false);
        return response.StatusCode == HttpStatusCode.NoContent
            ? RecruitmentFetchResult.None
            : new RecruitmentFetchResult(RecruitmentFetchKind.Fresh, await ReadRecruitmentAsync(response, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>
    /// <c>POST /api/plugin/recruitment/slots/{position}/occupy</c>: holds the open slot at a position for someone, by the
    /// jobs they'd play and, if given, their name and home world. <see cref="RecruitmentFetchKind.Fresh"/> on 200,
    /// <see cref="RecruitmentFetchKind.NoneOpen"/> on 204; 409 (the slot is taken, a concurrent change) and 422 (a job the
    /// slot doesn't take, no job) throw, and so does a 404, as <see cref="PfSearchErrorKind.Unsupported"/>: a pfsear.ch
    /// that doesn't have the endpoint yet.
    /// </summary>
    public Task<RecruitmentFetchResult> OccupySlotAsync(PfSearchConnection connection, Guid recruitmentId, int position, IReadOnlyList<string> jobs, string? name, string? world, CancellationToken cancellationToken)
        => this.PostSlotAsync(connection, recruitmentId, position, "occupy",
            JsonSerializer.SerializeToUtf8Bytes(new OccupyRequest(jobs, Blank(name), Blank(world)), PfSearchJson.Options), cancellationToken);

    /// <summary>
    /// <c>POST /api/plugin/recruitment/slots/{position}/held</c>: changes who the slot at a position is held for: the
    /// jobs they'd play, and their name and home world, or none. As <see cref="OccupySlotAsync"/>; 409 when the slot
    /// isn't held (any more).
    /// </summary>
    public Task<RecruitmentFetchResult> ChangeHeldAsync(PfSearchConnection connection, Guid recruitmentId, int position, IReadOnlyList<string> jobs, string? name, string? world, CancellationToken cancellationToken)
        => this.PostSlotAsync(connection, recruitmentId, position, "held",
            JsonSerializer.SerializeToUtf8Bytes(new OccupyRequest(jobs, Blank(name), Blank(world)), PfSearchJson.Options), cancellationToken);

    /// <summary>
    /// <c>POST /api/plugin/recruitment/slots/{position}/job</c>: records the occupant of the slot at a position on the
    /// job they play, and the others they'd swap to. As <see cref="OccupySlotAsync"/>; 409 when it has no occupant (any more).
    /// </summary>
    public Task<RecruitmentFetchResult> RecordOccupantJobAsync(PfSearchConnection connection, Guid recruitmentId, int position, string job, IReadOnlyList<string> flexJobs, CancellationToken cancellationToken)
        => this.PostSlotAsync(connection, recruitmentId, position, "job", JsonSerializer.SerializeToUtf8Bytes(new JobRequest(job, flexJobs), PfSearchJson.Options), cancellationToken);

    /// <summary>
    /// <c>POST /api/plugin/recruitment/slots/{position}/vacate</c> (no body): stops holding the slot at a position for
    /// someone, opening it again. As <see cref="OccupySlotAsync"/>; 409 also when nobody holds it.
    /// </summary>
    public Task<RecruitmentFetchResult> VacateSlotAsync(PfSearchConnection connection, Guid recruitmentId, int position, CancellationToken cancellationToken)
        => this.PostSlotAsync(connection, recruitmentId, position, "vacate", null, cancellationToken);

    private async Task<RecruitmentFetchResult> PostSlotAsync(PfSearchConnection connection, Guid recruitmentId, int position, string action, byte[]? json, CancellationToken cancellationToken)
    {
        var path = RecruitmentPath($"/slots/{position.ToString(CultureInfo.InvariantCulture)}/{action}", recruitmentId);
        HttpResponseMessage response;
        try
        {
            response = await this.SendAsync(connection, HttpMethod.Post, path, null, json, cancellationToken).ConfigureAwait(false);
        }
        catch (PfSearchApiException e) when (e.Kind == PfSearchErrorKind.NotFound)
        {
            throw new PfSearchApiException(PfSearchErrorKind.Unsupported,
                "This pfsear.ch server doesn't support holding slots from the plugin yet. Hold or free them on the website.", e.StatusCode, e.ServerError, inner: e);
        }

        using (response)
        {
            return response.StatusCode == HttpStatusCode.NoContent
                ? RecruitmentFetchResult.None
                : new RecruitmentFetchResult(RecruitmentFetchKind.Fresh, await ReadRecruitmentAsync(response, cancellationToken).ConfigureAwait(false));
        }
    }

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    /// <summary>
    /// <c>POST /api/plugin/recruitment/call-in</c> (no body): pfsear.ch messages the accepted members who aren't in the
    /// party. 200 gives how many and the recruitment; 204 means none is open; 409 (within 2 minutes of the last call-in)
    /// throws with the server's message saying how long to wait.
    /// </summary>
    public async Task<CallInResult> CallInAsync(PfSearchConnection connection, Guid recruitmentId, CancellationToken cancellationToken)
    {
        using var response = await this.SendAsync(connection, HttpMethod.Post, RecruitmentPath("/call-in", recruitmentId), null, null, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NoContent)
        {
            return new CallInResult(0, null);
        }

        var body = await ReadBodyAsync<CallInResponse>(response, cancellationToken).ConfigureAwait(false);
        var etag = response.Headers.ETag?.ToString() ?? BuildETag(body.Recruitment.Id, body.Recruitment.Revision);
        return new CallInResult(body.CalledIn, new RecruitmentWithETag(body.Recruitment, etag));
    }

    /// <summary>
    /// <c>POST /api/plugin/recruitment/close</c> (no body): closes the open recruitment (led or co-led).
    /// <see cref="RecruitmentFetchKind.Fresh"/> with the closed recruitment on 200, <see cref="RecruitmentFetchKind.NoneOpen"/>
    /// on 204 (none was open); 409 (a concurrent change) throws, and so does a 404, as
    /// <see cref="PfSearchErrorKind.Unsupported"/>: a pfsear.ch that doesn't have the endpoint yet.
    /// </summary>
    public async Task<RecruitmentFetchResult> CloseRecruitmentAsync(PfSearchConnection connection, Guid recruitmentId, CancellationToken cancellationToken)
    {
        HttpResponseMessage response;
        try
        {
            response = await this.SendAsync(connection, HttpMethod.Post, RecruitmentPath("/close", recruitmentId), null, null, cancellationToken).ConfigureAwait(false);
        }
        catch (PfSearchApiException e) when (e.Kind == PfSearchErrorKind.NotFound)
        {
            throw new PfSearchApiException(PfSearchErrorKind.Unsupported,
                "This pfsear.ch server doesn't support closing recruitments from the plugin yet. Close it on the website.", e.StatusCode, e.ServerError, inner: e);
        }

        using (response)
        {
            return response.StatusCode == HttpStatusCode.NoContent
                ? RecruitmentFetchResult.None
                : new RecruitmentFetchResult(RecruitmentFetchKind.Fresh, await ReadRecruitmentAsync(response, cancellationToken).ConfigureAwait(false));
        }
    }

    private async Task<T> PartyCallAsync<T>(PfSearchConnection connection, string path, object? body, CancellationToken cancellationToken)
        where T : class
    {
        var json = body == null ? null : JsonSerializer.SerializeToUtf8Bytes(body, body.GetType(), PfSearchJson.Options);
        using var response = await this.SendAsync(connection, HttpMethod.Post, path, null, json, cancellationToken).ConfigureAwait(false);
        return await ReadBodyAsync<T>(response, cancellationToken).ConfigureAwait(false);
    }

    private async Task PartyCallAsync(PfSearchConnection connection, string path, CancellationToken cancellationToken)
    {
        using var response = await this.SendAsync(connection, HttpMethod.Post, path, null, null, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Sends the request and throws <see cref="PfSearchApiException"/> for anything but 2xx/304.</summary>
    private async Task<HttpResponseMessage> SendAsync(PfSearchConnection connection, HttpMethod method, string path, string? ifNoneMatch, byte[]? jsonBody, CancellationToken cancellationToken, bool needsToken = true)
    {
        if (needsToken && !connection.HasToken)
        {
            throw new PfSearchApiException(PfSearchErrorKind.NotConfigured, "Connect the plugin to pfsear.ch first (/pfsearch settings).");
        }

        using var request = new HttpRequestMessage(method, connection.Resolve(path));
        if (connection.HasToken)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", connection.Token.Trim());
        }

        if (ifNoneMatch != null)
        {
            request.Headers.TryAddWithoutValidation("If-None-Match", ifNoneMatch);
        }

        if (jsonBody != null)
        {
            request.Content = new ByteArrayContent(jsonBody);
            // Required: without it pfsear.ch answers 415.
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
        }
        else if (method == HttpMethod.Post)
        {
            // Accept/decline need no body; send an explicit empty one so proxies don't reject a bodiless POST.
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
            throw new PfSearchApiException(PfSearchErrorKind.Timeout, $"pfsear.ch didn't answer within {this.http.Timeout.TotalSeconds:0} s.", inner: e);
        }
        catch (HttpRequestException e)
        {
            throw new PfSearchApiException(PfSearchErrorKind.Network, $"Can't reach pfsear.ch: {e.Message}", inner: e);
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

    private static async Task<PfSearchApiException> ToExceptionAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        ApiError? body = null;
        try
        {
            var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(text))
            {
                body = JsonSerializer.Deserialize<ApiError>(text, PfSearchJson.Options);
            }
        }
        catch (JsonException)
        {
            // Not the documented error body (a proxy's HTML page, say). The status code still tells us enough.
        }

        var serverError = body?.Error;
        var violations = body?.Violations ?? [];
        var status = response.StatusCode;
        var code = (int)status;
        return status switch
        {
            HttpStatusCode.Unauthorized => new PfSearchApiException(PfSearchErrorKind.Unauthorized,
                "pfsear.ch doesn't accept the plugin's token any more. Connect again in the settings (/pfsearch settings).", status, serverError),
            HttpStatusCode.Forbidden => new PfSearchApiException(PfSearchErrorKind.Forbidden,
                serverError ?? "Not allowed: the recruitment isn't led by the token's owner, or the owner isn't a member of the pfsear.ch Discord server.",
                status, serverError),
            HttpStatusCode.NotFound => new PfSearchApiException(PfSearchErrorKind.NotFound,
                serverError ?? "No such registration.", status, serverError),
            HttpStatusCode.Conflict => new PfSearchApiException(PfSearchErrorKind.Conflict,
                serverError ?? "That conflicts with the recruitment's current state (it may have closed).", status, serverError),
            HttpStatusCode.BadRequest or HttpStatusCode.UnsupportedMediaType => new PfSearchApiException(PfSearchErrorKind.BadRequest,
                $"pfsear.ch couldn't read the request ({code}{(serverError != null ? $": {serverError}" : "")}). That's a bug in the plugin; please report it.",
                status, serverError),
            HttpStatusCode.UnprocessableEntity => new PfSearchApiException(PfSearchErrorKind.Invalid,
                violations.Count > 0
                    ? "pfsear.ch didn't take it: " + string.Join(" ", violations.Select(v => $"{v.Path}: {v.Message}"))
                    : serverError ?? "pfsear.ch didn't take the request.",
                status, serverError, violations: violations),
            _ => new PfSearchApiException(PfSearchErrorKind.Server,
                $"pfsear.ch answered {code} {response.ReasonPhrase}" + (serverError != null ? $": {serverError}" : "."), status, serverError),
        };
    }

    private static async Task<RecruitmentWithETag> ReadRecruitmentAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var recruitment = await ReadBodyAsync<Recruitment>(response, cancellationToken).ConfigureAwait(false);

        // The contract builds the ETag as "<id>-<revision>"; rebuild it that way if a proxy stripped the header.
        var etag = response.Headers.ETag?.ToString() ?? BuildETag(recruitment.Id, recruitment.Revision);
        return new RecruitmentWithETag(recruitment, etag);
    }

    public static string BuildETag(Guid recruitmentId, int revision)
        => "\"" + recruitmentId.ToString("D") + "-" + revision.ToString(CultureInfo.InvariantCulture) + "\"";

    private static async Task<T> ReadBodyAsync<T>(HttpResponseMessage response, CancellationToken cancellationToken)
        where T : class
    {
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            var value = await JsonSerializer.DeserializeAsync<T>(stream, PfSearchJson.Options, cancellationToken).ConfigureAwait(false);
            return value ?? throw new PfSearchApiException(PfSearchErrorKind.InvalidResponse, "pfsear.ch sent an empty response.", response.StatusCode);
        }
        catch (JsonException e)
        {
            throw new PfSearchApiException(PfSearchErrorKind.InvalidResponse,
                "pfsear.ch sent something that isn't the expected JSON. Is the URL right?", response.StatusCode, inner: e);
        }
    }
}
