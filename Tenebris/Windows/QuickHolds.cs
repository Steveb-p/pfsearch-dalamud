using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using Tenebris.Core.Drafting;
using Tenebris.Core.Model;
using Tenebris.Core.Reconciliation;
using Tenebris.Services;

namespace Tenebris.Windows;

/// <summary>
/// The saved parties' members who'd fit a slot, as buttons beside it: one click holds it for them, on their jobs it
/// takes. Framework (draw) thread.
/// </summary>
internal sealed class QuickHolds(TenebrisSession session, JobIconRenderer icons)
{
    public const string Explanation = "Members of your saved parties who play the slot's jobs and have no slot yet. One click holds it for them.";

    private IReadOnlyList<SavedParty>? parties;
    private IReadOnlyList<HoldFriend> members = [];
    private (int Position, string Name)? holding;

    /// <summary>The buttons that fit in what's left of the line, then one for the rest.</summary>
    /// <param name="inParty">Who's in the game's party.</param>
    /// <param name="more">Opens the slot's hold form.</param>
    public void Draw(Recruitment recruitment, Slot slot, IReadOnlyList<PartyMember> inParty, bool busy, Action more)
    {
        if (busy && this.holding is { } now && now.Position == slot.Position)
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextDisabled($"Holding it for {now.Name}…");
            return;
        }

        var status = session.GetSnapshot().Parties;
        if (status.Parties == null)
        {
            this.DrawNotLoaded(status);
            return;
        }

        if (!ReferenceEquals(this.parties, status.Parties))
        {
            this.parties = status.Parties;
            this.members = HoldFriends.Of([], [], status.Parties);
        }

        var jobs = slot.Occupant?.Jobs ?? slot.AcceptedJobs;
        var picks = HoldFriends.QuickPicks(this.members, recruitment, slot, jobs, inParty);
        if (picks.Count == 0)
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextDisabled("-");
            UiKit.Tooltip(this.members.Count == 0
                ? "Nobody in your saved parties to hold it for yet. Save the players you often play with in Saved parties, at the top of this window."
                : "Nobody in your saved parties plays these jobs, or those who do have a slot or a registration already.");
            return;
        }

        using var disabled = ImRaii.Disabled(busy);
        this.DrawButtons(slot, jobs, picks, more);
    }

    private void DrawNotLoaded(PartiesStatus status)
    {
        if (status is { Busy: false, Error: null })
        {
            session.LoadParties();
        }

        if (status.Error == null || status.Busy)
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextDisabled("Loading…");
            UiKit.Tooltip("Loading your saved parties from pfsear.ch.");
            return;
        }

        if (ImGui.Button("Try again"))
        {
            session.LoadParties();
        }

        UiKit.Tooltip($"Couldn't load your saved parties: {status.Error}");
    }

    private void DrawButtons(Slot slot, IReadOnlyList<string> jobs, IReadOnlyList<HoldFriend> picks, Action more)
    {
        var spacing = 4 * UiKit.Scale;
        var left = ImGui.GetContentRegionAvail().X;
        var shown = 0;
        foreach (var friend in picks)
        {
            var width = JobIconRenderer.ButtonWidth(friend.Name);
            var forMore = shown + 1 < picks.Count ? spacing + UiKit.ButtonWidth($"+{picks.Count - shown - 1}") : 0;
            if (width + forMore > left)
            {
                break;
            }

            this.DrawButton(slot, friend, friend.JobsAmong(jobs));
            left -= width + spacing;
            shown++;
            if (shown < picks.Count)
            {
                ImGui.SameLine(0, spacing);
            }
        }

        if (shown == picks.Count)
        {
            return;
        }

        if (ImGui.Button($"+{picks.Count - shown}"))
        {
            more();
        }

        UiKit.Tooltip("Also in your saved parties: " + string.Join(", ", picks.Skip(shown).Select(f => f.Name)) + ".\nOpens the list to pick from.");
    }

    private void DrawButton(Slot slot, HoldFriend friend, IReadOnlyList<string> jobs)
    {
        using var id = ImRaii.PushId($"{friend.Name}@{friend.World}");
        var name = RecruitmentPanels.SlotName(slot);
        var preferred = friend.Jobs.First(j => jobs.Contains(j, StringComparer.OrdinalIgnoreCase));
        if (icons.Button(preferred, friend.Name))
        {
            this.holding = (slot.Position, friend.Name);
            if (slot.Occupant == null)
            {
                session.OccupySlot(slot.Position, name, jobs, friend.Name, friend.World);
            }
            else
            {
                session.ChangeHeld(slot.Position, name, jobs, friend.Name, friend.World);
            }
        }

        UiKit.Tooltip($"Hold {name} for {friend.Name}{(friend.World != null ? $"@{friend.World}" : "")} of {string.Join(", ", friend.Parties)}, on {Occupant.DescribeJobs(jobs)}.");
    }
}
