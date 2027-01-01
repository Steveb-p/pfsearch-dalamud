using System;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Game.Gui.PartyFinder.Types;
using Dalamud.Plugin.Services;
using Tenebris.Core.Api;
using Tenebris.Core.Browsing;
using Tenebris.Core.Model;

namespace Tenebris.Services;

/// <summary>
/// Asks tenebris which of the listings the player browses have open recruitments, while the indicator is on, with a
/// token or without one. Only uses what the game received because the player opened or refreshed the Party Finder: it never requests
/// listings, nor hides or changes one.
/// </summary>
internal sealed class ListingBrowser : IDisposable
{
    private readonly IPartyFinderGui partyFinderGui;
    private readonly Configuration config;
    private readonly TenebrisSession session;
    private readonly IPluginLog log;
    private readonly CancellationTokenSource cts = new();
    private TenebrisConnection? connection;
    private (Guid Id, CharacterName Recruiter)? recruiting;
    private volatile string? error;

    public ListingBrowser(IPartyFinderGui partyFinderGui, Configuration config, TenebrisSession session, IPluginLog log)
    {
        this.partyFinderGui = partyFinderGui;
        this.config = config;
        this.session = session;
        this.log = log;
        partyFinderGui.ReceiveListing += this.OnReceiveListing;
    }

    public ListingLookups Lookups { get; } = new();

    /// <summary>Why the last lookup failed, or null.</summary>
    public string? Error => this.error;

    public void Dispose()
    {
        this.partyFinderGui.ReceiveListing -= this.OnReceiveListing;
        this.cts.Cancel();
        this.cts.Dispose();
    }

    /// <summary>Sends the listings that are due. Framework thread, every frame.</summary>
    public void Update()
    {
        var current = this.config.MarkRecruitingListings && this.config.GetConnection() is { HasServer: true } reachable ? reachable : null;
        if (current != this.connection)
        {
            this.connection = current;
            this.error = null;
            this.Lookups.Clear();
        }

        this.FollowOwnRecruitment();
        if (current != null && this.Lookups.Next(DateTimeOffset.UtcNow) is { } batch)
        {
            var token = this.cts.Token;
            _ = Task.Run(() => this.AskAsync(current, batch, token));
        }
    }

    /// <summary>Asks about the party's own listing again once a recruitment for it opened, or it closed.</summary>
    private void FollowOwnRecruitment()
    {
        var (state, recruitment) = this.session.GetPartyRecruitment();
        (Guid Id, CharacterName Recruiter)? now = state == RecruitmentState.Open && recruitment != null ? (recruitment.Id, recruitment.Recruiter) : null;
        if (now == this.recruiting)
        {
            return;
        }

        foreach (var changed in new[] { this.recruiting, now })
        {
            if (changed is { } one)
            {
                this.Lookups.AskAgain(one.Recruiter, DateTimeOffset.UtcNow);
            }
        }

        this.recruiting = now;
    }

    private async Task AskAsync(TenebrisConnection asked, LookupBatch batch, CancellationToken cancellationToken)
    {
        try
        {
            var answer = await this.session.FindBrowsedListingsAsync(asked, batch.Listings, cancellationToken).ConfigureAwait(false);
            this.Lookups.Answered(batch, answer, DateTimeOffset.UtcNow);
            this.error = null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (TenebrisApiException e)
        {
            this.Lookups.Failed(batch, e.IsPermanent || e.Kind is TenebrisErrorKind.Invalid or TenebrisErrorKind.BadRequest or TenebrisErrorKind.Unsupported, DateTimeOffset.UtcNow);
            if (this.error != e.Message)
            {
                this.log.Warning("Looking up {Count} browsed listing(s) failed: {Error} (HTTP {Status})", batch.Listings.Count, e.Message, (int?)e.StatusCode ?? 0);
            }

            this.error = e.Message;
        }
        catch (Exception e)
        {
            this.log.Error(e, "Looking up the browsed listings failed unexpectedly");
            this.Lookups.Failed(batch, permanent: true, DateTimeOffset.UtcNow);
            this.error = $"Unexpected error: {e.Message}";
        }
    }

    private void OnReceiveListing(IPartyFinderListing listing, IPartyFinderListingEventArgs args)
    {
        try
        {
            if (this.connection != null)
            {
                this.Lookups.Receive(new ReceivedListing(listing.Id, listing.Name.TextValue, listing.HomeWorld.ValueNullable?.Name.ExtractText() ?? ""), DateTimeOffset.UtcNow);
            }
        }
        catch (Exception e)
        {
            this.log.Error(e, "Reading a received Party Finder listing for the indicator failed");
        }
    }
}
