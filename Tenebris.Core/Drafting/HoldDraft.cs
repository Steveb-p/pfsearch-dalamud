using System;
using System.Collections.Generic;
using System.Linq;
using Tenebris.Core.Model;
using Tenebris.Core.Reconciliation;

namespace Tenebris.Core.Drafting;

/// <summary>The jobs and name an open slot is about to be held for, or a held one changed to.</summary>
/// <param name="accepted">The jobs the slot takes.</param>
/// <param name="held">Who the slot is held for now, when changing it; null to hold an open one.</param>
public sealed class HoldDraft(IReadOnlyList<string> accepted, Occupant? held = null)
{
    private readonly HashSet<string> ticked = new(held?.Jobs ?? accepted, StringComparer.OrdinalIgnoreCase);
    private HoldFriend? picked;
    private bool tickedByHand;

    /// <summary>The name was typed, not picked, or it's held for a name alone: their world is left to fill in.</summary>
    public bool IsTyped { get; private set; } = held is { Name: not null, World: null };

    public Occupant? Held => held;

    /// <summary>The jobs the slot takes.</summary>
    public IReadOnlyList<string> Accepted => accepted;

    public string Name { get; private set; } = held?.Name ?? "";

    public string World { get; set; } = held?.World ?? "";

    /// <summary>The jobs ticked, in the slot's order.</summary>
    public IReadOnlyList<string> Jobs => accepted.Where(this.ticked.Contains).ToList();

    /// <summary>The friend last picked, while the name and world are still theirs.</summary>
    public HoldFriend? Picked => this.picked != null && this.IsFor(this.picked) ? this.picked : null;

    public bool IsTicked(string job) => this.ticked.Contains(job);

    /// <summary>Whether it says something else than who the slot is held for now.</summary>
    public bool Changes
        => held == null
           || !string.Equals(this.Name.Trim(), held.Name ?? "", StringComparison.Ordinal)
           || !string.Equals(this.World.Trim(), held.World ?? "", StringComparison.Ordinal)
           || !this.ticked.SetEquals(held.Jobs);

    public bool IsFor(HoldFriend friend) => friend.Is(this.Name, this.World);

    /// <summary>The jobs of the friend's that the slot takes.</summary>
    public IReadOnlyList<string> JobsFor(HoldFriend friend) => friend.JobsAmong(accepted);

    /// <summary>Ticks a job, or unticks it, by hand: picking a friend leaves the jobs alone from then on.</summary>
    public void Tick(string job, bool on)
    {
        this.tickedByHand = true;
        if (on)
        {
            this.ticked.Add(job);
        }
        else
        {
            this.ticked.Remove(job);
        }
    }

    /// <summary>Fills in the friend's name and world, and ticks their jobs when they're known.</summary>
    public void Pick(HoldFriend friend)
    {
        this.Name = friend.Name;
        this.World = friend.World ?? "";
        this.picked = friend;
        this.IsTyped = false;
        this.TickJobsOf(friend);
    }

    /// <summary>Takes a name typed in, with their world after an @ or not.</summary>
    public void Type(string text)
    {
        (this.Name, this.World) = Parse(text);
        this.picked = null;
        this.IsTyped = true;
        this.TickJobsOf(null);
    }

    /// <summary>Nobody by name: whoever joins on one of the jobs.</summary>
    public void Clear()
    {
        this.Type("");
        this.IsTyped = false;
    }

    /// <summary>"Avis Nim@Shiva" as a name and a world, which is empty without one.</summary>
    public static (string Name, string World) Parse(string text)
    {
        var parts = text.Split('@', 2, StringSplitOptions.TrimEntries);
        return (parts[0], parts.ElementAtOrDefault(1) ?? "");
    }

    /// <summary>Ticks the picked friend's jobs once they're known, when the saved parties load after the pick.</summary>
    public void Update(IEnumerable<HoldFriend> friends)
    {
        if (this.Picked is { Jobs.Count: 0 } known && friends.FirstOrDefault(f => f.Name == known.Name && f.World == known.World) is { Jobs.Count: > 0 } friend)
        {
            this.picked = friend;
            this.TickJobsOf(friend);
        }
    }

    private void TickJobsOf(HoldFriend? friend)
    {
        if (this.tickedByHand)
        {
            return;
        }

        var jobs = friend == null || (held != null && friend.Is(held.Name, held.World)) ? [] : this.JobsFor(friend);
        this.ticked.Clear();
        this.ticked.UnionWith(jobs.Count > 0 ? jobs : held == null || this.IsSomeoneElse(held) ? accepted : held.Jobs);
    }

    /// <summary>Whether the name is of someone else than the slot is held for by name now, not theirs written out.</summary>
    private bool IsSomeoneElse(Occupant now)
        => now.Name != null && this.Name.Length > 0
           && !(HeldNames.Fits(now.Name, this.Name)
                && (now.World == null || this.World.Length == 0 || string.Equals(now.World, this.World, StringComparison.OrdinalIgnoreCase)));
}
