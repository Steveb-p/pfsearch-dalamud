using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Utility;
using Tenebris.Core.Drafting;
using Tenebris.Core.Jobs;
using Tenebris.Core.Model;
using Tenebris.Core.Reconciliation;
using Tenebris.Core.Ui;
using Tenebris.Game;
using Tenebris.Services;

namespace Tenebris.Windows;

/// <summary>
/// The pieces of the recruitment view shared by the main window and the companion beside the Party Finder: the slots
/// table, pending registrations, and the sync button. Framework (draw) thread.
/// </summary>
internal sealed class RecruitmentPanels(
    Configuration config,
    Action saveConfig,
    TenebrisSession session,
    ListingTracker tracker,
    GameSync gameSync,
    PartyFinderOpener opener,
    DraftFactory draftFactory,
    OpenRecruitmentWindow openRecruitmentWindow,
    JobIconRenderer icons)
{
    private readonly Dictionary<int, int> pickedSlots = [];
    private string? syncError;
    private string? openFromListingError;
    private string passwordInput = "";
    private int? banRequested;
    private Guid? closeRequestedFor;

    public JobIconRenderer Icons => icons;

    /// <summary>The tracker's view of this recruitment, or null (not logged in, or another recruitment).</summary>
    public ListingView? CurrentView(Recruitment recruitment)
        => tracker.Current is { } current && current.Recruitment.Id == recruitment.Id ? current : null;

    /// <summary>Slot, the jobs it takes (icons), and its state (who's in it, with their job's icon).</summary>
    /// <param name="snapshot">In full (the main window): positions can be changed, so their status shows.</param>
    public void DrawSlotsTable(Recruitment recruitment, bool compact, SessionSnapshot? snapshot = null)
    {
        var view = tracker.Current is { } current && current.Recruitment.Id == recruitment.Id ? current : null;
        var editPositions = !compact && snapshot != null && !recruitment.IsClosedAt(DateTimeOffset.UtcNow);
        if (editPositions && snapshot!.Labels.Message is { } labelsMessage)
        {
            UiText.Error(labelsMessage);
        }

        var iconSize = compact ? 18f : 22f;
        using var table = ImRaii.Table(compact ? "##slotsCompact" : "##slots", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.SizingStretchProp);
        if (!table.Success)
        {
            return;
        }

        ImGui.TableSetupColumn("#", ImGuiTableColumnFlags.WidthFixed, 18 * ImGuiHelpers.GlobalScale);
        ImGui.TableSetupColumn("Accepts");
        ImGui.TableSetupColumn("State");
        if (!compact)
        {
            ImGui.TableHeadersRow();
        }

        foreach (var slot in recruitment.Slots.OrderBy(s => s.Position))
        {
            using var rowId = ImRaii.PushId(slot.Position);
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(Reconciler.Label(slot.Position));
            ImGui.TableNextColumn();
            if (editPositions)
            {
                this.DrawPositionCombo(recruitment, slot, snapshot!.Labels.Busy);
                ImGui.SameLine();
            }
            else if (slot.Label != null)
            {
                ImGui.AlignTextToFramePadding();
                ImGui.TextColored(ImGuiColors.DalamudViolet, slot.Label);
                if (ImGui.IsItemHovered())
                {
                    ImGui.SetTooltip(Positions.IsPosition(slot.Label) ? $"Position {slot.Label}: {string.Join("/", Positions.JobsOf(slot.Label))}" : slot.Label);
                }

                ImGui.SameLine();
            }

            icons.DrawJobs(slot.AcceptedJobs, iconSize);
            ImGui.TableNextColumn();

            var desired = view?.Result.Slots.FirstOrDefault(d => d.Position == slot.Position);
            if (desired == null)
            {
                // No party to compare with (not logged in): what tenebris says.
                if (slot.Accepted is { } a)
                {
                    this.DrawMember(a.Job, a.Character.NameWithWorld, a.InParty ? ImGuiColors.HealerGreen : ImGuiColors.DalamudOrange, iconSize,
                        a.InParty ? "in the party" : "not joined yet");
                }
                else if (slot.Occupant is { } o)
                {
                    this.DrawMember(o.Job, o.NameWithWorld, ImGuiColors.DalamudWhite, iconSize);
                }
                else
                {
                    ImGui.TextDisabled("open");
                }

                continue;
            }

            // The game's party says who's here now; an accepted registration's or a held occupant's inParty says what tenebris knows (last sync).
            var inPartyOnTenebris = slot.Accepted?.InParty ?? slot.Occupant is not { Held: true, InParty: false };
            switch (desired.Kind)
            {
                case SlotKind.Seated when !desired.IsRosterMember && !desired.IsOccupant:
                    // Someone took a slot tenebris still shows open: tenebris doesn't know yet.
                    this.DrawMember(desired.MemberJob, compact ? $"{desired.MemberName} joined (sync)" : $"open on tenebris · {desired.MemberNameWithWorld} joined (sync)",
                        ImGuiColors.DalamudOrange, iconSize);
                    break;
                case SlotKind.Seated:
                    this.DrawMember(desired.MemberJob, desired.MemberNameWithWorld!, ImGuiColors.HealerGreen, iconSize,
                        inPartyOnTenebris ? (compact ? null : "in the party") : (compact ? "here, not synced" : "in the party now; tenebris says not joined yet (sync)"));
                    break;
                case SlotKind.Reserved:
                    this.DrawMember(desired.MemberJob, desired.Member!, ImGuiColors.DalamudOrange, iconSize,
                        slot.Accepted is { InParty: true } || slot.Occupant is { Held: true, InParty: true }
                            ? (compact ? "not here" : "not in the party now; tenebris says in the party (sync)")
                            : (compact ? "not joined yet" : "not joined yet (seat omitted until they join)"));
                    break;
                default:
                    if (desired.StaleOccupant != null)
                    {
                        ImGui.TextColored(ImGuiColors.DalamudOrange, $"open ({desired.StaleOccupant} left; sync)");
                    }
                    else
                    {
                        ImGui.TextDisabled("open");
                    }

                    break;
            }
        }
    }

    /// <summary>
    /// A slot's position on tenebris: none, or one of the eight. One another slot has moves here, leaving that one
    /// without. Each pick is a tenebris call (<c>POST /api/plugin/recruitment/labels</c>).
    /// </summary>
    private void DrawPositionCombo(Recruitment recruitment, Slot slot, bool busy)
    {
        ImGui.SetNextItemWidth(56 * ImGuiHelpers.GlobalScale);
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
                    if (ImGui.Selectable(holder != null ? $"{position} (from slot {Reconciler.Label(holder.Position)})" : position, slot.Label == position))
                    {
                        session.SetLabels(PositionEdit.Changes(recruitment, slot.Position, position));
                    }

                    if (ImGui.IsItemHovered())
                    {
                        ImGui.SetTooltip($"{string.Join("/", Positions.JobsOf(position))}" + (holder != null ? $"\nSlot {Reconciler.Label(holder.Position)} has it now and is left without one." : ""));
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

    /// <summary>Full pending registrations, waiting ones with a slot picker.</summary>
    public void DrawRegistrations(Recruitment recruitment, SessionSnapshot snapshot)
    {
        var closed = recruitment.IsClosedAt(DateTimeOffset.UtcNow);
        var pending = recruitment.Registrations.Where(r => r.IsPending).OrderBy(r => r.CreatedAt).ToList();
        var waiting = pending.Where(r => r.IsWaitingWithoutSlot).ToList();
        var withSlot = pending.Where(r => !r.IsWaitingWithoutSlot).ToList();
        if (snapshot.ActionError != null)
        {
            UiText.Error(snapshot.ActionError);
        }

        if (pending.Count == 0)
        {
            ImGui.TextDisabled("Nobody is waiting.");
            return;
        }

        if (withSlot.Count > 0)
        {
            this.DrawPendingTable("##pending", recruitment, withSlot, snapshot, closed);
        }

        if (waiting.Count > 0)
        {
            ImGui.Spacing();
            ImGui.TextUnformatted($"Waiting without a slot ({waiting.Count})");
            ImGui.TextDisabled("A sync removed the slot they asked for. Accept into an open slot that takes their job, or decline.");
            this.DrawPendingTable("##waiting", recruitment, waiting, snapshot, closed);
        }
    }

    /// <summary>
    /// Compact pending registrations for the companion: Accept/Decline for ones with a slot, and a way to the main
    /// window for the rest (registrations waiting without a slot, or more than fit).
    /// </summary>
    public void DrawPendingCompact(Recruitment recruitment, SessionSnapshot snapshot, Action openMainWindow)
    {
        const int MaxRows = 4;
        var closed = recruitment.IsClosedAt(DateTimeOffset.UtcNow);
        var pending = recruitment.Registrations.Where(r => r.IsPending).OrderBy(r => r.CreatedAt).ToList();
        ImGui.TextUnformatted($"Pending: {pending.Count}");
        if (pending.Count == 0)
        {
            return;
        }

        if (snapshot.ActionError != null)
        {
            UiText.Error(snapshot.ActionError);
        }

        foreach (var registration in pending.Where(r => !r.IsWaitingWithoutSlot).Take(MaxRows))
        {
            using var id = ImRaii.PushId(registration.Id);
            this.DrawMember(registration.Job, registration.Character.NameWithWorld, ImGuiColors.DalamudWhite, 18, $"slot {Reconciler.Label(registration.Position!.Value)}");
            ImGui.SameLine();
            this.DrawDecisionButtons(recruitment, registration, snapshot, closed);
        }

        var more = pending.Count - Math.Min(MaxRows, pending.Count(r => !r.IsWaitingWithoutSlot));
        if (more > 0 && ImGui.SmallButton($"{more} more in the Tenebris window"))
        {
            openMainWindow();
        }
    }

    /// <summary>
    /// The recruitment's password, with Copy. In full: also Generate, and a field to set or clear it (each a tenebris
    /// call, on click only).
    /// </summary>
    public void DrawPassword(Recruitment recruitment, SessionSnapshot snapshot, bool compact)
    {
        using var id = ImRaii.PushId("password");
        ImGui.AlignTextToFramePadding();
        if (recruitment.Password is { } current)
        {
            ImGui.TextUnformatted("Password:");
            ImGui.SameLine();
            ImGui.TextColored(ImGuiColors.DalamudViolet, current);
            ImGui.SameLine();
            if (ImGui.SmallButton("Copy"))
            {
                ImGui.SetClipboardText(current);
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip("Copy the password, to paste into Recruitment Criteria's password field.");
            }
        }
        else
        {
            ImGui.TextDisabled("No password.");
        }

        if (compact)
        {
            return;
        }

        var busy = snapshot.Password.Busy;
        ImGui.SameLine();
        using (ImRaii.Disabled(busy))
        {
            if (ImGui.SmallButton("Generate"))
            {
                session.GeneratePassword();
            }
        }

        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip("Have tenebris pick a new password (1000-9999). Accepted members see it on tenebris, and get it when called in.");
        }

        ImGui.SameLine();
        ImGui.SetNextItemWidth(60 * ImGuiHelpers.GlobalScale);
        ImGui.InputTextWithHint("##newPassword", "4271", ref this.passwordInput, 4, ImGuiInputTextFlags.CharsDecimal);
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("A password of your own: a number from 1000 to 9999.");
        }

        var valid = ListingPassword.ToNumber(this.passwordInput) != null;
        ImGui.SameLine();
        using (ImRaii.Disabled(busy || !valid))
        {
            if (ImGui.SmallButton("Set"))
            {
                session.SetPassword(this.passwordInput);
                this.passwordInput = "";
            }
        }

        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip(valid ? "Make this the recruitment's password on tenebris." : ListingPassword.RangeMessage);
        }

        if (this.passwordInput.Length == 4 && !valid)
        {
            // Refused here in tenebris's own words, rather than sending it to get a 422.
            UiText.Error(ListingPassword.RangeMessage);
        }

        if (recruitment.Password != null)
        {
            ImGui.SameLine();
            using (ImRaii.Disabled(busy))
            {
                if (ImGui.SmallButton("Clear"))
                {
                    session.SetPassword(null);
                }
            }

            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            {
                ImGui.SetTooltip("Remove the password on tenebris. A private listing keeps whatever password it has in game.");
            }
        }

        if (busy)
        {
            ImGui.TextDisabled("Saving…");
        }
        else if (snapshot.Password.Message is { } message)
        {
            if (snapshot.Password.Failed)
            {
                UiText.Error(message);
            }
            else
            {
                ImGui.TextDisabled(message);
            }
        }
    }

    /// <summary>
    /// Whether tenebris is up to date with the party in game, apart from the listing: "up to date", or what a sync
    /// would change, with the sync button (in full; the companion has its own below).
    /// </summary>
    public void DrawFreshness(ListingView? view, SessionSnapshot snapshot, bool compact)
    {
        if (view?.Freshness is not { } freshness)
        {
            return;
        }

        if (freshness.UpToDate)
        {
            ImGui.TextColored(ImGuiColors.HealerGreen, "tenebris: up to date with the party.");
            return;
        }

        var count = freshness.Changes.Count;
        ImGui.TextColored(ImGuiColors.DalamudOrange, $"tenebris is out of date ({count} change{(count == 1 ? "" : "s")}):");
        var shown = compact ? freshness.Changes.Take(3).ToList() : freshness.Changes.ToList();
        foreach (var change in shown)
        {
            UiText.Wrapped(ImGuiColors.DalamudOrange, "• " + change.Description);
            if (change.Correction is { } correction)
            {
                this.DrawJobCorrection(correction, snapshot);
            }
        }

        if (snapshot.Job is { Failed: true, Message: { } jobError })
        {
            UiText.Error(jobError);
        }

        if (count > shown.Count)
        {
            ImGui.TextDisabled($"and {count - shown.Count} more in the Tenebris window");
        }

        if (!compact)
        {
            using var id = ImRaii.PushId("freshness");
            this.DrawSync(snapshot, compact: false);
        }
    }

    /// <summary>For the companion: one line on the listing (matches, or how much differs), details on hover.</summary>
    public void DrawListingStatusCompact(ListingView? view)
    {
        if (view == null)
        {
            return;
        }

        if (view.IsOwner && !view.ListingActive)
        {
            ImGui.TextDisabled("Listing: none up.");
        }
        else if (view.Comparison is not { Compared: true } && view.PrivacyChange == null)
        {
            ImGui.TextDisabled("Listing: not compared.");
            if (ImGui.IsItemHovered() && view.Comparison?.Problem is { } problem)
            {
                ImGui.SetTooltip(problem);
            }
        }
        else if (view.ListingMatches)
        {
            ImGui.TextColored(ImGuiColors.HealerGreen, "Listing: matches.");
        }
        else
        {
            ImGui.TextColored(ImGuiColors.DalamudOrange,
                view.IsOwner ? $"Listing: {view.Changes.Count} to change." : $"Listing: {view.Changes.Count} to ask the party leader.");
            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(string.Join("\n", view.Changes.Select(c => c.Description)));
            }
        }
    }

    /// <summary>
    /// With no recruitment open: "Open from my listing" (a draft from the game to check in the preview, whose own
    /// button is the only thing that sends anything) and the website's form, prefilled from the game when it can be.
    /// </summary>
    public void DrawOpenRecruitment(bool compact)
    {
        var source = draftFactory.Source();
        if (compact)
        {
            this.DrawOpenFromListing(source);
            ImGui.SameLine();
            this.DrawOpenOnWebsite(source, "Open on the website");
            if (source.Kind == SyncSourceKind.None)
            {
                UiText.Wrapped(ImGuiColors.DalamudGrey, source.Reason);
            }
        }
        else
        {
            this.DrawOpenOnWebsite(source, "Open a recruitment on tenebris");
            ImGui.SameLine();
            this.DrawOpenFromListing(source);
        }

        if (this.openFromListingError != null)
        {
            UiText.Error(this.openFromListingError);
        }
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
            if (ImGui.Button(busy ? "Opening the Party Finder…" : PartyFinderShortcut.Label(kind)))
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

    /// <summary>"Refresh", the background checks toggle, and when tenebris was last checked (and, checking in the background, next).</summary>
    public void DrawChecking(SessionSnapshot snapshot, bool compact)
    {
        if (ImGui.SmallButton("Refresh"))
        {
            session.RefreshNow();
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("Check tenebris now.");
        }

        ImGui.SameLine();
        this.DrawBackgroundChecksToggle(compact ? "Keep checking" : "Keep checking in the background");
        var checkedAt = snapshot.LastPollAt is { } at ? $"checked {UiText.Ago(at)}" : "not checked yet";
        var next = snapshot.NextPollAt is { } n && n > DateTimeOffset.UtcNow ? $", next in {(int)(n - DateTimeOffset.UtcNow).TotalSeconds} s" : "";
        if (!compact)
        {
            ImGui.SameLine();
        }

        ImGui.TextDisabled(checkedAt + next);
    }

    /// <summary>The <see cref="Configuration.BackgroundChecks"/> checkbox, saved and applied on change.</summary>
    public void DrawBackgroundChecksToggle(string label)
    {
        var background = config.BackgroundChecks;
        if (ImGui.Checkbox(label, ref background))
        {
            config.BackgroundChecks = background;
            saveConfig();
            session.OnBackgroundChecksChanged();
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip($"On: check tenebris every {config.GetPollIntervalSeconds()} s while the game runs. New registrations notify you,\n"
                             + "and each check keeps your recruitment open (it counts as a sign of life).\n"
                             + "Off: check only when a Tenebris window opens, when you press Refresh, and after your own actions here.");
        }
    }

    /// <summary>Where to create a plugin token, while there's none or tenebris turned it down.</summary>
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
        ImGui.TextUnformatted(missing ? "No token yet?" : "Token not accepted?");
        ImGui.SameLine();
        if (ImGui.SmallButton("Create one on tenebris"))
        {
            Util.OpenLink(url);
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("Opens Settings → Plugin tokens on tenebris (sign in there first):\n" + url
                             + "\nCreate a token and paste it into Plugin token under Settings here. It's shown only once.");
        }
    }

    /// <summary>"Close recruitment…", which asks first.</summary>
    public void DrawClose(Recruitment recruitment, SessionSnapshot snapshot)
    {
        var busy = snapshot.Close.Busy;
        if (this.closeRequestedFor != recruitment.Id)
        {
            using (ImRaii.Disabled(busy))
            {
                if (ImGui.SmallButton(busy ? "Closing…" : "Close recruitment…"))
                {
                    this.closeRequestedFor = recruitment.Id;
                    session.ResetCloseStatus();
                }
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(config.CloseWhenPartyFull
                    ? "Close it on tenebris: nobody can register for it any more. You can open a new one any time.\nIt also closes by itself once your party is full (Settings)."
                    : "Close it on tenebris: nobody can register for it any more. You can open a new one any time.");
            }
        }
        else
        {
            UiText.Warning($"Close \"{recruitment.Title}\" on tenebris? Nobody can register for it any more; you can open a new one later.");
            if (ImGui.SmallButton("Close it"))
            {
                session.CloseRecruitment(automatic: false);
                this.closeRequestedFor = null;
            }

            ImGui.SameLine();
            if (ImGui.SmallButton("Cancel"))
            {
                this.closeRequestedFor = null;
            }
        }

        if (!busy && snapshot.Close is { Failed: true, Message: { } error })
        {
            UiText.Error(error);
        }
    }

    /// <summary>With no recruitment open: that the last one was closed from here (by hand, or once the party filled up).</summary>
    public static void DrawClosed(SessionSnapshot snapshot)
    {
        if (snapshot.Close is { Busy: false, Failed: false, Message: { } message })
        {
            UiText.Wrapped(ImGuiColors.HealerGreen, message);
        }
    }

    /// <summary>"Update tenebris from the game", with the source it'll use and how old that is. Manual only.</summary>
    public void DrawSync(SessionSnapshot snapshot, bool compact)
    {
        var source = gameSync.Source();
        var unavailable = source.Kind == SyncSourceKind.None ? source.Reason : null;
        using (ImRaii.Disabled(unavailable != null || snapshot.Sync.Busy))
        {
            if (ImGui.Button(snapshot.Sync.Busy ? "Updating tenebris…" : compact ? "Update tenebris" : "Update tenebris from the game"))
            {
                session.ResetSyncStatus();
                this.syncError = gameSync.Start(fromCommand: false);
            }
        }

        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip(unavailable
                             ?? "Send the listing's seats and the party as they are in game; tenebris reshapes the recruitment to match.\n"
                             + source.Reason + "\nAlso: /tenebris sync");
        }

        if (unavailable != null)
        {
            UiText.Wrapped(ImGuiColors.DalamudOrange, unavailable);
        }
        else if (source.Kind != SyncSourceKind.OwnListing)
        {
            if (!compact)
            {
                ImGui.SameLine();
            }

            ImGui.TextDisabled(source.Reason);
        }

        if (this.syncError != null)
        {
            UiText.Error(this.syncError);
        }
        else if (snapshot.Sync.Error != null)
        {
            UiText.Error(snapshot.Sync.Error);
            foreach (var violation in snapshot.Sync.Violations)
            {
                UiText.Error($"  {violation.Path}: {violation.Message}");
            }
        }
        else if (snapshot.Sync.Succeeded)
        {
            ImGui.TextColored(ImGuiColors.HealerGreen, "tenebris matches the game.");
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
            ImGui.SetTooltip($"A sync keeps an accepted member's slot as it is. This records {correction.Name} as {correction.Job} on tenebris,\n"
                             + $"and {correction.Slot} then takes {correction.Job} alone. Asks first.");
        }

        using var popup = ImRaii.Popup("confirm");
        if (!popup.Success)
        {
            return;
        }

        ImGui.TextUnformatted($"Record {correction.Name} as {correction.Job} on tenebris?");
        ImGui.TextDisabled($"{char.ToUpperInvariant(correction.Slot[0])}{correction.Slot[1..]} takes {correction.SlotJobs} now; it'll take {correction.Job} alone,");
        ImGui.TextDisabled($"and open for {correction.Job} if they leave.");
        if (ImGui.Button($"Record as {correction.Job}"))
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

    /// <summary>"Open from my listing": reads the listing and the party (locally, nothing is sent) and opens the preview.</summary>
    private void DrawOpenFromListing(SyncSource source)
    {
        var available = source.Kind != SyncSourceKind.None;
        using (ImRaii.Disabled(!available))
        {
            if (ImGui.Button("Open from my listing"))
            {
                if (draftFactory.Build(out var error) is { } draft)
                {
                    this.openFromListingError = null;
                    openRecruitmentWindow.Show(draft);
                }
                else
                {
                    this.openFromListingError = error;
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

    private void DrawOpenOnWebsite(SyncSource source, string label)
    {
        if (ImGui.Button(label))
        {
            // Prefilled from the game when a draft can be made; the plain form otherwise.
            var draft = source.Kind != SyncSourceKind.None ? draftFactory.Build(out _) : null;
            Util.OpenLink(draft is { Blockers.Count: 0 }
                ? PrefillLink.Build(config.GetWebsiteUrl(), draft.ToPrefill())
                : WebsiteLinks.NewRecruitment(config.GetWebsiteUrl()));
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(source.Kind != SyncSourceKind.None
                ? "Opens the form on the website, filled in from the game: " + source.Reason
                : "Opens the form on the website. (Filled in from the game when your party's listing is readable: " + source.Reason + ")");
        }
    }

    private void DrawMember(string? job, string name, Vector4 color, float iconSize, string? suffix = null)
    {
        icons.DrawJob(job, iconSize);
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(color, name);
        if (suffix != null)
        {
            ImGui.SameLine();
            ImGui.TextDisabled(suffix);
        }
    }

    private void DrawPendingTable(string id, Recruitment recruitment, IReadOnlyList<Registration> registrations, SessionSnapshot snapshot, bool closed)
    {
        using var table = ImRaii.Table(id, 4, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp);
        if (!table.Success)
        {
            return;
        }

        ImGui.TableSetupColumn("Character");
        ImGui.TableSetupColumn("Slot / job", ImGuiTableColumnFlags.WidthFixed, 90 * ImGuiHelpers.GlobalScale);
        ImGui.TableSetupColumn("Asked", ImGuiTableColumnFlags.WidthFixed, 90 * ImGuiHelpers.GlobalScale);
        ImGui.TableSetupColumn("##actions", ImGuiTableColumnFlags.WidthFixed, 200 * ImGuiHelpers.GlobalScale);

        foreach (var registration in registrations)
        {
            using var rowId = ImRaii.PushId(registration.Id);
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(registration.Character.NameWithWorld);

            ImGui.TableNextColumn();
            ImGui.TextUnformatted(registration.Position is { } position ? Reconciler.Label(position) : "none");
            ImGui.SameLine();
            icons.DrawJob(registration.Job);
            ImGui.TableNextColumn();
            ImGui.TextDisabled(UiText.Ago(registration.CreatedAt));
            ImGui.TableNextColumn();
            this.DrawDecisionButtons(recruitment, registration, snapshot, closed);
        }
    }

    private void DrawDecisionButtons(Recruitment recruitment, Registration registration, SessionSnapshot snapshot, bool closed)
    {
        var busy = snapshot.BusyRegistrations.Contains(registration.Id);
        if (registration.IsWaitingWithoutSlot)
        {
            this.DrawAcceptIntoSlot(recruitment, registration, busy || closed);
        }
        else
        {
            var slotTaken = recruitment.Slots.FirstOrDefault(s => s.Position == registration.Position)?.IsTaken == true;
            using (ImRaii.Disabled(busy || closed || slotTaken))
            {
                if (ImGui.SmallButton("Accept"))
                {
                    session.Accept(registration);
                }
            }

            if (slotTaken && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            {
                ImGui.SetTooltip("That slot is taken.");
            }
        }

        ImGui.SameLine();
        this.DrawDecline(recruitment, registration, busy || closed);
    }

    /// <summary>
    /// Decline, with a menu to also keep them from asking again: 30 min, 2 h, or a ban for this recruitment (confirmed
    /// first). The leader's own registration only gets a plain decline: tenebris refuses to block it.
    /// </summary>
    private void DrawDecline(Recruitment recruitment, Registration registration, bool disabled)
    {
        var own = recruitment.IsLeadersOwn(registration);
        using (ImRaii.Disabled(disabled))
        {
            if (ImGui.SmallButton("Decline"))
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

        if (!own && ImGui.IsItemHovered())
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
        ImGui.TextDisabled("They can't register in it again or post in its public chat. You can lift the ban on tenebris.");
        ImGui.Spacing();
        if (ImGui.Button("Decline and ban"))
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
            ImGui.TextDisabled("no open slot takes " + registration.Job);
            return;
        }

        if (!this.pickedSlots.TryGetValue(registration.Id, out var picked) || candidates.All(s => s.Position != picked))
        {
            picked = candidates[0].Position;
        }

        ImGui.SetNextItemWidth(90 * ImGuiHelpers.GlobalScale);
        using (var combo = ImRaii.Combo("##slot", $"slot {Reconciler.Label(picked)}"))
        {
            if (combo.Success)
            {
                foreach (var slot in candidates)
                {
                    if (ImGui.Selectable($"slot {Reconciler.Label(slot.Position)}: {PartyFinderSlotMask.DescribeCodes(slot.AcceptedJobs)}", slot.Position == picked))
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
            if (ImGui.SmallButton("Accept"))
            {
                session.Accept(registration, picked);
            }
        }
    }
}

/// <summary>Small text helpers shared by the windows.</summary>
internal static class UiText
{
    public static void Error(string message) => Wrapped(ImGuiColors.DalamudRed, message);

    /// <summary>A small button that opens a tenebris page in the browser, with the URL as its tooltip.</summary>
    public static void OpenInBrowserButton(string url)
    {
        if (ImGui.SmallButton("Open in browser"))
        {
            Util.OpenLink(url);
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("Opens this recruitment on the tenebris website:\n" + url);
        }
    }

    public static void Warning(string message) => Wrapped(ImGuiColors.DalamudYellow, message);

    public static void Wrapped(Vector4 color, string message)
    {
        using (ImRaii.PushColor(ImGuiCol.Text, color))
        {
            ImGui.TextWrapped(message);
        }
    }

    public static string Ago(DateTimeOffset at)
    {
        var ago = DateTimeOffset.UtcNow - at;
        if (ago < TimeSpan.FromMinutes(1))
        {
            return $"{Math.Max(0, (int)ago.TotalSeconds)} s ago";
        }

        if (ago < TimeSpan.FromHours(1))
        {
            return $"{(int)ago.TotalMinutes} min ago";
        }

        return ago < TimeSpan.FromDays(1) ? $"{(int)ago.TotalHours} h ago" : at.ToLocalTime().ToString("d MMM HH:mm");
    }
}
