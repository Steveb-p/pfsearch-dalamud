using System;

namespace PfSearch.Core.Browsing;

/// <summary>A Party Finder listing the game received because the player browsed the list: its id, recruiter and their home world.</summary>
public sealed record ReceivedListing(ulong Id, string Recruiter, string World)
{
    /// <summary>Whether pfsear.ch can look it up: one it can't read would fail the whole request.</summary>
    public bool IsComplete => this.Id != 0 && IsPart(this.Recruiter) && IsPart(this.World);

    private static bool IsPart(string text) => !string.IsNullOrWhiteSpace(text) && !text.Contains('@', StringComparison.Ordinal);
}
