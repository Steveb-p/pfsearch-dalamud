using System;

namespace Tenebris.Core.Reconciliation;

/// <summary>
/// When to close the open recruitment because the party filled up: once per recruitment, after the party went from
/// fewer than 8 to 8 while it was open and stayed full for <see cref="Settle"/>.
/// </summary>
/// <remarks>
/// A party that was already full when the recruitment was opened (or first seen) never closes it: only one that had
/// room while it was open does.
/// </remarks>
public sealed class FullPartyRule
{
    public const int FullParty = 8;

    public static readonly TimeSpan Settle = TimeSpan.FromSeconds(10);

    private Guid? hadRoomIn;
    private Guid? fullIn;
    private DateTimeOffset fullSince;
    private Guid? closedFor;

    /// <param name="openRecruitment">The open recruitment, or null when none is.</param>
    /// <param name="partySize">How many are in the party, the local player included; null when that can't be told right now (logged out, zoning).</param>
    /// <returns>True once per recruitment, when it's time to close it.</returns>
    public bool Observe(Guid? openRecruitment, int? partySize, DateTimeOffset now)
    {
        if (openRecruitment is not { } id)
        {
            this.fullIn = null;
            if (this.closedFor != null)
            {
                // Opened again later, it closes only once a party with room fills up again.
                this.closedFor = null;
                this.hadRoomIn = null;
            }

            return false;
        }

        if (partySize is not { } size)
        {
            return false;
        }

        if (size < FullParty)
        {
            this.hadRoomIn = id;
            this.fullIn = null;
            return false;
        }

        if (this.hadRoomIn != id || this.closedFor == id)
        {
            return false;
        }

        if (this.fullIn != id)
        {
            this.fullIn = id;
            this.fullSince = now;
        }

        if (now - this.fullSince < Settle)
        {
            return false;
        }

        this.closedFor = id;
        return true;
    }
}
