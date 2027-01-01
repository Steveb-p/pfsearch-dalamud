using System;
using System.Collections.Generic;

namespace PfSearch.Core.Drafting;

/// <summary>One seat of a listing as the Party Finder sends it to anyone browsing.</summary>
/// <param name="Mask">The jobs it accepts (the listing's slot flags; same bits as <c>PartyFinderSlotMask</c>).</param>
/// <param name="JobPresentClassJobId">ClassJob row id of whoever sits there, 0 when nobody does.</param>
/// <param name="MemberContentId">Content id of whoever sits there, when the data has it (a listing's details do; the list doesn't); else 0.</param>
public sealed record CapturedSeat(ulong Mask, uint JobPresentClassJobId, ulong MemberContentId = 0)
{
    public bool IsFilled => this.JobPresentClassJobId != 0;
}

/// <summary>
/// The party's listing as this client last received it while the player browsed the Party Finder (Dalamud's
/// <c>IPartyFinderGui.ReceiveListing</c>). No game types, so the mapping is testable.
/// </summary>
/// <remarks>
/// <para>Layout, from FFXIVClientStructs' <c>CrossRealmListingSegmentPacket.CrossRealmListing</c> (dd57986b): eight slot
/// flags and eight "jobs present" bytes. Seat <c>i</c> is filled by someone on ClassJob <c>JobsPresent[i]</c> when that's
/// non-zero, and otherwise open for <c>SlotFlags[i]</c>. Only the first <c>TotalSlots</c> ("slots available") seats are
/// shown; Remote Party Finder renders listings exactly this way. Omitted seats are moved to the end by the game, so
/// they're beyond that count (or, defensively, any seat with neither a job present nor a mask).</para>
/// </remarks>
/// <param name="Seats">All eight seats as received.</param>
/// <param name="SlotsAvailable">How many seats the listing shows (<c>TotalSlots</c>).</param>
/// <param name="SlotsFilled">How many of them the listing says are filled.</param>
/// <param name="Parties">1 for a normal party.</param>
public sealed record CapturedListing(
    ulong ListingId,
    string RecruiterName,
    string RecruiterHomeWorld,
    ulong RecruiterContentId,
    IReadOnlyList<CapturedSeat> Seats,
    int SlotsAvailable,
    int SlotsFilled,
    int Parties,
    DateTimeOffset SeenAt,
    bool FromDetails = false)
{
    /// <summary>The listing's comment (description), as plain text.</summary>
    public string Comment { get; init; } = "";

    /// <summary>The listing's duty, as pfsear.ch keys it.</summary>
    public ResolvedDuty Duty { get; init; } = ResolvedDuty.None("The listing has no specific duty.");

    /// <summary>The duty's party size (8 for a full party), when known; positions are only guessed for 8.</summary>
    public int? PartySize { get; init; }

    /// <summary>Older than this and the member sync refuses it: the party may well have changed since.</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(5);

    public string RecruiterNameWithWorld => $"{this.RecruiterName}@{this.RecruiterHomeWorld}";

    public TimeSpan Age(DateTimeOffset now) => now - this.SeenAt;

    public bool IsFresh(DateTimeOffset now) => this.Age(now) <= MaxAge;

    /// <summary>Whether this is the listing of the given party leader: by content id when both are known, else name and home world.</summary>
    public bool IsListingOf(SeatedMember partyLeader)
    {
        if (this.RecruiterContentId != 0 && partyLeader.ContentId != 0)
        {
            return this.RecruiterContentId == partyLeader.ContentId;
        }

        return string.Equals(this.RecruiterName.Trim(), partyLeader.Name.Trim(), StringComparison.OrdinalIgnoreCase)
               && string.Equals(this.RecruiterHomeWorld.Trim(), partyLeader.World.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The seats the listing shows, in order.</summary>
    public IReadOnlyList<CapturedSeat> ShownSeats()
    {
        var count = this.SlotsAvailable is > 0 and <= 8 ? this.SlotsAvailable : this.Seats.Count;
        var shown = new List<CapturedSeat>();
        for (var i = 0; i < count && i < this.Seats.Count; i++)
        {
            shown.Add(this.Seats[i]);
        }

        return shown;
    }
}
