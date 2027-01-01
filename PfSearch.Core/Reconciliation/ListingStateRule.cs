using System;

namespace PfSearch.Core.Reconciliation;

/// <summary>What the listing's owner's game says of it.</summary>
public enum ListingState
{
    Up,
    Down,

    /// <summary>Down because everyone is in the party.</summary>
    Filled,
}

/// <summary>A recruitment's listing as its owner's game has it, sent with each check of that recruitment.</summary>
public sealed record ListingReport(Guid RecruitmentId, ListingState State);

/// <summary>
/// What to tell pfsear.ch of the own listing: up and filled at once, down only after <see cref="DownAfter"/>, as it may
/// be posted again until then.
/// </summary>
public sealed class ListingStateRule
{
    public static readonly TimeSpan DownAfter = TimeSpan.FromMinutes(2);

    private Guid? recruitment;
    private DateTimeOffset? downSince;

    /// <summary>What to send; null while there's nothing to tell for sure.</summary>
    public ListingReport? Current { get; private set; }

    /// <param name="ownRecruitment">The live recruitment the party is for, or null when there's none or its listing isn't the local player's.</param>
    /// <param name="isUp">Whether the listing is up.</param>
    /// <param name="isFilled">Everyone the recruitment has a slot for is in the party.</param>
    /// <param name="isSyncing">Someone who joined is still to be recorded, which goes before saying that it's filled.</param>
    public void Observe(Guid? ownRecruitment, bool isUp, bool isFilled, bool isSyncing, DateTimeOffset now)
    {
        if (this.recruitment != ownRecruitment)
        {
            this.recruitment = ownRecruitment;
            this.downSince = null;
            this.Current = null;
        }

        if (ownRecruitment is not { } id)
        {
            return;
        }

        if (isUp || isFilled)
        {
            this.downSince = null;
            this.Current = isUp ? new ListingReport(id, ListingState.Up)
                : isSyncing ? null
                : new ListingReport(id, ListingState.Filled);
            return;
        }

        this.downSince ??= now;
        this.Current = now - this.downSince >= DownAfter ? new ListingReport(id, ListingState.Down) : null;
    }
}
