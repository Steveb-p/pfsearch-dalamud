using System;
using System.Collections.Generic;
using System.Text.Json;
using Tenebris.Core.Api;
using Tenebris.Core.Model;

namespace Tenebris.Core.Drafting;

public sealed record PrefillCharacter(string Name, string World);

/// <summary>The JSON object in <c>/recruitments/new?draft=</c> (docs/plugin-api.md, "Prefilling the web form").</summary>
public sealed record RecruitmentPrefill
{
    public string Title { get; init; } = "";
    public int? DutyExternalId { get; init; }
    public string? Notes { get; init; }
    public DateTimeOffset? EarliestStart { get; init; }
    public PrefillCharacter? LeaderCharacter { get; init; }
    public IReadOnlyList<SlotRequest> Slots { get; init; } = [];
    public int LeaderPosition { get; init; }
    public string? LeaderJob { get; init; }
    public IReadOnlyList<OccupantRequest> Occupants { get; init; } = [];
}

/// <summary>Builds the website link that opens the recruitment form prefilled with a draft.</summary>
public static class PrefillLink
{
    /// <summary>Kept under the length browsers and servers reliably take.</summary>
    public const int MaxLength = 2000;

    /// <param name="websiteUrl">The tenebris website's base URL (where the leader is signed in).</param>
    /// <returns>
    /// <c>{website}/recruitments/new?draft={base64url(JSON)}</c>, unpadded. When that's longer than
    /// <see cref="MaxLength"/>, the notes are shortened (then dropped) to fit; the rest is never cut.
    /// </returns>
    public static string Build(string websiteUrl, RecruitmentPrefill prefill)
    {
        var root = websiteUrl.Trim().TrimEnd('/') + "/recruitments/new?draft=";
        var url = root + Encode(prefill);
        if (url.Length <= MaxLength || string.IsNullOrEmpty(prefill.Notes))
        {
            return url;
        }

        // Shorten the notes until it fits (each base64 character is 3/4 of a byte; cut a bit more each round).
        var notes = prefill.Notes;
        while (url.Length > MaxLength && notes.Length > 0)
        {
            var over = (url.Length - MaxLength) * 3 / 4 + 8;
            notes = notes.Length > over ? notes[..(notes.Length - over)].TrimEnd() + "…" : "";
            url = root + Encode(prefill with { Notes = notes.Length == 0 ? null : notes });
        }

        return url;
    }

    public static string Encode(RecruitmentPrefill prefill)
        => Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(prefill, TenebrisJson.Options))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static RecruitmentPrefill? Decode(string draft)
    {
        var base64 = draft.Replace('-', '+').Replace('_', '/');
        base64 = base64.PadRight(base64.Length + ((4 - (base64.Length % 4)) % 4), '=');
        return JsonSerializer.Deserialize<RecruitmentPrefill>(Convert.FromBase64String(base64), TenebrisJson.Options);
    }
}
