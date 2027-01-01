using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Components;
using Dalamud.Interface.ManagedFontAtlas;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Utility;
using PfSearch.Core.Drafting;
using PfSearch.Core.Jobs;
using PfSearch.Core.Model;
using PfSearch.Core.Reconciliation;
using PfSearch.Core.Ui;
using PfSearch.Game;
using PfSearch.Services;

namespace PfSearch.Windows;

/// <summary>Who's in a slot, as one status: in the party, waiting for someone, or open.</summary>
internal enum SlotGroup
{
    In,
    Waiting,
    Open,
}

/// <param name="Job">The member's job, or null for an open slot.</param>
/// <param name="Name">The member, or null for an open slot.</param>
/// <param name="Status">The status chip's text: In party, Reserved, Not synced, Open.</param>
/// <param name="Detail">What the status means here, for its tooltip.</param>
internal readonly record struct SlotState(string? Job, string? Name, string Status, Vector4 Color, SlotGroup Group, string? Detail);

/// <summary>
/// The pieces of the recruitment view shared by the main window and the compact panel beside the Party Finder: the
/// slots, pending registrations, the password, and the sync and close buttons. Framework (draw) thread.
/// </summary>
internal sealed class RecruitmentPanels(
    Configuration config,
    Action saveConfig,
    PfSearchSession session,
    ListingTracker tracker,
    GameSync gameSync,
    PartyChangeSync partyChanges,
    PartyFinderOpener opener,
    PartyFinderApplier applier,
    DraftFactory draftFactory,
    OpenRecruitmentWindow openRecruitmentWindow,
    JobIconRenderer icons,
    HoldForm holdForm,
    QuickHolds quickHolds,
    ShareableCharacterSearch shareable,
    FriendNotes notes,
    IFontHandle titleFont)
{
    /// <summary>The checkbox's label beside the party; Settings says when.</summary>
    public const string PartyChangesLabel = "Update pfsear.ch automatically";

    private const float SlotPickerWidth = 190;

    private readonly Dictionary<int, int> pickedSlots = [];
    private readonly PendingList pendingInFull = new();
    private readonly PendingList pendingCompact = new();
    private readonly Dictionary<int, HoldDraft> holdDrafts = [];
    // Why the last press of Update sent nothing; let go after a while, as the party and the listing move on.
    private static readonly TimeSpan SyncErrorShown = TimeSpan.FromSeconds(30);
    private string? syncRefusal;
    private DateTimeOffset syncRefusedAt;
    // What the update about to be confirmed would take away.
    private IReadOnlyList<LostSlot> syncLosses = [];
    private bool syncAsking;
    // The slot whose hold popup waits for pfsear.ch to answer.
    private int? holdSent;
    private string passwordInput = "";
    private readonly AudiencePicker audiencePicker = new(shareable);
    private int? banRequested;
    private Guid? closeRequestedFor;
    // A held slot picked for someone, and the one the confirmation asks about, in the window it was picked in (compact or not).
    private (HeldIdentity Identity, bool Compact)? identityPicked;
    private (HeldIdentity Identity, bool Compact)? identityAsked;

    public JobIconRenderer Icons => icons;

    public string? OpenFromListingError { get; private set; }

    /// <summary>The tracker's view of this recruitment, or null (not logged in, or another recruitment).</summary>
    public ListingView? CurrentView(Recruitment recruitment)
        => tracker.Current is { } current && current.Recruitment.Id == recruitment.Id ? current : null;

    /// <summary>A heading in the larger title font.</summary>
    public void DrawTitle(string text)
    {
        using (titleFont.Push())
        {
            ImGui.TextUnformatted(text);
        }
    }

    public float TitleWidth(string text)
    {
        using (titleFont.Push())
        {
            return ImGui.CalcTextSize(text).X;
        }
    }

    // ---- Slots -----------------------------------------------------------------------------------------------------

    /// <summary>A slot's status: what pfsear.ch says, compared with the game's party when there's one to compare with.</summary>
    public static SlotState StateOf(Slot slot, ListingView? view)
    {
        var desired = view?.Result.Slots.FirstOrDefault(d => d.Position == slot.Position);
        if (desired == null)
        {
            // No party to compare with (not logged in): what pfsear.ch says.
            if (slot.Accepted is { } a)
            {
                return a.InParty
                    ? new SlotState(a.Job, WithFlexJobs(a.Character.NameWithWorld, a.Character.Name, a.FlexJobs), "In party", UiKit.Green, SlotGroup.In, "In the party, as pfsear.ch knows from the last sync.")
                    : new SlotState(a.Job, WithFlexJobs(a.Character.NameWithWorld, a.Character.Name, a.FlexJobs), "Reserved", UiKit.Yellow, SlotGroup.Waiting, "Accepted, not joined yet.");
            }

            return slot.Occupant is { Held: true, InParty: false } held
                ? new SlotState(held.Job, WithFlexJobs(held.NameWithWorld, held.Name, held.OtherJobs), "Reserved", UiKit.Yellow, SlotGroup.Waiting, "Held for them, not joined yet.")
                : slot.Occupant is { } o
                ? new SlotState(o.Job, WithFlexJobs(o.NameWithWorld, o.Name, o.OtherJobs), "Taken", ImGuiColors.DalamudWhite, SlotGroup.In, null)
                : new SlotState(null, null, "Open", UiKit.Grey, SlotGroup.Open, null);
        }

        // The game's party says who's here now; an accepted registration's or a held occupant's inParty says what pfsear.ch knows (last sync).
        var inPartyOnPfSearch = slot.Accepted?.InParty ?? slot.Occupant is not { Held: true, InParty: false };
        switch (desired.Kind)
        {
            case SlotKind.Seated when !desired.IsRosterMember && !desired.IsOccupant:
                return new SlotState(desired.MemberJob, desired.MemberNameWithWorld, "Not synced", UiKit.Orange, SlotGroup.In,
                    $"Open on pfsear.ch, but {desired.MemberNameWithWorld} joined into it. Update pfsear.ch from the game.");
            case SlotKind.Seated:
                return inPartyOnPfSearch
                    ? new SlotState(desired.MemberJob, WithFlexJobs(desired.MemberNameWithWorld!, desired.MemberName, desired.MemberFlexJobs), "In party", UiKit.Green, SlotGroup.In, null)
                    : new SlotState(desired.MemberJob, desired.MemberNameWithWorld, "Not synced", UiKit.Orange, SlotGroup.In,
                        "In the party now; pfsear.ch says not joined yet. Update pfsear.ch from the game.");
            case SlotKind.Reserved:
                return slot.Accepted is { InParty: true } || slot.Occupant is { Held: true, InParty: true }
                    ? new SlotState(desired.MemberJob, WithFlexJobs(desired.Member!, desired.MemberName, desired.MemberFlexJobs), "Not synced", UiKit.Orange, SlotGroup.Waiting,
                        "Not in the party now; pfsear.ch says in the party. Update pfsear.ch from the game.")
                    : new SlotState(desired.MemberJob, WithFlexJobs(desired.Member!, desired.MemberName, desired.MemberFlexJobs), "Reserved", UiKit.Yellow, SlotGroup.Waiting,
                        desired.IsLetIn
                            ? "Not joined yet. Only reserved members are left, so their seat is open in a private listing: call them in to send them the password."
                            : "Not joined yet: the seat is omitted from the listing until they join, so nobody else takes it.");
            default:
                return desired.StaleOccupant != null
                    ? new SlotState(null, null, "Not synced", UiKit.Orange, SlotGroup.Open, $"{desired.StaleOccupant} left; pfsear.ch still has them here. Update pfsear.ch from the game.")
                    : new SlotState(null, null, "Open", UiKit.Grey, SlotGroup.Open, null);
        }
    }

    /// <summary>A slot's status with what whoever was asked about it said, until they're in the party.</summary>
    private static SlotState WithAnswer(SlotState state, Invitation? invitation)
    {
        if (invitation == null)
        {
            return state;
        }

        if (state is { Group: SlotGroup.Open, Status: "Open" })
        {
            return state with
            {
                Detail = invitation.Is(InvitationAnswer.Declined)
                    ? $"{invitation.Who} can't make it."
                    : $"It isn't held for {invitation.Who} any more, but they can still take it.",
            };
        }

        if (state.Status != "Reserved")
        {
            return state;
        }

        var (status, color, said) = invitation.Is(InvitationAnswer.Confirmed) ? ("Confirmed", UiKit.Green, "They'll be there.")
            : invitation.Is(InvitationAnswer.Tentative) ? ("Tentative", UiKit.Yellow, "They might make it. Their slot stays held.")
            : ("No answer yet", UiKit.Grey, "You asked whether they can make it. Their slot is held meanwhile.");
        return state with { Status = status, Color = color, Detail = said + "\n" + state.Detail };
    }

    /// <summary>While the party is asked first: how many answered what, and opening it to everyone.</summary>
    public void DrawAsking(Recruitment recruitment, SessionSnapshot snapshot)
    {
        UiKit.SectionStart("Asking the party");
        foreach (var (answer, text, color) in new[]
                 {
                     (InvitationAnswer.Confirmed, "confirmed", UiKit.Green),
                     (InvitationAnswer.Tentative, "tentative", UiKit.Yellow),
                     (InvitationAnswer.Waiting, "to answer", UiKit.Grey),
                     (InvitationAnswer.Declined, "can't", UiKit.Red),
                 })
        {
            ImGui.SameLine(0, 4 * UiKit.Scale);
            UiKit.Chip($"{recruitment.Invitations.Count(i => i.Is(answer))} {text}", color);
        }

        UiKit.SectionEnd();
        UiText.Wrapped(UiKit.Grey, "It isn't listed for anyone else yet. Those on pfsear.ch are asked on Discord. For the others, pick their answer next to their slot.");
        this.DrawOpenToEveryone(recruitment, snapshot);
    }

    private void DrawOpenToEveryone(Recruitment recruitment, SessionSnapshot snapshot)
    {
        using (ImRaii.Disabled(snapshot.Acting || recruitment.IsClosedAt(DateTimeOffset.UtcNow)))
        {
            if (UiKit.ColoredButton("Open to everyone", UiKit.PrimaryButton))
            {
                session.OpenToEveryone();
            }
        }

        UiKit.Tooltip("Everyone sees it then, and can ask for the open slots.\nSlots of those who are tentative or haven't answered stay held for them.");
    }

    /// <summary>For someone asked whether they can make it: what they told the leader, picked from a menu.</summary>
    private void DrawAnswerButton(Invitation? invitation, bool busy)
    {
        if (invitation is not { Choices.Count: > 0 })
        {
            return;
        }

        ImGui.SameLine(0, 4 * UiKit.Scale);
        using (ImRaii.Disabled(busy))
        {
            if (UiKit.IconButton("##answer", FontAwesomeIcon.CaretDown, $"Answer for {invitation.Who}"))
            {
                ImGui.OpenPopup("##answerPopup");
            }
        }

        using var popup = ImRaii.Popup("##answerPopup");
        if (!popup.Success)
        {
            return;
        }

        ImGui.TextDisabled($"{char.ToUpperInvariant(invitation.Who[0])}{invitation.Who[1..]} told you:");
        foreach (var (answer, text) in new[]
                 {
                     (InvitationAnswer.Confirmed, invitation.IsLetGo ? "They can make it after all: hold it for them" : "They'll be there"),
                     (InvitationAnswer.Tentative, "They might make it: their slot stays held"),
                     (InvitationAnswer.Declined, "They can't make it: open their slot"),
                 })
        {
            if (invitation.Choices.Contains(answer) && ImGui.Selectable(text))
            {
                session.AnswerFor(invitation, answer);
            }
        }
    }

    /// <summary>"Solan Ambry (or GNB)" next to the held job's icon; one held by job alone says it already ("someone on DRK or GNB").</summary>
    private static string WithFlexJobs(string member, string? name, IReadOnlyList<string> flexJobs)
        => name != null && flexJobs.Count > 0 ? $"{member} (or {Occupant.DescribeJobs(flexJobs)})" : member;

    /// <summary>"3 in · 2 reserved · 3 open" as chips.</summary>
    public void DrawSlotCounts(Recruitment recruitment)
    {
        var view = this.CurrentView(recruitment);
        var states = recruitment.Slots.Select(s => StateOf(s, view)).ToList();
        UiKit.Chip($"{states.Count(s => s.Group == SlotGroup.In)} in", UiKit.Green);
        ImGui.SameLine(0, 4 * UiKit.Scale);
        UiKit.Chip($"{states.Count(s => s.Group == SlotGroup.Waiting)} reserved", UiKit.Yellow);
        ImGui.SameLine(0, 4 * UiKit.Scale);
        UiKit.Chip($"{states.Count(s => s.Group == SlotGroup.Open)} open", UiKit.Grey);
    }

    /// <summary>The same counts as one dim line, for the compact panel.</summary>
    public string SlotCountsText(Recruitment recruitment)
    {
        var view = this.CurrentView(recruitment);
        var states = recruitment.Slots.Select(s => StateOf(s, view)).ToList();
        return $"{states.Count(s => s.Group == SlotGroup.In)} in · {states.Count(s => s.Group == SlotGroup.Waiting)} reserved · {states.Count(s => s.Group == SlotGroup.Open)} open";
    }

    /// <summary>
    /// The main window's slots in two tables: the taken ones (who's in each, with their job's icon), then the open ones
    /// (the jobs each takes). Each row has its status and ends with the slot's position, which the leader can change.
    /// </summary>
    public void DrawSlotsTable(Recruitment recruitment, SessionSnapshot snapshot)
    {
        var view = this.CurrentView(recruitment);
        var editPositions = !recruitment.IsClosedAt(DateTimeOffset.UtcNow);
        if (editPositions && snapshot.Labels.Message is { } labelsMessage)
        {
            UiText.Error(labelsMessage);
        }

        if (editPositions && snapshot.Slots is { Failed: true, Message: { } slotsMessage })
        {
            UiText.Error(slotsMessage);
        }

        if (snapshot.Asking is { Failed: true, Message: { } askingMessage })
        {
            UiText.Error(askingMessage);
        }

        this.DrawSwapError(view, snapshot);

        var rows = recruitment.Slots.OrderBy(s => s.Position).Select(s => (Slot: s, State: WithAnswer(StateOf(s, view), Invitation.For(s, recruitment.Invitations)))).ToList();
        var taken = rows.Where(r => r.State.Name != null).ToList();
        var open = rows.Where(r => r.State.Name == null).ToList();
        if (taken.Count > 0)
        {
            this.DrawSlotRows("##taken", "Taken by", taken, recruitment, editPositions, snapshot);
        }

        if (open.Count > 0)
        {
            if (taken.Count > 0)
            {
                ImGui.Spacing();
            }

            this.DrawSlotRows("##open", "Open for", open, recruitment, editPositions, snapshot);
        }
    }

    private void DrawSlotRows(string id, string header, IReadOnlyList<(Slot Slot, SlotState State)> rows, Recruitment recruitment, bool editPositions, SessionSnapshot snapshot)
    {
        var view = this.CurrentView(recruitment);
        var inParty = view?.Party.Members ?? [];
        var quickColumn = editPositions && rows.All(r => r.State.Name == null);
        using var table = ImRaii.Table(id, (editPositions ? 4 : 3) + (quickColumn ? 1 : 0), ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.SizingStretchProp);
        if (!table.Success)
        {
            return;
        }

        ImGui.TableSetupColumn(header, ImGuiTableColumnFlags.WidthStretch, 1);
        if (quickColumn)
        {
            ImGui.TableSetupColumn("Hold for", ImGuiTableColumnFlags.WidthStretch, 2);
        }

        var answerable = editPositions && rows.Any(r => Invitation.For(r.Slot, recruitment.Invitations) is { Choices.Count: > 0 });
        ImGui.TableSetupColumn("##status", ImGuiTableColumnFlags.WidthFixed, (answerable ? 128 : 92) * UiKit.Scale);
        ImGui.TableSetupColumn("Position", ImGuiTableColumnFlags.WidthFixed, (editPositions ? 60 : 30) * UiKit.Scale);
        if (editPositions)
        {
            ImGui.TableSetupColumn("##hold", ImGuiTableColumnFlags.WidthFixed, 56 * UiKit.Scale);
        }

        ImGui.TableNextRow(ImGuiTableRowFlags.Headers);
        for (var column = 0; column < ImGui.TableGetColumnCount(); column++)
        {
            ImGui.TableSetColumnIndex(column);
            ImGui.TableHeader(ImGui.TableGetColumnName(column));
            UiKit.Tooltip(quickColumn && column == 1 ? QuickHolds.Explanation : null);
        }

        foreach (var (slot, state) in rows)
        {
            using var rowId = ImRaii.PushId(slot.Position);
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            if (state.Name != null)
            {
                this.DrawSlotMember(slot, view, snapshot, editPositions, state.Job, state.Name, state.Group == SlotGroup.In && state.Color == UiKit.Green ? ImGuiColors.DalamudWhite : state.Color, 22);
                UiKit.Tooltip(state.Detail);
                if (editPositions)
                {
                    this.DrawJobSwap(slot, view, snapshot);
                }

                if (editPositions && slot.Occupant is { Held: true, Name: null, InParty: false } held && state.Group == SlotGroup.Waiting)
                {
                    ImGui.SameLine();
                    quickHolds.Draw(recruitment, slot, inParty, snapshot.Slots.Busy, () => this.OpenHoldPopup(slot, held));
                }
            }
            else
            {
                icons.DrawJobs(slot.AcceptedJobs, 22);
            }

            if (quickColumn)
            {
                ImGui.TableNextColumn();
                if (!slot.IsTaken)
                {
                    quickHolds.Draw(recruitment, slot, inParty, snapshot.Slots.Busy, () => this.OpenHoldPopup(slot));
                }
            }

            ImGui.TableNextColumn();
            UiKit.Chip(state.Status, state.Color, state.Detail);
            if (editPositions)
            {
                this.DrawAnswerButton(Invitation.For(slot, recruitment.Invitations), snapshot.Acting);
            }

            ImGui.TableNextColumn();
            if (editPositions)
            {
                this.DrawPositionCombo(recruitment, slot, snapshot.Labels.Busy);
                ImGui.TableNextColumn();
                this.DrawHoldButton(recruitment, slot, snapshot.Slots.Busy);
            }
            else
            {
                ImGui.AlignTextToFramePadding();
                ImGui.TextColored(slot.Label != null ? UiKit.Violet : UiKit.Muted, slot.Label ?? "-");
            }
        }
    }

    /// <summary>
    /// For an open slot, holding it for someone who isn't on pfsear.ch (as the website's "Hold it for someone" does); for
    /// a slot held for someone, changing who (their name, world and jobs) or opening it again. Each a pfsear.ch call, on
    /// the leader's confirmation in a popup.
    /// </summary>
    private void DrawHoldButton(Recruitment recruitment, Slot slot, bool busy)
    {
        var name = slot.Name;
        if (!slot.IsTaken)
        {
            using (ImRaii.Disabled(busy))
            {
                if (UiKit.IconButton("##occupy", FontAwesomeIcon.UserPlus, $"Mark {name} taken: hold it for a friend or someone else, by the jobs they'd play, and by name if you know it."))
                {
                    this.OpenHoldPopup(slot);
                }
            }

            this.DrawHoldPopup(recruitment, slot, name);
            return;
        }

        if (slot.Occupant is not { Held: true } held)
        {
            return;
        }

        using (ImRaii.Disabled(busy))
        {
            if (UiKit.IconButton("##changeHeld", FontAwesomeIcon.UserEdit, $"Change who {name} is held for: their name, world or jobs."))
            {
                this.OpenHoldPopup(slot, held);
            }
        }

        this.DrawHoldPopup(recruitment, slot, name);
        ImGui.SameLine(0, 2 * UiKit.Scale);
        using (ImRaii.Disabled(busy))
        {
            if (UiKit.IconButton("##vacate", FontAwesomeIcon.UserMinus, $"Open {name} again: stop holding it for {held.NameWithWorld}."))
            {
                ImGui.OpenPopup("##vacatePopup");
            }
        }

        // The other popup opens once this one is done, at the same level.
        var change = false;
        using (var popup = ImRaii.Popup("##vacatePopup"))
        {
            if (popup.Success)
            {
                change = ImGui.Selectable($"Hold {name} for someone else…");
                if (ImGui.Selectable($"Stop holding {name} for {held.NameWithWorld}, and open it for anyone"))
                {
                    session.VacateSlot(slot.Position, name);
                }
            }
        }

        if (change)
        {
            this.OpenHoldPopup(slot, held);
        }
    }

    private void OpenHoldPopup(Slot slot, Occupant? held = null)
    {
        this.holdSent = null;
        this.holdDrafts[slot.Position] = new HoldDraft(slot.AcceptedJobs, held);
        holdForm.Open();
        ImGui.OpenPopup("##holdPopup");
    }

    private void DrawHoldPopup(Recruitment recruitment, Slot slot, string name)
    {
        using var padding = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, new Vector2(12, 10) * UiKit.Scale);
        using var popup = ImRaii.Popup("##holdPopup");
        padding.Dispose();
        if (!popup.Success || !this.holdDrafts.TryGetValue(slot.Position, out var draft))
        {
            return;
        }

        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + (HoldForm.Width * UiKit.Scale));
        try
        {
            this.DrawTitle(draft.Held == null ? $"Hold {slot.Name}" : $"Change who has {slot.Name}");
            holdForm.Draw(draft, friend => HoldFriends.SpotOf(friend, recruitment, slot.Position));
            this.DrawHoldButtons(draft, slot, name, session.GetSnapshot().Slots);
        }
        finally
        {
            ImGui.PopTextWrapPos();
        }
    }

    /// <summary>The popup stays open until pfsear.ch has answered, so a refused hold keeps what was typed.</summary>
    private void DrawHoldButtons(HoldDraft draft, Slot slot, string name, ActionStatus status)
    {
        if (this.holdSent == slot.Position && !status.Busy)
        {
            if (!status.Failed)
            {
                this.holdSent = null;
                ImGui.CloseCurrentPopup();
                return;
            }

            UiText.Error(status.Message ?? "pfsear.ch didn't take it.");
        }

        var jobs = draft.Jobs;
        using (ImRaii.Disabled(jobs.Count == 0 || !draft.Changes || status.Busy))
        {
            if (UiKit.ColoredButton(status.Busy ? "Saving…" : draft.Held == null ? "Hold it" : "Save", UiKit.AcceptButton))
            {
                if (draft.Held == null)
                {
                    session.OccupySlot(slot.Position, name, jobs, draft.Name, draft.World);
                }
                else
                {
                    session.ChangeHeld(slot.Position, name, jobs, draft.Name, draft.World);
                }

                this.holdSent = slot.Position;
            }
        }

        UiKit.Tooltip(jobs.Count == 0 ? "Pick at least one job." : !draft.Changes ? "Nothing changed yet." : null);
        ImGui.SameLine();
        if (ImGui.Button("Cancel"))
        {
            ImGui.CloseCurrentPopup();
        }
    }

    /// <summary>
    /// The compact panel's slots: one line each, taken ones first, with who's in it (or the jobs it takes), a status
    /// dot, the slot's position, which the leader can change here too, and holding or freeing it.
    /// </summary>
    public void DrawSlotsCompact(Recruitment recruitment, SessionSnapshot snapshot)
    {
        var view = this.CurrentView(recruitment);
        var editPositions = !recruitment.IsClosedAt(DateTimeOffset.UtcNow);
        if (editPositions && snapshot.Labels.Message is { } labelsMessage)
        {
            UiText.Error(labelsMessage);
        }

        if (editPositions && snapshot.Slots is { Failed: true, Message: { } slotsMessage })
        {
            UiText.Error(slotsMessage);
        }

        this.DrawSwapError(view, snapshot);

        using var table = ImRaii.Table("##slotsCompact", editPositions ? 4 : 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp);
        if (!table.Success)
        {
            return;
        }

        ImGui.TableSetupColumn("##who", ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableSetupColumn("##dot", ImGuiTableColumnFlags.WidthFixed, 10 * UiKit.Scale);
        ImGui.TableSetupColumn("##pos", ImGuiTableColumnFlags.WidthFixed, (editPositions ? 56 : 26) * UiKit.Scale);
        if (editPositions)
        {
            ImGui.TableSetupColumn("##hold", ImGuiTableColumnFlags.WidthFixed, 56 * UiKit.Scale);
        }

        var rows = recruitment.Slots.OrderBy(s => s.Position).Select(s => (Slot: s, State: WithAnswer(StateOf(s, view), Invitation.For(s, recruitment.Invitations)))).OrderBy(r => r.State.Name == null).ToList();
        foreach (var (slot, state) in rows)
        {
            using var rowId = ImRaii.PushId(slot.Position);
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            if (state.Name != null)
            {
                var name = ShortName.Of(state.Name);
                this.DrawSlotMember(slot, view, snapshot, editPositions, state.Job, name, state.Status == "In party" || state.Status == "Taken" ? ImGuiColors.DalamudWhite : state.Color, 18,
                    state.Status is "In party" or "Taken" or "Reserved" ? null : state.Status.ToLowerInvariant());
                if (editPositions)
                {
                    this.DrawJobSwap(slot, view, snapshot);
                }
            }
            else
            {
                icons.DrawJobs(slot.AcceptedJobs, 18);
                ImGui.SameLine();
                ImGui.AlignTextToFramePadding();
                ImGui.TextDisabled(state.Status == "Open" ? "open" : "not synced");
            }

            ImGui.TableNextColumn();
            UiKit.Dot(state.Group == SlotGroup.Open && state.Status == "Open" ? UiKit.Muted : state.Color, state.Detail ?? state.Status);

            ImGui.TableNextColumn();
            if (editPositions)
            {
                this.DrawPositionCombo(recruitment, slot, snapshot.Labels.Busy);
                ImGui.TableNextColumn();
                this.DrawHoldButton(recruitment, slot, snapshot.Slots.Busy);
            }
            else
            {
                ImGui.AlignTextToFramePadding();
                ImGui.TextDisabled(slot.Label ?? "-");
            }
        }
    }

    /// <summary>
    /// A slot's position on pfsear.ch: none, or one of the eight. One another slot has moves here, leaving that one
    /// without. Each pick is a pfsear.ch call (<c>POST /api/plugin/recruitment/labels</c>).
    /// </summary>
    private void DrawPositionCombo(Recruitment recruitment, Slot slot, bool busy)
    {
        ImGui.SetNextItemWidth(56 * UiKit.Scale);
        using (ImRaii.Disabled(busy))
        {
            using var combo = ImRaii.Combo("##position", slot.Label ?? "-");
            if (combo.Success)
            {
                if (ImGui.Selectable("-", slot.Label == null))
                {
                    session.SetLabels(PositionEdit.Changes(recruitment, slot.Position, null));
                }

                foreach (var position in Positions.All)
                {
                    var holder = PositionEdit.HolderOf(recruitment, position, slot.Position);
                    if (ImGui.Selectable(holder != null ? $"{position} (moves here)" : position, slot.Label == position))
                    {
                        session.SetLabels(PositionEdit.Changes(recruitment, slot.Position, position));
                    }

                    if (ImGui.IsItemHovered())
                    {
                        ImGui.SetTooltip($"{string.Join("/", Positions.JobsOf(position))}" + (holder != null ? $"\nThe slot {(holder.Holder is { } who ? $"of {who}" : $"for {holder.Jobs()}")} has it now and is left without one." : ""));
                    }
                }
            }
        }

        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip(slot.Label is { } label && Positions.IsPosition(label)
                ? $"Position {label} ({string.Join("/", Positions.JobsOf(label))}). Pick another, or none."
                : "No position. Pick one: the party decides who's MT/OT and M1/M2.");
        }
    }

    // ---- Registrations ---------------------------------------------------------------------------------------------

    /// <summary>Pending registrations with Accept and Decline, then the ones waiting without a slot, with a slot picker.</summary>
    public void DrawRegistrations(Recruitment recruitment, SessionSnapshot snapshot)
    {
        var closed = recruitment.IsClosedAt(DateTimeOffset.UtcNow);
        var rows = this.pendingInFull.Update(recruitment);
        var waiting = rows.Where(r => r.Registration.IsWaitingWithoutSlot).ToList();
        var withSlot = rows.Where(r => !r.Registration.IsWaitingWithoutSlot).ToList();
        ImGui.BeginGroup();
        if (rows.Count == 0)
        {
            ImGui.TextDisabled("Nobody is waiting.");
        }

        if (withSlot.Count > 0)
        {
            this.DrawPendingTable("##pending", recruitment, withSlot, snapshot, closed);
        }

        if (waiting.Count > 0)
        {
            ImGui.Spacing();
            ImGui.TextUnformatted($"Waiting without a slot ({waiting.Count})");
            ImGui.SameLine();
            ImGui.TextDisabled("· a sync removed the slot they asked for");
            this.DrawPendingTable("##waiting", recruitment, waiting, snapshot, closed);
        }

        ImGui.EndGroup();
        this.pendingInFull.Drawn();

        // Below the rows: above, it would push their buttons down.
        if (snapshot.ActionError != null)
        {
            UiText.Error(snapshot.ActionError);
        }
    }

    /// <summary>At the right end of the registrations' heading while auto-refresh is off: that new ones don't show by themselves, and a way to have them do.</summary>
    /// <returns>Whether there was anything to draw.</returns>
    public bool DrawAutoRefreshOff(Recruitment recruitment)
    {
        // On another character auto-refresh pauses, so turning it on wouldn't check this one.
        if (config.BackgroundChecks || recruitment.IsClosedAt(DateTimeOffset.UtcNow) || session.OtherCharacter(recruitment) != null)
        {
            return false;
        }

        UiKit.RightAligned("##autoRefreshOff", () =>
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(UiKit.Orange, "Auto-refresh is off");
            UiKit.Tooltip("You only see new registrations when you open a pfsear.ch window or press Refresh,\nand nothing tells you about them.");
            ImGui.SameLine();
            if (ImGui.SmallButton("Turn on"))
            {
                this.SetBackgroundChecks(true);
            }

            UiKit.Tooltip(this.BackgroundChecksExplained());
        });
        return true;
    }

    /// <summary>
    /// Compact pending registrations: accept and decline icons for ones with a slot, and a way to the main window for
    /// the rest (registrations waiting without a slot, or more than fit).
    /// </summary>
    public void DrawPendingCompact(Recruitment recruitment, SessionSnapshot snapshot, Action openMainWindow)
    {
        const int MaxRows = 4;
        var closed = recruitment.IsClosedAt(DateTimeOffset.UtcNow);
        if (recruitment.AskingParty)
        {
            UiText.Wrapped(UiKit.Orange, "Only those you asked see it on pfsear.ch, and nobody else can register.");
            this.DrawOpenToEveryone(recruitment, snapshot);
            if (snapshot.Asking is { Failed: true, Message: { } askingMessage })
            {
                UiText.Error(askingMessage);
            }
        }

        var pending = recruitment.Registrations.Where(r => r.IsPending).OrderBy(r => r.CreatedAt).ToList();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("Pending");
        ImGui.SameLine();
        UiKit.Chip(pending.Count.ToString(), pending.Count > 0 ? UiKit.Violet : UiKit.Grey);
        this.DrawAutoRefreshOff(recruitment);

        var rows = this.pendingCompact.Update(recruitment).Where(r => !r.Registration.IsWaitingWithoutSlot).Take(MaxRows).ToList();
        ImGui.BeginGroup();
        foreach (var (registration, outcome) in rows)
        {
            using var id = ImRaii.PushId(registration.Id);
            icons.DrawJob(registration.Job, 18);
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(registration.Character.Name);
            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip($"{registration.Character.NameWithWorld}, asked {UiText.Ago(registration.CreatedAt)}");
            }

            notes.DrawFor(registration);

            if (recruitment.GetSlot(registration.Position)?.Label is { } label)
            {
                ImGui.SameLine(0, 4 * UiKit.Scale);
                ImGui.TextDisabled($"· {label}");
            }
            UiKit.RightAligned("##decide", () => this.DrawDecision(recruitment, registration, outcome, snapshot, closed, compact: true));
        }

        ImGui.EndGroup();
        this.pendingCompact.Drawn();
        if (snapshot.ActionError != null)
        {
            UiText.Error(snapshot.ActionError);
        }

        var more = pending.Count - rows.Count(r => r.Outcome == null);
        if (more <= 0)
        {
            return;
        }

        var waiting = pending.Count(r => r.IsWaitingWithoutSlot);
        using (ImRaii.PushColor(ImGuiCol.Button, Vector4.Zero).Push(ImGuiCol.Text, UiKit.Grey))
        {
            if (ImGui.SmallButton(waiting == more ? $"+{more} waiting without a slot, in the pfsear.ch window" : $"+{more} more in the pfsear.ch window"))
            {
                openMainWindow();
            }
        }
    }

    private void DrawPendingTable(string id, Recruitment recruitment, IReadOnlyList<PendingRow> rows, SessionSnapshot snapshot, bool closed)
    {
        using var table = ImRaii.Table(id, 4, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp);
        if (!table.Success)
        {
            return;
        }

        ImGui.TableSetupColumn("Character", ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableSetupColumn("Position", ImGuiTableColumnFlags.WidthFixed, 70 * UiKit.Scale);
        ImGui.TableSetupColumn("Asked", ImGuiTableColumnFlags.WidthFixed, 70 * UiKit.Scale);
        ImGui.TableSetupColumn("##actions", ImGuiTableColumnFlags.WidthFixed, DecisionWidth(rows.Any(r => r.Registration.IsWaitingWithoutSlot)));

        foreach (var (registration, outcome) in rows)
        {
            using var rowId = ImRaii.PushId(registration.Id);
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            this.DrawMember(registration.Job, registration.Character.NameWithWorld, ImGuiColors.DalamudWhite, 22);
            notes.DrawFor(registration);

            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            if (registration.Position is null)
            {
                ImGui.TextDisabled("no slot");
            }
            else if (recruitment.GetSlot(registration.Position)?.Label is { } label)
            {
                ImGui.TextColored(UiKit.Violet, label);
            }
            else
            {
                ImGui.TextDisabled("-");
            }

            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            ImGui.TextDisabled(UiText.Ago(registration.CreatedAt));
            ImGui.TableNextColumn();
            this.DrawDecision(recruitment, registration, outcome, snapshot, closed, compact: false);
        }
    }

    /// <summary>Room for Accept and Decline with its caret, and the slot picker of those waiting without a slot.</summary>
    private static float DecisionWidth(bool withSlotPicker)
    {
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var buttons = UiKit.ButtonWidth("Accept") + spacing + UiKit.ButtonWidth("Decline") + UiKit.IconButtonWidth(FontAwesomeIcon.CaretDown);
        return withSlotPicker ? (SlotPickerWidth * UiKit.Scale) + spacing + buttons : buttons;
    }

    /// <summary>Accept and Decline, or in their place how it's being answered or was.</summary>
    private void DrawDecision(Recruitment recruitment, Registration registration, string? outcome, SessionSnapshot snapshot, bool closed, bool compact)
    {
        if (outcome != null)
        {
            UiKit.RowText(outcome == "Accepted" ? UiKit.Green : UiKit.Grey, outcome);
        }
        else if (snapshot.Deciding.TryGetValue(registration.Id, out var accepting))
        {
            UiKit.RowText(UiKit.Grey, accepting ? "Accepting…" : "Declining…");
        }
        else
        {
            this.DrawDecisionButtons(recruitment, registration, closed, compact);
        }
    }

    private void DrawDecisionButtons(Recruitment recruitment, Registration registration, bool closed, bool compact)
    {
        if (registration.IsWaitingWithoutSlot)
        {
            this.DrawAcceptIntoSlot(recruitment, registration, closed);
        }
        else
        {
            var slotTaken = recruitment.Slots.FirstOrDefault(s => s.Position == registration.Position)?.IsTaken == true;
            using (ImRaii.Disabled(closed || slotTaken))
            {
                var accepted = compact
                    ? UiKit.IconButton("##accept", FontAwesomeIcon.Check, slotTaken ? "That slot is taken." : $"Accept {registration.Character.NameWithWorld}", UiKit.AcceptButton)
                    : UiKit.ColoredButton("Accept", UiKit.AcceptButton);
                if (accepted)
                {
                    session.Accept(registration);
                }
            }

            if (!compact && slotTaken && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            {
                ImGui.SetTooltip("That slot is taken.");
            }
        }

        ImGui.SameLine();
        this.DrawDecline(recruitment, registration, closed, compact);
    }

    /// <summary>
    /// Decline, with a menu to also keep them from asking again: 30 min, 2 h, or a ban for this recruitment (confirmed
    /// first). The leader's own registration only gets a plain decline: pfsear.ch refuses to block it.
    /// </summary>
    private void DrawDecline(Recruitment recruitment, Registration registration, bool disabled, bool compact)
    {
        var own = recruitment.IsLeadersOwn(registration);
        using (ImRaii.Disabled(disabled))
        {
            var pressed = compact
                ? UiKit.IconButton("##decline", FontAwesomeIcon.Times, own ? $"Decline {registration.Character.NameWithWorld}" : "Decline, and optionally keep them from asking again.", UiKit.DeclineButton)
                : own ? UiKit.ColoredButton("Decline", UiKit.DeclineButton) : UiKit.MenuButton("Decline", UiKit.DeclineButton);
            if (pressed)
            {
                if (own)
                {
                    session.Decline(registration);
                }
                else
                {
                    ImGui.OpenPopup("##declineMenu");
                }
            }
        }

        if (!compact && !own && ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("Decline, and optionally keep them from asking again.");
        }

        using (var menu = ImRaii.Popup("##declineMenu"))
        {
            if (menu.Success)
            {
                if (ImGui.Selectable("Decline"))
                {
                    session.Decline(registration);
                }

                if (ImGui.Selectable("Decline + block 30 min"))
                {
                    session.Decline(registration, DeclineBlock.ForMinutes(30));
                }

                if (ImGui.Selectable("Decline + block 2 h"))
                {
                    session.Decline(registration, DeclineBlock.ForMinutes(120));
                }

                if (ImGui.Selectable("Decline + ban for this recruitment…"))
                {
                    // The confirmation opens outside this menu, which closes now.
                    this.banRequested = registration.Id;
                }
            }
        }

        const string banPopup = "Ban from this recruitment?###ban";
        if (this.banRequested == registration.Id)
        {
            this.banRequested = null;
            ImGui.OpenPopup(banPopup);
        }

        var open = true;
        if (!ImGui.BeginPopupModal(banPopup, ref open, ImGuiWindowFlags.AlwaysAutoResize))
        {
            return;
        }

        ImGui.TextUnformatted($"Decline {registration.Character.NameWithWorld} and ban them for as long as this recruitment is open?");
        ImGui.TextDisabled("They can't register in it again or post in its public chat. You can lift the ban on pfsear.ch.");
        ImGui.Spacing();
        if (UiKit.ColoredButton("Decline and ban", UiKit.DeclineButton))
        {
            session.Decline(registration, DeclineBlock.Ban);
            ImGui.CloseCurrentPopup();
        }

        ImGui.SameLine();
        if (ImGui.Button("Cancel"))
        {
            ImGui.CloseCurrentPopup();
        }

        ImGui.EndPopup();
    }

    /// <summary>For a registration waiting without a slot: pick an open slot that takes its job, then accept into it.</summary>
    private void DrawAcceptIntoSlot(Recruitment recruitment, Registration registration, bool disabled)
    {
        var candidates = recruitment.Slots.Where(s => !s.IsTaken && s.Takes(registration.Job)).OrderBy(s => s.Position).ToList();
        if (candidates.Count == 0)
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextDisabled("no open slot takes " + registration.Job);
            return;
        }

        if (!this.pickedSlots.TryGetValue(registration.Id, out var picked) || candidates.All(s => s.Position != picked))
        {
            picked = candidates[0].Position;
        }

        ImGui.SetNextItemWidth(SlotPickerWidth * UiKit.Scale);
        using (var combo = ImRaii.Combo("##slot", recruitment.GetSlot(picked)?.Describe() ?? ""))
        {
            if (combo.Success)
            {
                foreach (var slot in candidates)
                {
                    using var slotId = ImRaii.PushId(slot.Position);
                    if (ImGui.Selectable(slot.Describe(), slot.Position == picked))
                    {
                        picked = slot.Position;
                    }
                }
            }
        }

        this.pickedSlots[registration.Id] = picked;
        ImGui.SameLine();
        using (ImRaii.Disabled(disabled))
        {
            if (UiKit.ColoredButton("Accept", UiKit.AcceptButton))
            {
                session.Accept(registration, picked);
            }
        }
    }

    // ---- Password --------------------------------------------------------------------------------------------------

    /// <summary>
    /// The recruitment's password with Copy. In full, also "Change", a menu to generate one, set your own, or clear it
    /// (each a pfsear.ch call, on click only).
    /// </summary>
    public void DrawPassword(Recruitment recruitment, SessionSnapshot snapshot, bool compact)
    {
        using var id = ImRaii.PushId("password");
        if (recruitment.Password is { } current)
        {
            UiKit.Icon(FontAwesomeIcon.Lock, UiKit.Violet);
            ImGui.SameLine(0, 4 * UiKit.Scale);
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(UiKit.Violet, current);
            ImGui.SameLine();
            if (UiKit.IconButton("##copy", FontAwesomeIcon.Copy, "Copy the password, to paste into Recruitment Criteria's password field."))
            {
                ImGui.SetClipboardText(current);
            }
        }
        else
        {
            UiKit.Icon(FontAwesomeIcon.LockOpen, UiKit.Muted);
            ImGui.SameLine(0, 4 * UiKit.Scale);
            ImGui.AlignTextToFramePadding();
            ImGui.TextDisabled("No password");
        }

        if (compact)
        {
            return;
        }

        var busy = snapshot.Password.Busy;
        ImGui.SameLine();
        using (ImRaii.Disabled(busy))
        {
            if (busy ? ImGui.Button("Saving…") : UiKit.MenuButton("Change"))
            {
                ImGui.OpenPopup("##passwordMenu");
            }
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("Generate a new password, set your own, or clear it. Accepted members see it on pfsear.ch, and get it when called in.");
        }

        if (!busy && snapshot.Password.Message is { } message)
        {
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(snapshot.Password.Failed ? UiKit.Red : UiKit.Grey, message);
        }

        using var popup = ImRaii.Popup("##passwordMenu");
        if (popup.Success)
        {
            this.DrawPasswordMenu(recruitment, busy);
        }
    }

    /// <summary>Who sees the recruitment on pfsear.ch, and changing that.</summary>
    public void DrawAudience(Recruitment recruitment, SessionSnapshot snapshot)
    {
        var unsupported = recruitment.AskingParty ? "You're asking the party first: nobody else sees it listed until you open it to everyone. Anyone with its link can see it."
            : recruitment.Audience == null ? "pfsear.ch doesn't support this from the plugin yet. Change the visibility on the website." : null;
        var label = recruitment.AskingParty ? "Visible by those asked" : recruitment.Audience is { } audience ? "Visible by " + audience.Describe() : "Visibility";
        if (this.audiencePicker.Draw(label, recruitment.Audience, unsupported, snapshot.Audience.Busy, "Save") is { } picked)
        {
            session.SetAudience(picked);
        }

        if (!snapshot.Audience.Busy && snapshot.Audience.Message is { } message)
        {
            UiText.Error(message);
        }
    }

    private void DrawPasswordMenu(Recruitment recruitment, bool busy)
    {
        using (ImRaii.Disabled(busy))
        {
            if (ImGui.Button("Generate a new one"))
            {
                session.GeneratePassword();
                ImGui.CloseCurrentPopup();
            }
        }

        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip("Have pfsear.ch pick a new password (1000-9999).");
        }

        ImGui.Spacing();
        ImGui.TextDisabled("Or your own, 1000-9999:");
        ImGui.SetNextItemWidth(70 * UiKit.Scale);
        ImGui.InputTextWithHint("##newPassword", "4271", ref this.passwordInput, 4, ImGuiInputTextFlags.CharsDecimal);
        var valid = ListingPassword.ToNumber(this.passwordInput) != null;
        ImGui.SameLine();
        using (ImRaii.Disabled(busy || !valid))
        {
            if (ImGui.Button("Set"))
            {
                session.SetPassword(this.passwordInput);
                this.passwordInput = "";
                ImGui.CloseCurrentPopup();
            }
        }

        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip(valid ? "Make this the recruitment's password on pfsear.ch." : ListingPassword.RangeMessage);
        }

        if (this.passwordInput.Length == 4 && !valid)
        {
            // Refused here in pfsear.ch's own words, rather than sending it to get a 422.
            UiText.Error(ListingPassword.RangeMessage);
        }

        if (recruitment.Password == null)
        {
            return;
        }

        ImGui.Separator();
        using (ImRaii.Disabled(busy))
        {
            if (ImGui.Selectable("Clear the password"))
            {
                session.SetPassword(null);
            }
        }

        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip("Remove the password on pfsear.ch. A private listing keeps whatever password it has in game.");
        }
    }

    // ---- Listing and pfsear.ch status ------------------------------------------------------------------------------

    /// <summary>
    /// Whether pfsear.ch is up to date with the party in game, apart from the listing: "up to date", or what a sync
    /// would change, each with its fix where there's one.
    /// </summary>
    public void DrawFreshness(ListingView? view, SessionSnapshot snapshot)
    {
        if (view?.Freshness is not { } freshness)
        {
            return;
        }

        if (freshness.UpToDate)
        {
            ImGui.TextUnformatted("pfsear.ch is up to date with the party");
            return;
        }

        ImGui.TextColored(UiKit.Orange, "pfsear.ch is behind the game");
        foreach (var change in freshness.Changes)
        {
            ImGui.TextWrapped("• " + change.Description);
            if (change.Correction is { } correction)
            {
                this.DrawJobCorrection(correction, snapshot);
            }

            if (change.Identities.Count > 0)
            {
                this.DrawIdentities(change, snapshot, compact: false);
            }
        }

        this.DrawWaitsFor(view);
        if (snapshot.Job is { Failed: true, Message: { } jobError })
        {
            UiText.Error(jobError);
        }

        if (snapshot.Held is { Failed: true, Message: { } heldError })
        {
            UiText.Error(heldError);
        }
    }

    /// <summary>For the compact panel: how much a sync would change on pfsear.ch, and the first changes; nothing while it's up to date.</summary>
    public void DrawFreshnessCompact(ListingView? view, SessionSnapshot snapshot)
    {
        if (view?.Freshness is not { } freshness)
        {
            return;
        }

        if (freshness.UpToDate)
        {
            return;
        }

        var count = freshness.Changes.Count;
        UiKit.Dot(UiKit.Orange);
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted($"pfsear.ch: {count} change{(count == 1 ? "" : "s")}");
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(string.Join("\n", freshness.Changes.Select(c => c.Description)));
        }

        using var indent = ImRaii.PushIndent(16 * UiKit.Scale, false);
        foreach (var change in freshness.Changes.Take(2))
        {
            UiText.Wrapped(UiKit.Grey, change.Description);
            if (change.Correction is { } correction)
            {
                this.DrawJobCorrection(correction, snapshot);
            }

            if (change.Identities.Count > 0)
            {
                this.DrawIdentities(change, snapshot, compact: true);
            }
        }

        if (count > 2)
        {
            ImGui.TextDisabled($"and {count - 2} more in the pfsear.ch window");
        }

        this.DrawWaitsFor(view);
        if (snapshot.Job is { Failed: true, Message: { } jobError })
        {
            UiText.Error(jobError);
        }

        if (snapshot.Held is { Failed: true, Message: { } heldError })
        {
            UiText.Error(heldError);
        }
    }

    /// <summary>For the compact panel: one line on how much of the listing differs, details on hover; nothing while it matches.</summary>
    public void DrawListingStatusCompact(ListingView? view)
    {
        if (view is null or { ListingMatches: true })
        {
            return;
        }

        var (color, text, tooltip) = view.IsOwner && !view.ListingActive ? (UiKit.Orange, "Listing: none up", "Posting puts one up with:\n" + string.Join("\n", view.Changes.Select(c => c.Description)))
            : view.Comparison is not { Compared: true } && view.PrivacyChange == null ? (UiKit.Muted, "Listing: not compared", view.Comparison?.Problem)
            : (UiKit.Orange, view.IsOwner ? $"Listing and recruitment differ ({view.Changes.Count})" : $"Listing: {view.Changes.Count} to ask the party leader",
                string.Join("\n", view.Changes.Select(c => c.Description)));
        UiKit.Dot(color);
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(text);
        UiKit.Tooltip(tooltip);
    }

    // ---- Applying to the listing ------------------------------------------------------------------------------------

    public bool Applying => applier.IsBusy;

    public void DrawApplyButton(Recruitment recruitment, ListingView view)
    {
        if (applier.IsBusy)
        {
            if (ImGui.Button("Stop applying", new Vector2(-1, 0)))
            {
                applier.Cancel();
            }

            UiKit.Tooltip("Stops applying where it is. Anything not yet submitted stays unposted.");
            return;
        }

        // Otherwise always pressable: it stops with a message when it can't run.
        using (ImRaii.Disabled(view.CriteriaWindowOpen))
        {
            if (UiKit.ColoredButton(view.ListingActive ? "Apply to Party Finder" : "Post to Party Finder", UiKit.PrimaryButton, width: -1))
            {
                applier.Start();
            }
        }

        if (view.CriteriaWindowOpen)
        {
            UiKit.Tooltip("Close Recruitment Criteria first: this opens it again and sets its seats.");
            return;
        }

        if (!view.ListingActive)
        {
            UiKit.Tooltip("Opens the game's Party Finder windows, sets the seats to match the recruitment and puts the listing up, as you would by hand. Only runs when you press it.\n"
                          + (recruitment.Duty is { } duty ? $"Everything else stays as you last had it. If that isn't for {duty.Name}, it stops before posting for you to pick the duty."
                              : "The duty, comment and everything else stay as you last had them."));
            return;
        }

        UiKit.Tooltip("Opens the game's Party Finder windows and sets the seats to match the recruitment, as you would by hand. Only runs when you press it.\n"
                      + "How it applies is under Behaviour in Settings."
                      + (recruitment.IsClosedAt(DateTimeOffset.UtcNow) ? "\nThe recruitment is closed; it stops."
                          : !view.NeedsApply && view.Comparison is { Compared: true } ? "\nThe listing already matches; pressing it applies it again anyway."
                          : ""));
    }

    /// <summary>How applying goes, or why it stopped, with its steps.</summary>
    public void DrawApplyStatus()
    {
        var state = applier.State;
        if (state == ApplyState.Idle || state == ApplyState.Succeeded)
        {
            return;
        }

        UiText.Wrapped(state switch
        {
            ApplyState.Failed => UiKit.Red,
            ApplyState.NeedsLeader => UiKit.Orange,
            _ => ImGuiColors.DalamudWhite,
        }, applier.Status);
        using var node = ImRaii.TreeNode("Steps###applysteps");
        if (node.Success)
        {
            foreach (var step in applier.GetSteps())
            {
                UiText.Wrapped(UiKit.Grey, step);
            }
        }
    }

    // ---- Opening a recruitment ------------------------------------------------------------------------------------

    /// <summary>Where "Open from my listing" would read the listing from, or why it can't.</summary>
    public SyncSource DraftSource() => draftFactory.Source();

    /// <summary>"Open from my listing": reads the listing and the party (locally, nothing is sent) and opens the preview.</summary>
    public void DrawOpenFromListing(SyncSource source, bool primary, string label = "Open from my listing", float width = 0)
    {
        var available = source.Kind != SyncSourceKind.None;
        using (ImRaii.Disabled(!available))
        {
            var pressed = primary ? UiKit.ColoredButton(label, UiKit.PrimaryButton, width: width) : ImGui.Button(label);
            if (pressed)
            {
                if (draftFactory.Build(out var error) is { } draft)
                {
                    this.OpenFromListingError = null;
                    openRecruitmentWindow.Show(draft);
                }
                else
                {
                    this.OpenFromListingError = error;
                }
            }
        }

        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip(available
                ? "Draft a recruitment from your party's Party Finder listing, to check before anything is sent.\n" + source.Reason
                : source.Reason);
        }
    }

    /// <summary>"Plan from my listing": the same preview, for a recruitment for later, whatever is on now.</summary>
    /// <param name="error">Why the last press drafted nothing.</param>
    public void DrawPlanFromListing(ref string? error)
    {
        var source = this.DraftSource();
        var available = source.Kind != SyncSourceKind.None;
        using (ImRaii.Disabled(!available))
        {
            if (ImGui.Button("Plan from my listing"))
            {
                if (draftFactory.Build(out error, leadYourself: true) is { } draft)
                {
                    error = null;
                    openRecruitmentWindow.Show(draft.ForLater(), planning: true);
                }
            }
        }

        UiKit.Tooltip(available
            ? "Draft a recruitment for later from your party's Party Finder listing,\n"
              + "to check before anything is sent. One that's on now stays as it is.\n" + source.Reason
            : source.Reason);
    }

    /// <summary>The website's form, for when there's no listing to open one from.</summary>
    public void DrawOpenOnWebsite(string label)
    {
        if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.ExternalLinkAlt, label))
        {
            Util.OpenLink(WebsiteLinks.NewRecruitment(config.GetWebsiteUrl()));
        }

        UiKit.Tooltip("Opens the form on the website, to fill in yourself.");
    }

    /// <summary>
    /// "Open Recruitment Criteria" (or "Open your listing" while you lead and it's up), unless one of the party's own
    /// Party Finder windows is open already. The plugin reads whichever is open, as when it's opened by hand.
    /// </summary>
    public void DrawOpenPartyFinder()
    {
        var kind = opener.Shortcut();
        var busy = opener.Busy;
        if (kind == PartyFinderShortcutKind.None && !busy)
        {
            return;
        }

        using (ImRaii.Disabled(busy))
        {
            if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Users, busy ? "Opening the Party Finder…" : PartyFinderShortcut.Label(kind)))
            {
                opener.Start();
            }
        }

        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip("Opens the Party Finder and presses its Recruit Members button, as you would by hand: Recruitment Criteria,\n"
                             + "or your listing's details while you lead and it's up. The plugin reads the party's seats from it.");
        }

        if (!busy && opener.Error is { } error)
        {
            UiText.Error(error);
        }
    }

    // ---- Checking pfsear.ch -----------------------------------------------------------------------------------------

    public bool DrawRefreshButton()
    {
        var refreshing = session.GetSnapshot().Refreshing;
        using (ImRaii.Disabled(refreshing))
        {
            if (!UiKit.IconButton("##refresh", FontAwesomeIcon.Sync, refreshing ? "Checking pfsear.ch…" : "Fetch the recruitment from pfsear.ch now."))
            {
                return false;
            }
        }

        session.RefreshNow();
        return true;
    }

    /// <summary>Whether what's shown can still be taken as what pfsear.ch has.</summary>
    public CheckState Checked(SessionSnapshot snapshot)
        => CheckAge.Of(snapshot.LastPollAt, snapshot.Error != null, TimeSpan.FromSeconds(config.GetPollIntervalSeconds()), snapshot.Live, DateTimeOffset.UtcNow);

    /// <summary>"live" while changes show as they happen; otherwise "12 s ago", in orange once that's too long ago to go by, or in red that the last check failed. On hover, when the next one is due.</summary>
    public void DrawChecked(SessionSnapshot snapshot)
    {
        var ago = snapshot.LastPollAt is { } at ? UiText.Ago(at) : null;
        var next = snapshot.NextPollAt is { } n && n > DateTimeOffset.UtcNow ? $"\nNext check in {(int)(n - DateTimeOffset.UtcNow).TotalSeconds} s." : "";
        var age = ago ?? "not checked yet";
        var (text, color, tooltip) = this.Checked(snapshot) switch
        {
            CheckState.Failed => ("couldn't check", UiKit.Red, $"{snapshot.Error}\n{(ago == null ? "Not checked yet." : $"What's shown is from {ago}.")}"),
            CheckState.Old => (age, UiKit.Orange, "Last checked a while ago: what's shown may have changed since. Press Refresh."),
            CheckState.Fresh when snapshot.Live => ("live", ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled], "New registrations show here at once."),
            _ => (age, ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled], ago == null ? "Not checked yet." : $"Checked {ago}."),
        };
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(color, text);
        UiKit.Tooltip(snapshot.Live && snapshot.Error == null ? tooltip : tooltip + next);
    }

    /// <summary>The <see cref="Configuration.BackgroundChecks"/> checkbox, saved and applied on change.</summary>
    public void DrawBackgroundChecksToggle(string label)
    {
        var background = config.BackgroundChecks;
        if (ImGui.Checkbox(label, ref background))
        {
            this.SetBackgroundChecks(background);
        }

        UiKit.Tooltip(this.BackgroundChecksExplained());
    }

    /// <summary>The <see cref="Configuration.SyncWhenPartyChanges"/> checkbox, saved and applied on change.</summary>
    public void DrawPartyChangesToggle(string label)
    {
        var on = config.SyncWhenPartyChanges;
        if (ImGui.Checkbox(label, ref on))
        {
            config.SyncWhenPartyChanges = on;
            saveConfig();
            if (on)
            {
                partyChanges.OnTurnedOn();
            }
        }

        UiKit.Tooltip("When someone joins or leaves your party, the recruitment follows a few seconds later.\n"
                      + "Whoever joins is recorded by name, home world and job, and accepted if they registered.\n"
                      + "Works while you lead the party with your listing up, or once it's full.\n"
                      + "If anything else differs, it tells you instead. Your listing never changes.");
    }

    /// <summary>What an update by itself waits for, under what's out of date.</summary>
    private void DrawWaitsFor(ListingView view)
    {
        if (partyChanges.WaitsFor(view) is { } waits)
        {
            UiText.Wrapped(UiKit.Grey, waits);
        }
    }

    public void SetBackgroundChecks(bool on)
    {
        config.BackgroundChecks = on;
        saveConfig();
        session.OnBackgroundChecksChanged();
    }

    public string BackgroundChecksExplained()
        => $"On: new registrations show and notify you at most {config.GetPollIntervalSeconds()} s after they come in, usually at once, even with\n"
           + "no pfsear.ch window open. It also keeps your recruitment from closing early.\n"
           + "Off: fetch only when a pfsear.ch window opens, when you press Refresh, and after your own actions here.";

    /// <summary>Where to create a plugin token, while there's none or pfsear.ch turned it down.</summary>
    public void DrawTokenLink(SessionSnapshot snapshot)
    {
        var missing = string.IsNullOrWhiteSpace(config.Token);
        if (!missing && !snapshot.TokenRejected)
        {
            return;
        }

        var website = config.GetWebsiteUrl();
        if (!Uri.TryCreate(website, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            ImGui.TextDisabled("The website URL override isn't a valid http(s) URL, so there's no link to its Settings page.");
            return;
        }

        var url = WebsiteLinks.PluginTokens(website);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(missing ? "No token yet?" : "Token not accepted?");
        ImGui.SameLine();
        if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.ExternalLinkAlt, "Create one on pfsear.ch"))
        {
            Util.OpenLink(url);
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("Opens Settings → Plugin tokens on pfsear.ch (sign in there first):\n" + url
                             + "\nCreate a token and paste it into Plugin token in Settings here. It's shown only once.");
        }
    }

    // ---- Closing ---------------------------------------------------------------------------------------------------

    public bool CloseRequested(Recruitment recruitment) => this.closeRequestedFor == recruitment.Id;

    /// <summary>"Close recruitment…", which asks first (<see cref="DrawCloseConfirmation"/>).</summary>
    public void DrawCloseButton(Recruitment recruitment, SessionSnapshot snapshot, string label)
    {
        var busy = snapshot.Close.Busy;
        using (ImRaii.Disabled(busy))
        {
            if (ImGui.Button(busy ? "Closing…" : label))
            {
                this.closeRequestedFor = recruitment.Id;
                session.ResetCloseStatus();
            }
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(config.CloseWhenPartyFull
                ? "Close it on pfsear.ch: nobody can register for it any more. You can open it again for 3 hours.\nIt also closes by itself once your party is full (Settings)."
                : "Close it on pfsear.ch: nobody can register for it any more. You can open it again for 3 hours.");
        }
    }

    public static string CloseQuestion(Recruitment recruitment)
        => $"Close \"{recruitment.Title}\" on pfsear.ch? Nobody can register for it any more, unless you open it again within 3 hours.";

    /// <summary>The question "Close it?", with Close it and Cancel, once <see cref="DrawCloseButton"/> was pressed.</summary>
    public void DrawCloseConfirmation(Recruitment recruitment)
    {
        UiText.Warning(CloseQuestion(recruitment));
        if (UiKit.ColoredButton("Close it", UiKit.DeclineButton))
        {
            session.CloseRecruitment(automatic: false);
            this.closeRequestedFor = null;
        }

        ImGui.SameLine();
        if (ImGui.Button("Cancel"))
        {
            this.closeRequestedFor = null;
        }
    }

    // ---- A planned recruitment -------------------------------------------------------------------------------------

    public const string StartLabel = "Start with this party";

    /// <summary>Starts a planned recruitment with the party they're in; not while another of theirs is live.</summary>
    public void DrawStartButton(Guid id, SessionSnapshot snapshot)
    {
        var other = PartyRecruitment.InTheWayOf(id, snapshot.Recruitments);
        using (ImRaii.Disabled(other != null || snapshot.Acting))
        {
            if (ImGui.Button(snapshot.Start.Busy && snapshot.Start.RecruitmentId == id ? "Starting…" : StartLabel, new Vector2(UiKit.ButtonWidth(StartLabel), 0)))
            {
                session.StartRecruitment(id);
            }
        }

        UiKit.Tooltip(other != null
            ? $"\"{other.Title}\" is on now, and you can have one on at a time.\nClose it, or stop co-leading it, first."
            : "For when this party is up in the game: it moves from Planned to Now on pfsear.ch,\nand the plugin keeps your party and its listing in line with it.");
    }

    // ---- Another character's recruitment ---------------------------------------------------------------------------

    /// <summary>"This recruitment is for Adriana Fenwood, and you're on Clarissa Fenwood. Opening one for Clarissa closes it."</summary>
    public static void DrawOtherCharacter(Recruitment recruitment, (CharacterName Owner, CharacterName Current) characters)
        => UiText.Warning($"This recruitment is for {characters.Owner.Name}, and you're on {characters.Current.Name}."
                          + (recruitment.Live ? $" Opening one for {characters.Current.FirstName} closes it." : ""));

    /// <summary>Open one for the character they're on, from their listing; its draft closes the other.</summary>
    public void DrawOpenForCharacter(CharacterName current)
    {
        var source = this.DraftSource();
        this.DrawOpenFromListing(source, primary: true, $"Open one for {current.FirstName}…", width: -1);
        if (source.Kind == SyncSourceKind.None)
        {
            UiText.Wrapped(UiKit.Grey, source.Reason);
        }
    }

    /// <summary>With no recruitment open: that the last one closed, from here or not, and opening it again.</summary>
    public void DrawClosed(SessionSnapshot snapshot)
    {
        var message = snapshot.Close is { Busy: false, Failed: false } ? snapshot.Close.Message : null;
        var last = ReopenableRecruitment.Last(snapshot.Reopenable, DateTimeOffset.UtcNow);
        if (message == null && last == null)
        {
            return;
        }

        UiKit.Framed(
            () =>
            {
                if (message != null)
                {
                    UiKit.Icon(FontAwesomeIcon.Check, UiKit.Green);
                    ImGui.SameLine();
                    UiText.Wrapped(UiKit.Green, message);
                }
                else
                {
                    UiText.Wrapped(UiKit.Grey, $"\"{last!.Title}\" closed {UiText.Ago(last.ClosedAt)}.");
                }

                if (last != null)
                {
                    this.DrawReopenButton(last, snapshot);
                }
            },
            message != null ? UiKit.Green : null);
    }

    private void DrawReopenButton(ReopenableRecruitment last, SessionSnapshot snapshot)
    {
        using (ImRaii.Disabled(snapshot.Reopen.Busy || snapshot.Create.Busy))
        {
            if (ImGui.Button(snapshot.Reopen.Busy ? "Opening…" : "Open it again"))
            {
                session.ReopenRecruitment(last);
            }
        }

        UiKit.Tooltip($"Opens \"{last.Title}\" again, with the same link, slots and registrations.\nPossible until {last.ReopenableUntil.ToLocalTime():HH:mm}.");
        if (snapshot.Reopen is { Failed: true, Message: { } error })
        {
            UiText.Error(error);
        }
    }

    // ---- Syncing ---------------------------------------------------------------------------------------------------

    /// <summary>"Update pfsear.ch from the game". Manual only.</summary>
    public void DrawSyncButton(SessionSnapshot snapshot, string label, bool primary = false)
    {
        var source = gameSync.Source();
        var unavailable = source.Kind == SyncSourceKind.None ? source.Reason : null;
        using (ImRaii.Disabled(unavailable != null || snapshot.Sync.Busy))
        {
            var text = snapshot.Sync.Busy ? "Updating pfsear.ch…" : label;
            if (primary ? UiKit.ColoredButton(text, UiKit.PrimaryButton, width: -1) : ImGuiComponents.IconButtonWithText(FontAwesomeIcon.ExchangeAlt, text))
            {
                this.StartSync();
            }
        }

        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip(unavailable
                             ?? "Send the listing's seats and the party as they are in game; pfsear.ch reshapes the recruitment to match.\n"
                             + source.Reason + "\nAlso: /pfsearch sync");
        }
    }

    /// <summary>The same as a menu's item.</summary>
    public void DrawSyncMenuItem(SessionSnapshot snapshot, string label)
    {
        var source = gameSync.Source();
        using (ImRaii.Disabled(source.Kind == SyncSourceKind.None || snapshot.Sync.Busy))
        {
            if (ImGui.Selectable(label))
            {
                this.StartSync();
            }
        }

        UiKit.Tooltip(source.Reason);
    }

    private string? SyncError => DateTimeOffset.UtcNow - this.syncRefusedAt < SyncErrorShown ? this.syncRefusal : null;

    private void StartSync(IReadOnlyList<LostSlot>? agreed = null)
    {
        session.ResetSyncStatus();
        var start = gameSync.Start(agreed: agreed);
        this.syncRefusal = start.Refusal;
        this.syncRefusedAt = DateTimeOffset.UtcNow;
        if (start.Losses != null)
        {
            this.AskToSync(start.Losses);
        }
    }

    /// <summary>Asks, in the next window drawn, whether to update pfsear.ch though it takes these slots away.</summary>
    public void AskToSync(IReadOnlyList<LostSlot> losses)
    {
        this.syncLosses = losses;
        this.syncAsking = true;
    }

    /// <summary>What an update would take away, asked before it's sent. Drawn at the end of each window with an Update button.</summary>
    public void DrawSyncConfirmation()
    {
        const string popupId = "Update pfsear.ch?###tenebrisSync";
        if (this.syncAsking)
        {
            this.syncAsking = false;
            ImGui.OpenPopup(popupId);
        }

        var open = true;
        if (!ImGui.BeginPopupModal(popupId, ref open, ImGuiWindowFlags.AlwaysAutoResize))
        {
            return;
        }

        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + (420 * UiKit.Scale));
        ImGui.TextUnformatted("The recruitment would take over the seats of your listing:");
        foreach (var lost in this.syncLosses)
        {
            ImGui.TextWrapped("• " + lost.Describe());
            if (lost.Applicants.Count > 0)
            {
                UiText.Warning($"   {string.Join(", ", lost.Applicants.Select(a => a.Character.NameWithWorld))} asked for it, and would wait without a slot.");
            }
        }

        ImGui.PopTextWrapPos();
        ImGui.Spacing();
        if (tracker.Current is { NeedsApply: true, CriteriaWindowOpen: false } && !applier.IsBusy)
        {
            if (UiKit.ColoredButton("Apply to Party Finder instead", UiKit.PrimaryButton))
            {
                applier.Start();
                ImGui.CloseCurrentPopup();
            }

            UiKit.Tooltip("Keeps the recruitment as it is, and changes your listing to match.");
            ImGui.SameLine();
        }

        if (UiKit.ColoredButton("Update pfsear.ch", UiKit.DeclineButton))
        {
            ImGui.CloseCurrentPopup();
            this.StartSync(this.syncLosses);
        }

        ImGui.SameLine();
        if (ImGui.Button("Cancel"))
        {
            ImGui.CloseCurrentPopup();
        }

        ImGui.EndPopup();
    }

    public bool SyncFailed(SessionSnapshot snapshot) => this.SyncError != null || snapshot.Sync.Error != null;

    /// <summary>Why a sync can't run, and how the last one went.</summary>
    public void DrawSyncOutcome(SessionSnapshot snapshot)
    {
        var source = gameSync.Source();
        if (source.Kind == SyncSourceKind.None)
        {
            UiText.Wrapped(UiKit.Orange, source.Reason);
        }

        if (this.SyncStatus(snapshot) is { } status)
        {
            UiText.Wrapped(status.Color, status.Text);
        }

        if (this.SyncError == null && snapshot.Sync.Error != null)
        {
            foreach (var violation in snapshot.Sync.Violations)
            {
                UiText.Error($"  {violation.Path}: {violation.Message}");
            }
        }
    }

    /// <summary>How the last sync went: refused here, refused by pfsear.ch, or done (while they still match since).</summary>
    public (string Text, Vector4 Color)? SyncStatus(SessionSnapshot snapshot)
        => this.SyncError != null ? (this.SyncError, UiKit.Red)
            : snapshot.Sync.Error != null ? (snapshot.Sync.Error, UiKit.Red)
            : snapshot.Sync.Succeeded && tracker.Current is not ({ ListingMatches: false } or { PfSearchUpToDate: false }) ? ("pfsear.ch matches the game.", UiKit.Green)
            : null;

    /// <summary>
    /// For someone pfsear.ch has no slot for: "Is this Avis, held for M2 (VPR)?" with Yes (records them as who it's
    /// held for) and No, for each held slot their name fits; the other held slots in a picker, which asks first.
    /// </summary>
    private void DrawIdentities(StaleChange change, SessionSnapshot snapshot, bool compact)
    {
        using var id = ImRaii.PushId($"held-{change.Key}");
        var likely = change.LikelyIdentities.Where(i => !session.IsDismissed(i)).ToList();
        foreach (var identity in likely)
        {
            using var row = ImRaii.PushId(identity.Position);
            UiText.Warning($"Is this {identity.HeldFor}, held for {identity.Slot}?");
            using (ImRaii.Disabled(snapshot.Held.Busy))
            {
                if (UiKit.ColoredButton(snapshot.Held.Busy ? "Recording…" : "Yes, it's them", UiKit.AcceptButton, small: true))
                {
                    session.NameHeld(identity);
                }
            }

            UiKit.Tooltip($"Records on pfsear.ch that {identity.Slot} is held for {identity.NameWithWorld}.\n"
                          + "Update pfsear.ch from the game then seats them there.");
            ImGui.SameLine();
            if (ImGui.SmallButton("No"))
            {
                session.DismissIdentity(identity);
            }

            UiKit.Tooltip($"{identity.NameWithWorld} isn't {identity.HeldFor}: stop asking.");
        }

        var others = change.Identities.Where(i => likely.All(l => l.Key != i.Key)).ToList();
        if (others.Count > 0)
        {
            ImGui.SetNextItemWidth(220 * UiKit.Scale);
            using (ImRaii.Disabled(snapshot.Held.Busy))
            {
                using var combo = ImRaii.Combo("##held", likely.Count > 0 ? "Or held for someone else…" : "Held a slot for them?");
                if (combo.Success)
                {
                    foreach (var identity in others)
                    {
                        if (ImGui.Selectable($"{identity.Label ?? identity.Job}: {identity.HeldFor}##{identity.Position}"))
                        {
                            this.identityPicked = (identity, compact);
                        }
                    }
                }
            }

            UiKit.Tooltip("If you held one of these slots on pfsear.ch for them under another name, pick it: it asks first.");
        }

        if (this.identityPicked is { } picked && picked.Compact == compact && change.Identities.Any(i => i.Key == picked.Identity.Key))
        {
            this.identityAsked = picked;
            this.identityPicked = null;
            ImGui.OpenPopup("confirm-held");
        }

        using var popup = ImRaii.Popup("confirm-held");
        if (!popup.Success || this.identityAsked is not { } pending || pending.Compact != compact || change.Identities.All(i => i.Key != pending.Identity.Key))
        {
            return;
        }

        var asked = pending.Identity;

        ImGui.TextUnformatted($"Is {asked.NameWithWorld} who you held {asked.Slot} for, as {asked.HeldFor}?");
        ImGui.TextDisabled($"pfsear.ch then holds it for {asked.NameWithWorld}, and a sync seats them there.");
        using (ImRaii.Disabled(snapshot.Held.Busy))
        {
            if (UiKit.ColoredButton("Yes, record them", UiKit.PrimaryButton))
            {
                session.NameHeld(asked);
                ImGui.CloseCurrentPopup();
            }
        }

        ImGui.SameLine();
        if (ImGui.Button("Cancel"))
        {
            ImGui.CloseCurrentPopup();
        }
    }

    /// <summary>
    /// For someone on another job than their slot has: that job's icon with a question mark, after their name. Their
    /// slot keeps its job unless the leader says, in its popup, that they swapped.
    /// </summary>
    private void DrawJobSwap(Slot slot, ListingView? view, SessionSnapshot snapshot)
    {
        if (view?.Result.Slots.FirstOrDefault(d => d.Position == slot.Position) is not { } desired || JobSwap.Of(slot, desired) is not { } swap)
        {
            return;
        }

        using var id = ImRaii.PushId("swap");
        var busy = snapshot.Job.Busy || snapshot.Slots.Busy || snapshot.Sync.Busy;
        var label = busy ? "…" : "?";

        // Over the end of a long name rather than cut off.
        ImGui.SameLine();
        var missing = JobIconRenderer.ButtonWidth(label) - ImGui.GetContentRegionAvail().X;
        if (missing > 0)
        {
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() - missing);
        }

        using (ImRaii.Disabled(busy))
        {
            if (icons.Button(swap.NewJob, label))
            {
                ImGui.OpenPopup("choose");
            }
        }

        UiKit.Tooltip(busy ? "Updating pfsear.ch…" : $"On {swap.NewJob} now; {swap.Slot} keeps them as {swap.Job}.\nClick if they swapped.");
        using var popup = ImRaii.Popup("choose");
        if (!popup.Success)
        {
            return;
        }

        ImGui.TextUnformatted($"Which job is {swap.Name} playing?");
        using (ImRaii.PushColor(ImGuiCol.Button, UiKit.AcceptButton))
        {
            if (icons.Button(swap.Job, $"Keep {swap.Job}"))
            {
                ImGui.CloseCurrentPopup();
            }
        }

        UiKit.Tooltip($"They're on {swap.NewJob} for now only. Nothing changes.");
        ImGui.SameLine();
        if (icons.Button(swap.NewJob, $"Swap to {swap.NewJob}"))
        {
            this.RecordSwap(swap, slot);
            ImGui.CloseCurrentPopup();
        }

        UiKit.Tooltip(Effect(swap));
    }

    private static string Effect(JobSwap swap) => swap.Route switch
    {
        JobSwapRoute.Registration => $"Records them as {swap.NewJob} on pfsear.ch. {DesiredSlot.Sentence(swap.Slot)} then takes only {string.Join("/", swap.FlexJobs.Prepend(swap.NewJob))}.",
        JobSwapRoute.Occupant => $"Records them as {swap.NewJob} on pfsear.ch.",
        _ => $"Has them on {swap.NewJob} when you update pfsear.ch.",
    };

    /// <summary>A slot's member, their job a dropdown to change it when the leader can.</summary>
    private void DrawSlotMember(Slot slot, ListingView? view, SessionSnapshot snapshot, bool editable, string? job, string name, Vector4 color, float iconSize, string? suffix = null)
    {
        var desired = editable ? view?.Result.Slots.FirstOrDefault(d => d.Position == slot.Position) : null;
        if (desired == null || JobSwap.RouteOf(slot, desired) is not { } route)
        {
            this.DrawMember(job, name, color, iconSize, suffix);
            return;
        }

        var busy = snapshot.Job.Busy || snapshot.Slots.Busy || snapshot.Sync.Busy;
        var (picked, flexed) = this.PickJob(desired.MemberName!, job, route == JobSwapRoute.Pick ? null : desired.MemberFlexJobs, busy, code =>
        {
            var note = desired.MemberFlexJobs.Contains(code) ? "They can flex to it.\n" : desired.CurrentJob == code ? "They're on it now.\n" : "";
            return note + Effect(JobSwap.To(slot, desired, code)!);
        });
        if (picked != null)
        {
            this.RecordSwap(JobSwap.To(slot, desired, picked)!, slot);
        }
        else if (flexed != null)
        {
            this.RecordSwap(JobSwap.ToggleFlex(slot, desired, flexed)!, slot);
        }

        ImGui.SameLine();
        DrawName(name, color, suffix);
    }

    /// <summary>
    /// The job dropdown and its popup. Returns the job picked, when it's another, and the one to add to or remove from
    /// those they flex to (<paramref name="flex"/>, null when that can't be recorded), which keeps the popup open.
    /// </summary>
    private (string? Picked, string? Flexed) PickJob(string name, string? job, IReadOnlyList<string>? flex, bool busy, Func<string, string> hint)
    {
        using var id = ImRaii.PushId("pickJob");
        using (ImRaii.Disabled(busy))
        {
            if (icons.Dropdown(job, 18))
            {
                ImGui.OpenPopup("jobs");
            }
        }

        UiKit.Tooltip(busy ? "Updating pfsear.ch…" : $"{job ?? "On no job a slot takes"}. Click to change their job.");
        using var popup = ImRaii.Popup("jobs");
        if (!popup.Success)
        {
            return (null, null);
        }

        ImGui.TextUnformatted($"{name}'s job");
        var (picked, flexed) = icons.Choose(job, flex, code => busy ? "Updating pfsear.ch…" : code == job ? "Their job now." : hint(code), busy);
        if (picked == null)
        {
            return (null, flexed);
        }

        ImGui.CloseCurrentPopup();
        return (picked == job ? null : picked, null);
    }

    /// <summary>Those in the party without a slot, each with the job the next sync sends, to change: someone on a crafter needs one picked.</summary>
    public void DrawWithoutSlot(ListingView? view)
    {
        foreach (var member in view?.WithoutSlot ?? [])
        {
            using var id = ImRaii.PushId(member.NameWithWorld);
            var job = JobPicks.IsUsable(member.HoldsSeatAs) ? member.HoldsSeatAs : null;
            if (this.PickJob(member.Name, job, null, false, code => $"Has them on {code} when you update pfsear.ch.").Picked is { } picked)
            {
                gameSync.PickJob(member.Name, member.World, picked);
            }

            ImGui.SameLine();
            DrawName(member.Name, job == null ? UiKit.Orange : ImGuiColors.DalamudWhite, job == null ? "needs a job" : null);
        }
    }

    private void RecordSwap(JobSwap swap, Slot slot)
    {
        if (swap.Route == JobSwapRoute.Pick)
        {
            gameSync.PickJob(swap.Name, swap.World, swap.NewJob);
            return;
        }

        session.RecordJob(swap, swap.Route == JobSwapRoute.Registration ? slot.Accepted!.Id : null);
    }

    /// <summary>Why recording a job failed, unless what's behind the game is listed, which says it there.</summary>
    private void DrawSwapError(ListingView? view, SessionSnapshot snapshot)
    {
        if (view is not { PfSearchUpToDate: false } && snapshot.Job is { Failed: true, Message: { } error })
        {
            UiText.Error(error);
        }
    }

    /// <summary>"Record as SGE", which asks first: the accepted member's job becomes the one they sit on, and their slot takes it alone.</summary>
    private void DrawJobCorrection(JobCorrection correction, SessionSnapshot snapshot)
    {
        using var id = ImRaii.PushId($"job-{correction.RegistrationId}-{correction.Job}");
        using (ImRaii.Disabled(snapshot.Job.Busy))
        {
            if (ImGui.SmallButton(snapshot.Job.Busy ? "Recording…" : $"Record as {correction.Job}"))
            {
                ImGui.OpenPopup("confirm");
            }
        }

        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip($"A sync keeps an accepted member's slot as it is. This records {correction.Name} as {correction.Job} on pfsear.ch,\n"
                             + $"and {correction.Slot} then takes {correction.Job} alone. Asks first.");
        }

        using var popup = ImRaii.Popup("confirm");
        if (!popup.Success)
        {
            return;
        }

        ImGui.TextUnformatted($"Record {correction.Name} as {correction.Job} on pfsear.ch?");
        ImGui.TextDisabled($"{DesiredSlot.Sentence(correction.Slot)} takes {correction.SlotJobs} now; it'll take {correction.Job} alone,");
        ImGui.TextDisabled($"and open for {correction.Job} if they leave.");
        if (UiKit.ColoredButton($"Record as {correction.Job}", UiKit.PrimaryButton))
        {
            session.RecordJob(correction);
            ImGui.CloseCurrentPopup();
        }

        ImGui.SameLine();
        if (ImGui.Button("Cancel"))
        {
            ImGui.CloseCurrentPopup();
        }
    }

    // ---- Helpers ---------------------------------------------------------------------------------------------------

    public void DrawMember(string? job, string name, Vector4 color, float iconSize, string? suffix = null)
    {
        icons.DrawJob(job, iconSize);
        ImGui.SameLine();
        DrawName(name, color, suffix);
    }

    private static void DrawName(string name, Vector4 color, string? suffix)
    {
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(color, name);
        if (suffix != null)
        {
            ImGui.SameLine(0, 4 * UiKit.Scale);
            ImGui.TextDisabled(suffix);
        }
    }

    /// <summary>The rows of one window's list, which stay put while the pointer is over it.</summary>
    private sealed class PendingList
    {
        private readonly PendingRows rows = new();
        private bool pointedAt;

        public IReadOnlyList<PendingRow> Update(Recruitment recruitment) => this.rows.Update(recruitment, this.pointedAt, DateTimeOffset.UtcNow);

        /// <summary>Call right after the group the rows were drawn in: a menu opened from a row counts as being over them.</summary>
        public void Drawn()
            => this.pointedAt = ImGui.IsMouseHoveringRect(ImGui.GetItemRectMin(), ImGui.GetItemRectMax())
                                && ImGui.IsWindowHovered(ImGuiHoveredFlags.ChildWindows | ImGuiHoveredFlags.AllowWhenBlockedByPopup | ImGuiHoveredFlags.AllowWhenBlockedByActiveItem);
    }
}
