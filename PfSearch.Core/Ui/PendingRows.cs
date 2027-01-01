using System;
using System.Collections.Generic;
using System.Linq;
using PfSearch.Core.Model;

namespace PfSearch.Core.Ui;

/// <param name="Outcome">What became of it, while its row is kept in place; null while it's pending.</param>
public sealed record PendingRow(Registration Registration, string? Outcome);

/// <summary>
/// The rows of a list of pending registrations. One that's answered keeps its row for a moment, and for as long as the
/// pointer is over the list, so the next one's buttons don't slide under a click.
/// </summary>
public sealed class PendingRows
{
    public static readonly TimeSpan KeptFor = TimeSpan.FromSeconds(3);

    private readonly List<Entry> entries = [];
    private Guid? recruitmentId;
    private DateTimeOffset updatedAt;

    /// <summary>The rows as of now, oldest first; new registrations always go last.</summary>
    /// <param name="pointedAt">The pointer is over the list.</param>
    public IReadOnlyList<PendingRow> Update(Recruitment recruitment, bool pointedAt, DateTimeOffset now)
    {
        // Another recruitment, or a list that was out of sight: nothing on screen to keep in place.
        if (this.recruitmentId != recruitment.Id || now - this.updatedAt > KeptFor)
        {
            this.entries.Clear();
            this.recruitmentId = recruitment.Id;
        }

        this.updatedAt = now;
        var byId = recruitment.Registrations.ToDictionary(r => r.Id);
        foreach (var entry in this.entries)
        {
            var current = byId.GetValueOrDefault(entry.Registration.Id);
            if (current is { IsPending: true })
            {
                entry.Registration = current;
                entry.Outcome = null;
            }
            else if (entry.Outcome == null)
            {
                entry.Outcome = Describe(current);
                entry.AnsweredAt = now;
            }
        }

        this.entries.RemoveAll(e => e.Outcome != null && !pointedAt && now - e.AnsweredAt >= KeptFor);
        var shown = this.entries.Select(e => e.Registration.Id).ToHashSet();
        this.entries.AddRange(recruitment.Registrations
            .Where(r => r.IsPending && !shown.Contains(r.Id))
            .OrderBy(r => r.CreatedAt)
            .Select(r => new Entry { Registration = r }));

        return this.entries.Select(e => new PendingRow(e.Registration, e.Outcome)).ToList();
    }

    private static string Describe(Registration? answered)
        => answered?.Status.ToLowerInvariant() switch
        {
            RegistrationStatus.Accepted => "Accepted",
            RegistrationStatus.Declined => "Declined",
            RegistrationStatus.Withdrawn => "Withdrew",
            _ => "No longer asking",
        };

    private sealed class Entry
    {
        public required Registration Registration { get; set; }

        public string? Outcome { get; set; }

        public DateTimeOffset AnsweredAt { get; set; }
    }
}
