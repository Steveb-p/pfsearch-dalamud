using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace PfSearch.Core.Model;

/// <summary>A member's character a private recruitment is, or can be, shared with.</summary>
public sealed record ShareableCharacter(string Name, string World, string LodestoneId)
{
    [JsonIgnore]
    public string NameWithWorld => $"{this.Name}@{this.World}";
}

/// <summary><c>GET /api/plugin/shareable-characters</c>.</summary>
public sealed record ShareableCharacters
{
    public IReadOnlyList<ShareableCharacter> Characters { get; init; } = [];
}

/// <summary>
/// Who sees a recruitment on pfsear.ch: everyone, or, when private, its leaders, those registered and the members behind
/// the characters it's shared with. Nothing to do with whether the Party Finder listing is private.
/// </summary>
public sealed record Audience
{
    public static Audience Everyone { get; } = new();

    public bool Private { get; init; }

    /// <summary>Whether a private one opens for anyone with its link too.</summary>
    public bool OpenToLink { get; init; }

    public IReadOnlyList<ShareableCharacter> SharedWith { get; init; } = [];

    /// <summary>"everyone", "2 characters or with the link", "nobody else yet": to follow "Visible by".</summary>
    public string Describe()
    {
        if (!this.Private)
        {
            return "everyone";
        }

        var picked = this.SharedWith.Count switch { 0 => null, 1 => "1 character", var n => $"{n} characters" };
        return this.OpenToLink
            ? picked == null ? "anyone with the link" : $"{picked} or with the link"
            : picked ?? "nobody else yet";
    }

    public AudienceRequest ToRequest() => this.Private
        ? new AudienceRequest(true, this.OpenToLink, this.SharedWith.Select(c => c.LodestoneId).ToList())
        : new AudienceRequest(false, false, []);
}

/// <summary>The body of <c>POST /api/plugin/recruitment/audience</c>, and the <c>audience</c> a recruitment opens with.</summary>
public sealed record AudienceRequest(bool Private, bool OpenToLink, IReadOnlyList<string> SharedWith);

/// <summary>An audience being changed, until it's saved.</summary>
public sealed class AudienceDraft
{
    private readonly Audience original;
    // Everyone picked at some point: unticking someone leaves their row where it is.
    private readonly List<ShareableCharacter> listed;
    private readonly HashSet<string> picked;

    public AudienceDraft(Audience original)
    {
        this.original = original;
        this.Private = original.Private;
        this.OpenToLink = original.OpenToLink;
        this.listed = [.. original.SharedWith];
        this.picked = original.SharedWith.Select(c => c.LodestoneId).ToHashSet();
    }

    public bool Private { get; set; }

    public bool OpenToLink { get; set; }

    public bool Changed => this.ToAudience() is var now
                           && (now.Private != this.original.Private || now.OpenToLink != this.original.OpenToLink
                               || !now.SharedWith.Select(c => c.LodestoneId).ToHashSet().SetEquals(this.original.SharedWith.Select(c => c.LodestoneId)));

    public bool IsPicked(ShareableCharacter character) => this.picked.Contains(character.LodestoneId);

    public void Toggle(ShareableCharacter character)
    {
        if (this.picked.Remove(character.LodestoneId))
        {
            return;
        }

        this.picked.Add(character.LodestoneId);
        if (this.listed.All(c => c.LodestoneId != character.LodestoneId))
        {
            this.listed.Add(character);
        }
    }

    /// <summary>Who to pick from: those picked, then the friends; or, while searching, only who was found.</summary>
    public IReadOnlyList<ShareableCharacter> Rows(bool searching, IReadOnlyList<ShareableCharacter> found)
        => searching ? found : [.. this.listed.Concat(found).DistinctBy(c => c.LodestoneId)];

    public Audience ToAudience() => this.Private
        ? new Audience { Private = true, OpenToLink = this.OpenToLink, SharedWith = this.listed.Where(this.IsPicked).ToList() }
        : Audience.Everyone;
}
