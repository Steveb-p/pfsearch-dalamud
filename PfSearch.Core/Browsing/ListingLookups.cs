using System;
using System.Collections.Generic;
using System.Linq;
using PfSearch.Core.Model;

namespace PfSearch.Core.Browsing;

/// <summary>Listings to ask pfsear.ch about in one request; handed back to <see cref="ListingLookups"/> with its outcome.</summary>
public sealed record LookupBatch(IReadOnlyList<ReceivedListing> Listings, int Generation);

/// <summary>A received listing with the recruitments pfsear.ch has open for it, at least one.</summary>
public sealed record MarkedListing(ReceivedListing Listing, IReadOnlyList<BrowsedRecruitment> Recruitments);

/// <summary>
/// The listings received while browsing the Party Finder and what pfsear.ch said about them: which to ask about next,
/// once they stop coming in, one request at a time, and none again while its answer is fresh, unless
/// <see cref="AskAgain"/> says it changed. Thread-safe.
/// </summary>
public sealed class ListingLookups
{
    /// <summary>What pfsear.ch takes in one request.</summary>
    public const int BatchSize = 50;

    /// <summary>A page of listings arrives over several packets: how long none has to come before asking.</summary>
    public static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(500);

    /// <summary>The longest listings wait when more keep coming.</summary>
    public static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(2);

    /// <summary>How long an answer is used before the listing is asked about again, when it's received again.</summary>
    public static readonly TimeSpan FreshFor = TimeSpan.FromMinutes(2);

    /// <summary>How long after it was last received or on screen a listing is forgotten, and how old an answer gets while it stays on screen.</summary>
    public static readonly TimeSpan KeptFor = TimeSpan.FromMinutes(10);

    public static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(1);

    public static readonly TimeSpan RetryAfterPermanent = TimeSpan.FromMinutes(10);

    private readonly object gate = new();
    private readonly Dictionary<ulong, Entry> entries = [];
    private int generation;
    private bool busy;
    private DateTimeOffset firstWaitingAt;
    private DateTimeOffset lastReceivedAt;
    private DateTimeOffset pausedUntil = DateTimeOffset.MinValue;

    public void Receive(ReceivedListing listing, DateTimeOffset now)
    {
        if (!listing.IsComplete)
        {
            return;
        }

        lock (this.gate)
        {
            if (!this.entries.TryGetValue(listing.Id, out var entry) || entry.Listing != listing)
            {
                this.entries[listing.Id] = entry = new Entry(listing);
            }

            entry.SeenAt = now;
            if (entry.Waiting || entry.Asking || now - entry.AnsweredAt < FreshFor)
            {
                return;
            }

            this.Queue(entry, now);
            this.lastReceivedAt = now;
        }
    }

    /// <summary>Asks about that recruiter's listings again, however fresh the answer: a recruitment for them opened or closed.</summary>
    public void AskAgain(CharacterName recruiter, DateTimeOffset now)
    {
        lock (this.gate)
        {
            foreach (var entry in this.entries.Values.Where(e => recruiter.IsSameAs(new CharacterName(e.Listing.Recruiter, e.Listing.World))))
            {
                // One being asked about is asked about once more: its answer may be from before the change.
                this.Queue(entry, now);
            }
        }
    }

    /// <summary>As <see cref="Find"/>, for a listing on screen: it's kept, and asked about again once its answer is old or its request was refused.</summary>
    public MarkedListing? Show(ulong listingId, DateTimeOffset now)
    {
        lock (this.gate)
        {
            if (this.entries.TryGetValue(listingId, out var entry))
            {
                entry.SeenAt = now;
                if (!entry.Waiting && !entry.Asking && now - entry.AnsweredAt >= KeptFor)
                {
                    this.Queue(entry, now);
                }
            }

            return this.Find(listingId, now);
        }
    }

    /// <summary>The listings to ask about now, or null: none are waiting, more are still coming, or a request is running or failed just now.</summary>
    public LookupBatch? Next(DateTimeOffset now)
    {
        lock (this.gate)
        {
            if (this.busy || now < this.pausedUntil || (now - this.lastReceivedAt < Settle && now - this.firstWaitingAt < LongestWait))
            {
                return null;
            }

            foreach (var id in this.entries.Where(e => now - e.Value.SeenAt > KeptFor).Select(e => e.Key).ToList())
            {
                this.entries.Remove(id);
            }

            var batch = this.entries.Values.Where(e => e.Waiting).OrderBy(e => e.SeenAt).Take(BatchSize).ToList();
            if (batch.Count == 0)
            {
                return null;
            }

            foreach (var entry in batch)
            {
                entry.Waiting = false;
                entry.Asking = true;
            }

            this.busy = true;
            return new LookupBatch(batch.Select(e => e.Listing).ToList(), this.generation);
        }
    }

    public void Answered(LookupBatch batch, BrowsedListings answer, DateTimeOffset now)
    {
        var found = answer.Listings.ToLookup(l => l.ListingId, l => l.Recruitments, StringComparer.Ordinal);
        this.Finish(batch, entry =>
        {
            entry.AnsweredAt = now;
            entry.Recruitments = found[ListingIds.Format(entry.Listing.Id)].SelectMany(r => r).ToList();
        });
    }

    /// <summary>Asks about them again after a while; with <paramref name="permanent"/>, only once they're received again or on screen, after a longer one.</summary>
    public void Failed(LookupBatch batch, bool permanent, DateTimeOffset now)
    {
        if (this.Finish(batch, entry => entry.Waiting = !permanent))
        {
            lock (this.gate)
            {
                this.pausedUntil = now + (permanent ? RetryAfterPermanent : RetryAfter);
            }
        }
    }

    /// <summary>The listing with that id if it's still known and has open recruitments.</summary>
    public MarkedListing? Find(ulong listingId, DateTimeOffset now)
    {
        lock (this.gate)
        {
            return this.entries.TryGetValue(listingId, out var entry) && entry.Recruitments.Count > 0 && now - entry.SeenAt <= KeptFor
                ? new MarkedListing(entry.Listing, entry.Recruitments)
                : null;
        }
    }

    /// <summary>For the debug dump: the listing with that id as it was received, and whether pfsear.ch answered about it.</summary>
    public (ReceivedListing? Listing, bool Answered) Known(ulong listingId)
    {
        lock (this.gate)
        {
            return this.entries.TryGetValue(listingId, out var entry) ? (entry.Listing, entry.AnsweredAt != DateTimeOffset.MinValue) : (null, false);
        }
    }

    /// <summary>Forgets everything, the running request's answer included: another server or token, or the indicator is off.</summary>
    public void Clear()
    {
        lock (this.gate)
        {
            this.entries.Clear();
            this.generation++;
            this.busy = false;
            this.pausedUntil = DateTimeOffset.MinValue;
        }
    }

    private void Queue(Entry entry, DateTimeOffset now)
    {
        if (!this.entries.Values.Any(e => e.Waiting))
        {
            this.firstWaitingAt = now;
        }

        entry.Waiting = true;
    }

    private bool Finish(LookupBatch batch, Action<Entry> change)
    {
        lock (this.gate)
        {
            if (batch.Generation != this.generation)
            {
                return false;
            }

            this.busy = false;
            foreach (var listing in batch.Listings)
            {
                if (this.entries.TryGetValue(listing.Id, out var entry) && entry.Asking && entry.Listing == listing)
                {
                    entry.Asking = false;
                    change(entry);
                }
            }

            return true;
        }
    }

    private sealed class Entry(ReceivedListing listing)
    {
        public ReceivedListing Listing { get; } = listing;

        /// <summary>Last received, or on screen.</summary>
        public DateTimeOffset SeenAt { get; set; }

        public DateTimeOffset AnsweredAt { get; set; } = DateTimeOffset.MinValue;

        public bool Waiting { get; set; }

        public bool Asking { get; set; }

        public IReadOnlyList<BrowsedRecruitment> Recruitments { get; set; } = [];
    }
}
