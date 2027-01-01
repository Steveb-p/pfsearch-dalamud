using System;
using System.Collections.Generic;
using System.Linq;

namespace PfSearch.Core.Reconciliation;

/// <summary>
/// When to update pfsear.ch because someone joined or left the party: once the party has stayed the same for a while, and
/// again until it's done. The player isn't told for <see cref="Patience"/>, after which they may have to do something about it.
/// </summary>
/// <remarks>
/// Whoever was in the party when the recruitment was opened (or first seen) didn't join. Nor is the local player joining
/// or leaving someone else's party a change to theirs.
/// </remarks>
public sealed class PartyChangeRule
{
    public static readonly TimeSpan Settle = TimeSpan.FromSeconds(5);

    /// <summary>For anyone but the party leader, whose own plugin goes first; before <see cref="FullPartyRule.Settle"/> closes the recruitment.</summary>
    public static readonly TimeSpan MemberSettle = TimeSpan.FromSeconds(8);

    public static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    /// <summary>How long a change waits for the listing to go up again: the game closes a full party's, and someone leaving doesn't bring it back.</summary>
    public static readonly TimeSpan RepostWithin = TimeSpan.FromMinutes(10);

    private Guid? recruitment;
    private HashSet<string> party = [];
    private HashSet<string> handled = [];
    private bool catchingUp;
    private bool leads;
    private DateTimeOffset changedAt;

    /// <summary>Someone joined or left, and it's not done yet.</summary>
    public bool Pending => this.recruitment != null && (this.catchingUp || !this.party.SetEquals(this.handled));

    /// <summary>When the party last changed.</summary>
    public DateTimeOffset ChangedAt => this.changedAt;

    /// <param name="openRecruitment">The open recruitment, or null when none is or nobody is logged in.</param>
    /// <param name="members">Everyone in the party ("Name@World"), the local player included; null when that can't be told right now (zoning).</param>
    /// <param name="isLeader">The local player leads the party in game.</param>
    public void Observe(Guid? openRecruitment, IReadOnlyCollection<string>? members, bool isLeader, DateTimeOffset now)
    {
        if (openRecruitment == null)
        {
            this.recruitment = null;
            this.catchingUp = false;
            return;
        }

        if (members == null)
        {
            return;
        }

        var current = members.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var joinedAnother = !isLeader && this.party.Count <= 1 && current.Count > 1;
        var leftAnother = !this.leads && this.party.Count > 1 && current.Count <= 1;
        if (this.recruitment != openRecruitment || joinedAnother || leftAnother)
        {
            this.recruitment = openRecruitment;
            this.handled = current;
            this.catchingUp = false;
            this.changedAt = now;
        }
        else if (!current.SetEquals(this.party))
        {
            this.changedAt = now;
        }

        this.party = current;
        this.leads = isLeader;
    }

    /// <summary>Takes care of what changed before, too: the player just asked for it.</summary>
    public void CatchUp(DateTimeOffset now)
    {
        this.catchingUp = true;
        this.changedAt = now;
    }

    /// <summary>Whether it's time to update pfsear.ch, or to try again.</summary>
    public bool IsDue(DateTimeOffset now) => this.Pending && now - this.changedAt >= this.SettleTime;

    /// <summary>Whether a change may still be taken care of without the player.</summary>
    public bool IsWaiting(DateTimeOffset now) => this.Pending && now - this.changedAt < this.SettleTime + Patience;

    /// <summary>Whether the listing going up again would still be for this change.</summary>
    public bool MayRepost(DateTimeOffset now) => this.Pending && now - this.changedAt < RepostWithin;

    /// <summary>Done, or left to the player.</summary>
    public void Finish()
    {
        this.handled = this.party;
        this.catchingUp = false;
    }

    private TimeSpan SettleTime => this.leads ? Settle : MemberSettle;
}
