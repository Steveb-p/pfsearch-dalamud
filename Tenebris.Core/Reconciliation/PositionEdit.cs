using System;
using System.Collections.Generic;
using System.Linq;
using Tenebris.Core.Jobs;
using Tenebris.Core.Model;

namespace Tenebris.Core.Reconciliation;

/// <summary>Changing a slot's position on tenebris (<c>POST /api/plugin/recruitment/labels</c>).</summary>
public static class PositionEdit
{
    /// <summary>
    /// The entries that give the slot at <paramref name="position"/> the position <paramref name="label"/> (null: none).
    /// A position another slot has moves: that slot is listed too, with none. Empty when nothing changes.
    /// </summary>
    public static IReadOnlyList<SlotLabelChange> Changes(Recruitment recruitment, int position, string? label)
    {
        if (label != null && !Positions.IsPosition(label))
        {
            throw new ArgumentException($"'{label}' isn't a position.", nameof(label));
        }

        var slot = recruitment.Slots.FirstOrDefault(s => s.Position == position)
                   ?? throw new ArgumentException($"There's no slot {Reconciler.Label(position)}.", nameof(position));
        if (slot.Label == label)
        {
            return [];
        }

        var changes = new List<SlotLabelChange> { new(position, label) };
        if (label != null)
        {
            changes.AddRange(recruitment.Slots
                .Where(s => s.Position != position && s.Label == label)
                .Select(s => new SlotLabelChange(s.Position, null)));
        }

        return changes;
    }

    /// <summary>The slot that has this position now, other than <paramref name="exceptPosition"/>, or null.</summary>
    public static Slot? HolderOf(Recruitment recruitment, string label, int exceptPosition)
        => recruitment.Slots.FirstOrDefault(s => s.Position != exceptPosition && s.Label == label);
}
