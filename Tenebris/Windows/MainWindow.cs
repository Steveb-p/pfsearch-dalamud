using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin.Services;
using Dalamud.Utility;
using Tenebris.Core.Drafting;
using Tenebris.Core.Jobs;
using Tenebris.Core.Model;
using Tenebris.Core.Reconciliation;
using Tenebris.Game;
using Tenebris.Services;

namespace Tenebris.Windows;

internal sealed class MainWindow : Window, IDisposable
{
    private readonly Configuration config;
    private readonly Action saveConfig;
    private readonly TenebrisSession session;
    private readonly ListingTracker tracker;
    private readonly PartyFinderApplier applier;
    private readonly PfCallbackLogger callbackLogger;
    private readonly IGameGui gameGui;
    private readonly ICondition condition;
    private readonly PartySnapshotProvider partyProvider;
    private readonly ListingReader listingReader;
    private readonly OpenRecruitmentWindow openRecruitmentWindow;
    private string? openFromListingError;
    private string? syncError;
    private readonly GameSync gameSync;
    private readonly ListingCapture listingCapture;
    private readonly Dictionary<int, int> pickedSlots = [];

    public MainWindow(
        Configuration config,
        Action saveConfig,
        TenebrisSession session,
        ListingTracker tracker,
        PartyFinderApplier applier,
        PfCallbackLogger callbackLogger,
        IGameGui gameGui,
        ICondition condition,
        PartySnapshotProvider partyProvider,
        ListingReader listingReader,
        OpenRecruitmentWindow openRecruitmentWindow,
        GameSync gameSync,
        ListingCapture listingCapture)
        : base("Tenebris###TenebrisMain")
    {
        this.config = config;
        this.saveConfig = saveConfig;
        this.session = session;
        this.tracker = tracker;
        this.applier = applier;
        this.callbackLogger = callbackLogger;
        this.gameGui = gameGui;
        this.condition = condition;
        this.partyProvider = partyProvider;
        this.listingReader = listingReader;
        this.openRecruitmentWindow = openRecruitmentWindow;
        this.gameSync = gameSync;
        this.listingCapture = listingCapture;

        this.SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(520, 420),
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
        };
    }

    public void Dispose()
    {
    }

    public override void Draw()
    {
        var snapshot = this.session.GetSnapshot();

        this.DrawSettings(snapshot);
        var recruitment = this.DrawRecruitmentHeader(snapshot);
        if (recruitment != null)
        {
            this.DrawComposition(recruitment);
            this.DrawRegistrations(recruitment, snapshot);
            this.DrawPartyFinder(recruitment);
        }

        this.DrawDebug();
    }

    // ---- Settings --------------------------------------------------------------------------------------------------

    private void DrawSettings(SessionSnapshot snapshot)
    {
        var configured = this.config.GetConnection().IsComplete;
        if (!ImGui.CollapsingHeader("Settings", configured ? ImGuiTreeNodeFlags.None : ImGuiTreeNodeFlags.DefaultOpen))
        {
            return;
        }

        using var indent = ImRaii.PushIndent();

        var url = this.config.BaseUrl;
        ImGui.SetNextItemWidth(320 * ImGuiHelpers.GlobalScale);
        if (ImGui.InputText("tenebris URL", ref url, 256))
        {
            this.config.BaseUrl = url;
        }

        if (ImGui.IsItemDeactivatedAfterEdit())
        {
            this.SettingsChanged();
        }

        var token = this.config.Token;
        ImGui.SetNextItemWidth(320 * ImGuiHelpers.GlobalScale);
        if (ImGui.InputText("Plugin token", ref token, 512, ImGuiInputTextFlags.Password))
        {
            this.config.Token = token;
        }

        if (ImGui.IsItemDeactivatedAfterEdit())
        {
            this.SettingsChanged();
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("Create one in tenebris under Settings → Plugin tokens. It's shown only once.");
        }

        var interval = this.config.GetPollIntervalSeconds();
        ImGui.SetNextItemWidth(200 * ImGuiHelpers.GlobalScale);
        if (ImGui.SliderInt("Poll every (seconds)", ref interval, Configuration.MinimumPollIntervalSeconds, 300))
        {
            this.config.PollIntervalSeconds = Math.Max(Configuration.MinimumPollIntervalSeconds, interval);
        }

        if (ImGui.IsItemDeactivatedAfterEdit())
        {
            this.SettingsChanged();
        }

        if (this.config.GetConnection().IsInsecure)
        {
            Warning("That URL is plain http: your token would be sent unencrypted.");
        }

        using (ImRaii.Disabled(!configured || snapshot.MeBusy))
        {
            if (ImGui.Button("Test connection"))
            {
                this.session.TestConnection();
            }
        }

        ImGui.SameLine();
        if (snapshot.MeBusy)
        {
            ImGui.TextDisabled("Checking…");
        }
        else if (snapshot.MeError != null)
        {
            Error(snapshot.MeError);
        }
        else if (snapshot.Me != null)
        {
            ImGui.TextColored(ImGuiColors.HealerGreen, $"Connected as {snapshot.Me.User.DisplayName}");
            if (snapshot.Me.Characters.Count > 0)
            {
                ImGui.TextDisabled("Characters: " + string.Join(", ", snapshot.Me.Characters.Select(c => c.NameWithWorld)));
            }
        }

        var toast = this.config.NotifyToast;
        if (ImGui.Checkbox("Toast notifications", ref toast))
        {
            this.config.NotifyToast = toast;
            this.saveConfig();
        }

        ImGui.SameLine();
        var chat = this.config.NotifyChat;
        if (ImGui.Checkbox("Chat log notifications", ref chat))
        {
            this.config.NotifyChat = chat;
            this.saveConfig();
        }

        ImGui.Spacing();
    }

    private void SettingsChanged()
    {
        this.saveConfig();
        this.session.OnSettingsChanged();
    }

    // ---- Recruitment ---------------------------------------------------------------------------------------------

    /// <returns>The open recruitment, or null when there's none to show.</returns>
    private Recruitment? DrawRecruitmentHeader(SessionSnapshot snapshot)
    {
        if (!ImGui.CollapsingHeader("Recruitment", ImGuiTreeNodeFlags.DefaultOpen))
        {
            return snapshot.State == RecruitmentState.Open ? snapshot.Recruitment : null;
        }

        using var indent = ImRaii.PushIndent();
        var connection = this.config.GetConnection();
        if (!connection.IsComplete)
        {
            ImGui.TextDisabled("Set the tenebris URL and your plugin token under Settings first.");
            return null;
        }

        if (ImGui.SmallButton("Refresh now"))
        {
            this.session.RefreshNow();
        }

        ImGui.SameLine();
        var polled = snapshot.LastPollAt is { } at ? $"checked {FormatAgo(at)}" : "not checked yet";
        var next = snapshot.NextPollAt is { } n && n > DateTimeOffset.UtcNow ? $", next in {(int)(n - DateTimeOffset.UtcNow).TotalSeconds} s" : "";
        ImGui.TextDisabled(polled + next);
        if (snapshot.Error != null)
        {
            Error(snapshot.Error);
        }

        switch (snapshot.State)
        {
            case RecruitmentState.Unknown:
                ImGui.TextDisabled(snapshot.Error == null ? "Checking tenebris…" : "Couldn't check tenebris yet.");
                return null;

            case RecruitmentState.NoneOpen:
                var openUrl = connection.BaseUrl.TrimEnd('/') + "/recruitments/new";
                ImGui.TextUnformatted("You have no open recruitment.");
                ImGui.TextDisabled($"Open one on tenebris once your Party Finder listing is up: {openUrl}");
                if (ImGui.Button("Open a recruitment on tenebris"))
                {
                    Util.OpenLink(openUrl);
                }

                ImGui.SameLine();
                this.DrawOpenFromListing();
                return null;
        }

        var recruitment = snapshot.Recruitment!;
        var now = DateTimeOffset.UtcNow;
        ImGui.TextUnformatted(recruitment.Title);
        if (recruitment.Full)
        {
            ImGui.SameLine();
            ImGui.TextColored(ImGuiColors.HealerGreen, "[Full]");
        }

        if (recruitment.IsClosedAt(now))
        {
            ImGui.SameLine();
            ImGui.TextColored(ImGuiColors.DalamudRed, "[Closed]");
        }

        if (recruitment.Duty != null)
        {
            ImGui.TextDisabled(recruitment.Duty.Name);
        }

        if (recruitment.EarliestStart is { } earliest)
        {
            ImGui.TextUnformatted($"Won't start before {earliest.ToLocalTime():dddd d MMMM HH:mm}");
        }

        if (!string.IsNullOrWhiteSpace(recruitment.Notes))
        {
            using (ImRaii.PushColor(ImGuiCol.Text, ImGuiColors.DalamudGrey))
            {
                ImGui.TextWrapped(recruitment.Notes);
            }
        }

        ImGui.TextUnformatted($"Led by {recruitment.Leader.User.DisplayName} ({recruitment.Leader.Character.NameWithWorld})");
        if (recruitment.IsCoLeader)
        {
            ImGui.SameLine();
            ImGui.TextColored(ImGuiColors.DalamudViolet, "· You co-lead this");
        }

        if (recruitment.CoLeaders.Count > 0)
        {
            ImGui.TextDisabled("Co-leaders: " + string.Join(", ", recruitment.CoLeaders.Select(u => u.DisplayName)));
        }

        ImGui.TextDisabled($"Opened {recruitment.OpenedAt.ToLocalTime():ddd HH:mm} · closes by itself {recruitment.ClosesAt.ToLocalTime():ddd d MMM HH:mm}"
                           + $" · revision {recruitment.Revision}");
        this.DrawSync(snapshot);
        return recruitment;
    }

    /// <summary>"Update tenebris from the game": tenebris reshapes the recruitment to the listing as it is. Manual only.</summary>
    private void DrawSync(SessionSnapshot snapshot)
    {
        var source = this.gameSync.Source();
        var unavailable = source.Kind == SyncSourceKind.None ? source.Reason : null;
        using (ImRaii.Disabled(unavailable != null || snapshot.Sync.Busy))
        {
            if (ImGui.Button(snapshot.Sync.Busy ? "Updating tenebris…" : "Update tenebris from the game"))
            {
                this.session.ResetSyncStatus();
                this.syncError = this.gameSync.Start(fromCommand: false);
            }
        }

        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip(unavailable
                             ?? "Send the listing's seats and the party as they are in game; tenebris reshapes the recruitment to match.\n"
                             + source.Reason + "\nAlso: /tenebris sync");
        }

        if (this.gameSync.CapturedForCurrentLeader() is { } captured)
        {
            ImGui.SameLine();
            var age = MemberSyncBuilder.FormatAge(captured.Age(DateTimeOffset.UtcNow));
            if (captured.IsFresh(DateTimeOffset.UtcNow))
            {
                ImGui.TextDisabled($"party's listing seen {age} ago");
            }
            else
            {
                ImGui.TextColored(ImGuiColors.DalamudOrange, $"party's listing seen {age} ago: open the Party Finder to see it again");
            }
        }
        else if (unavailable != null)
        {
            ImGui.SameLine();
            ImGui.TextDisabled(unavailable);
        }

        if (this.syncError != null)
        {
            Error(this.syncError);
        }
        else if (snapshot.Sync.Error != null)
        {
            Error(snapshot.Sync.Error);
            foreach (var violation in snapshot.Sync.Violations)
            {
                Error($"  {violation.Path}: {violation.Message}");
            }
        }
        else if (snapshot.Sync.Succeeded)
        {
            ImGui.SameLine();
            ImGui.TextColored(ImGuiColors.HealerGreen, "tenebris matches the game.");
        }
    }

    /// <summary>
    /// "Open from my listing": reads the live listing and the party (locally, nothing is sent) and opens the preview.
    /// Only the preview's own button sends anything.
    /// </summary>
    private void DrawOpenFromListing()
    {
        var listingUp = GameUi.IsRecruiting();
        using (ImRaii.Disabled(!listingUp))
        {
            if (ImGui.Button("Open from my listing"))
            {
                this.openFromListingError = this.DraftFromListing();
            }
        }

        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip(listingUp
                ? "Draft a recruitment from the Party Finder listing you have up. You'll check it before anything is sent."
                : "Put your Party Finder listing up first.");
        }

        if (this.openFromListingError != null)
        {
            Error(this.openFromListingError);
        }
    }

    /// <returns>Why no draft could be made, or null when the preview opened.</returns>
    private string? DraftFromListing()
    {
        var party = this.partyProvider.Capture();
        var self = party.Members.FirstOrDefault(m => m.IsLocalPlayer);
        if (!party.IsLoggedIn || self == null)
        {
            return "Log in to a character first.";
        }

        if (!party.IsLocalPlayerLeader)
        {
            return "Only the party leader can open a recruitment from the listing.";
        }

        if (this.listingReader.Read(out var error) is not { } read)
        {
            return error;
        }

        var draft = RecruitmentDraftBuilder.Build(read.Listing, party.ToSeatedMembers(), read.Duty);
        this.openRecruitmentWindow.Show(read, draft);
        return null;
    }

    private void DrawComposition(Recruitment recruitment)
    {
        using var indent = ImRaii.PushIndent();
        var view = this.tracker.Current is { } current && current.Recruitment.Id == recruitment.Id ? current : null;
        using var table = ImRaii.Table("##composition", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.SizingStretchProp);
        if (!table.Success)
        {
            return;
        }

        ImGui.TableSetupColumn("Slot", ImGuiTableColumnFlags.WidthFixed, 40 * ImGuiHelpers.GlobalScale);
        ImGui.TableSetupColumn("Accepts");
        ImGui.TableSetupColumn("State");
        ImGui.TableHeadersRow();

        foreach (var slot in recruitment.Slots.OrderBy(s => s.Position))
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(Reconciler.Label(slot.Position));
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(PartyFinderSlotMask.DescribeCodes(slot.AcceptedJobs));
            ImGui.TableNextColumn();

            var desired = view?.Result.Slots.FirstOrDefault(d => d.Position == slot.Position);
            if (desired == null)
            {
                ImGui.TextUnformatted(slot.Accepted is { } a ? $"{a.Character.NameWithWorld} ({a.Job})" : "open");
                continue;
            }

            var color = desired.Kind switch
            {
                SlotKind.Seated => ImGuiColors.HealerGreen,
                SlotKind.Reserved => ImGuiColors.DalamudOrange,
                _ => ImGuiColors.DalamudWhite,
            };
            ImGui.TextColored(color, desired.Describe());
        }
    }

    private void DrawRegistrations(Recruitment recruitment, SessionSnapshot snapshot)
    {
        var closed = recruitment.IsClosedAt(DateTimeOffset.UtcNow);
        var pending = recruitment.Registrations.Where(r => r.IsPending).OrderBy(r => r.CreatedAt).ToList();
        var waiting = pending.Where(r => r.IsWaitingWithoutSlot).ToList();
        var withSlot = pending.Where(r => !r.IsWaitingWithoutSlot).ToList();
        ImGui.Spacing();
        if (!ImGui.CollapsingHeader($"Pending registrations ({pending.Count})###pending", ImGuiTreeNodeFlags.DefaultOpen))
        {
            return;
        }

        using var indent = ImRaii.PushIndent();
        if (snapshot.ActionError != null)
        {
            Error(snapshot.ActionError);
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
            ImGui.TextUnformatted(registration.Character.NameWithWorld);
            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip($"tenebris user: {registration.User.DisplayName}");
            }

            ImGui.TableNextColumn();
            var slotLabel = registration.Position is { } position ? Reconciler.Label(position) : "none";
            ImGui.TextUnformatted($"{slotLabel} / {registration.Job}");
            ImGui.TableNextColumn();
            ImGui.TextDisabled(FormatAgo(registration.CreatedAt));
            ImGui.TableNextColumn();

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
                        this.session.Accept(registration);
                    }
                }

                if (slotTaken && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                {
                    ImGui.SetTooltip("That slot is taken.");
                }
            }

            ImGui.SameLine();
            using (ImRaii.Disabled(busy || closed))
            {
                if (ImGui.SmallButton("Decline"))
                {
                    this.session.Decline(registration);
                }
            }
        }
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
                this.session.Accept(registration, picked);
            }
        }
    }

    // ---- Party Finder ----------------------------------------------------------------------------------------------

    private void DrawPartyFinder(Recruitment recruitment)
    {
        ImGui.Spacing();
        if (!ImGui.CollapsingHeader("Pending Party Finder changes###pf", ImGuiTreeNodeFlags.DefaultOpen))
        {
            return;
        }

        using var indent = ImRaii.PushIndent();
        var view = this.tracker.Current;
        if (view == null || view.Recruitment.Id != recruitment.Id)
        {
            ImGui.TextDisabled("Log in to a character to compare the recruitment with your party.");
            return;
        }

        ImGui.TextUnformatted(view.ListingActive ? "Your Party Finder listing is up." : "You have no Party Finder listing up.");
        ImGui.TextDisabled($"Party: {string.Join(", ", view.Party.Members.Select(m => $"{m.NameWithWorld} ({m.JobCode ?? "?"})"))}");
        if (!view.Party.IsLocalPlayerLeader)
        {
            Warning("You're not the party leader, so you can't change the listing.");
        }

        foreach (var warning in view.Result.Warnings)
        {
            Warning(warning);
        }

        foreach (var hint in view.Result.SyncHints)
        {
            Warning(hint);
        }

        if (view.Result.OutsideRoster.Count > 0)
        {
            ImGui.TextDisabled("In the party without a tenebris slot: "
                               + string.Join(", ", view.Result.OutsideRoster.Select(m => m.NameWithWorld)));
        }

        ImGui.Spacing();
        if (view.Changes.Count == 0)
        {
            ImGui.TextColored(ImGuiColors.HealerGreen, "The listing matches the recruitment. Nothing to change.");
        }
        else
        {
            if (!view.ComparedToApplied)
            {
                ImGui.TextDisabled(view.ListingActive
                    ? "Not applied by this plugin yet. Applying sets every slot as below:"
                    : "Applying posts a listing with:");
            }

            foreach (var change in view.Changes)
            {
                if (change.RequiresApply)
                {
                    ImGui.BulletText(change.Description);
                }
                else
                {
                    ImGui.Bullet();
                    ImGui.SameLine();
                    ImGui.TextDisabled(change.Description + " (no listing change needed)");
                }
            }
        }

        ImGui.Spacing();
        var mode = this.config.ApplyMode;
        if (ImGui.RadioButton("Edit the listing in place", mode == ApplyMode.EditListing))
        {
            this.config.ApplyMode = ApplyMode.EditListing;
            this.saveConfig();
        }

        ImGui.SameLine();
        if (ImGui.RadioButton("End it, then post again", mode == ApplyMode.EndThenRepost))
        {
            this.config.ApplyMode = ApplyMode.EndThenRepost;
            this.saveConfig();
        }

        var autoSubmit = this.config.AutoSubmit;
        if (ImGui.Checkbox("Press Recruit Members for me", ref autoSubmit))
        {
            this.config.AutoSubmit = autoSubmit;
            this.saveConfig();
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("Off: the plugin writes the slots and leaves the Recruitment Criteria window open for you to check and submit.");
        }

        var canApply = !this.applier.IsBusy && view.Party.IsLocalPlayerLeader && !recruitment.IsClosedAt(DateTimeOffset.UtcNow)
                       && (view.NeedsApply || !view.ListingActive);
        using (ImRaii.Disabled(!canApply))
        {
            if (ImGui.Button("Apply to Party Finder"))
            {
                this.applier.Start();
            }
        }

        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip("Opens the game's Party Finder windows and sets the slots as listed, as you would by hand. Only runs when you press it.");
        }

        ImGui.SameLine();
        if (ImGui.Button("Mark as applied"))
        {
            this.tracker.MarkApplied(recruitment, view.Result.Slots);
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("You set the listing up by hand: record the current state as what the listing looks like.");
        }

        if (this.config.LastApplied != null)
        {
            ImGui.SameLine();
            if (ImGui.Button("Forget"))
            {
                this.tracker.ForgetApplied();
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip($"Forget the recorded listing state (applied {this.config.LastApplied.AppliedAt.ToLocalTime():HH:mm}).");
            }
        }

        if (this.applier.IsBusy)
        {
            ImGui.SameLine();
            if (ImGui.Button("Cancel"))
            {
                this.applier.Cancel();
            }
        }

        this.DrawApplyStatus();
    }

    private void DrawApplyStatus()
    {
        var state = this.applier.State;
        if (state == ApplyState.Idle)
        {
            return;
        }

        var color = state switch
        {
            ApplyState.Succeeded => ImGuiColors.HealerGreen,
            ApplyState.Failed => ImGuiColors.DalamudRed,
            ApplyState.NeedsLeader => ImGuiColors.DalamudOrange,
            _ => ImGuiColors.DalamudWhite,
        };
        using (ImRaii.PushColor(ImGuiCol.Text, color))
        {
            ImGui.TextWrapped(this.applier.Status);
        }

        using var node = ImRaii.TreeNode("Steps###applysteps");
        if (node.Success)
        {
            foreach (var step in this.applier.GetSteps())
            {
                ImGui.TextDisabled(step);
            }
        }
    }

    // ---- Debug -----------------------------------------------------------------------------------------------------

    private void DrawDebug()
    {
        ImGui.Spacing();
        if (!ImGui.CollapsingHeader("Debug: Party Finder discovery"))
        {
            return;
        }

        using var indent = ImRaii.PushIndent();
        ImGui.TextWrapped("For finding the real window ids and callback values in-game. Logging only observes; it never changes anything. Lines also go to /xllog.");

        var logging = this.callbackLogger.Enabled;
        if (ImGui.Checkbox("Log Party Finder window events and callbacks", ref logging))
        {
            this.callbackLogger.Enabled = logging;
        }

        var refresh = this.config.RefreshCriteriaWindowAfterWrite;
        if (ImGui.Checkbox("Refresh criteria window after writing (PopulateRecruitmentCriteriaPopup)", ref refresh))
        {
            this.config.RefreshCriteriaWindowAfterWrite = refresh;
            this.saveConfig();
        }

        if (ImGui.Button("Dump recruitment state"))
        {
            foreach (var line in RecruitmentInspector.DumpRecruitment(this.condition))
            {
                this.callbackLogger.Add(line);
            }
        }

        ImGui.SameLine();
        if (ImGui.Button("Dump buttons of open PF windows"))
        {
            foreach (var line in RecruitmentInspector.DumpButtons(this.gameGui))
            {
                this.callbackLogger.Add(line);
            }
        }

        if (ImGui.Button("Dump listing as a recruitment draft"))
        {
            this.DumpDraft();
        }

        ImGui.SameLine();
        if (ImGui.Button("Dump the party's received listing"))
        {
            this.DumpCapturedListing();
        }

        ImGui.SameLine();
        if (ImGui.Button("Clear"))
        {
            this.callbackLogger.Clear();
        }

        using var child = ImRaii.Child("##debuglog", new Vector2(0, 220 * ImGuiHelpers.GlobalScale), true, ImGuiWindowFlags.HorizontalScrollbar);
        if (child.Success)
        {
            foreach (var entry in this.callbackLogger.GetEntries())
            {
                ImGui.TextUnformatted(entry);
            }
        }
    }

    /// <summary>Logs the party's listing as last received while browsing the Party Finder, and what a member sync would send.</summary>
    private void DumpCapturedListing()
    {
        var captured = this.gameSync.CapturedForCurrentLeader() ?? this.listingCapture.LatestFromAnyMember;
        if (captured == null)
        {
            this.callbackLogger.Add("No listing from anyone in your party received yet. Open the Party Finder and find it.");
            return;
        }

        var now = DateTimeOffset.UtcNow;
        this.callbackLogger.Add($"Received listing {captured.ListingId} by {captured.RecruiterNameWithWorld} (content id {captured.RecruiterContentId:X}), "
                                + $"{MemberSyncBuilder.FormatAge(captured.Age(now))} ago: {captured.SlotsFilled}/{captured.SlotsAvailable} filled, {captured.Parties} party");
        for (var i = 0; i < captured.Seats.Count; i++)
        {
            var seat = captured.Seats[i];
            this.callbackLogger.Add($"  seat {i + 1}{(i < captured.SlotsAvailable ? "" : " (beyond slots available)")}: "
                                    + $"job present {seat.JobPresentClassJobId} ({JobCatalog.CodeForClassJobId(seat.JobPresentClassJobId) ?? "-"}), "
                                    + $"accepts {PartyFinderSlotMask.ToHex(seat.Mask)} {PartyFinderSlotMask.Describe(seat.Mask)}");
        }

        var party = this.partyProvider.Capture();
        var reserved = this.tracker.Current?.Result.Slots.Count(s => s.Kind == SlotKind.Reserved) ?? 0;
        var sync = MemberSyncBuilder.Build(captured, party.ToSeatedMembers(), reserved, now);
        this.callbackLogger.Add("Member sync would send: " + string.Join(", ", sync.Seats.Select(s => s.Occupant is { } o ? $"{o.NameWithWorld} ({o.Job})" : "open " + string.Join("/", s.Open!))));
        foreach (var line in sync.Blockers.Concat(sync.Warnings))
        {
            this.callbackLogger.Add("  " + line);
        }
    }

    /// <summary>Logs what "Open from my listing" would draft, without opening anything or sending anything.</summary>
    private void DumpDraft()
    {
        var party = this.partyProvider.Capture();
        var self = party.Members.FirstOrDefault(m => m.IsLocalPlayer);
        if (this.listingReader.Read(out var error) is not { } read || self == null)
        {
            this.callbackLogger.Add("Draft: " + (self == null ? "not logged in" : error));
            return;
        }

        var draft = RecruitmentDraftBuilder.Build(read.Listing, party.ToSeatedMembers(), read.Duty);
        this.callbackLogger.Add($"Draft: duty type {read.DutyType}, id {read.DutyId} → {read.Duty.Explanation}");
        this.callbackLogger.Add($"Draft: title \"{draft.Title}\", comment \"{read.Listing.Comment.Replace("\n", " / ")}\"");
        foreach (var seat in read.Listing.Seats)
        {
            this.callbackLogger.Add($"  seat {seat.Index + 1}: {PartyFinderSlotMask.ToHex(seat.Mask)} {PartyFinderSlotMask.Describe(seat.Mask)} member={seat.MemberContentId:X}");
        }

        for (var i = 0; i < draft.Slots.Count; i++)
        {
            var slot = draft.Slots[i];
            this.callbackLogger.Add($"  slot {i + 1} (seat {slot.SeatIndex + 1}{(slot.IsLeader ? ", you" : "")}): {PartyFinderSlotMask.DescribeCodes(slot.Jobs)}"
                                    + (slot.DroppedJobs.Count > 0 ? $" (dropped {string.Join("/", slot.DroppedJobs)})" : ""));
        }

        foreach (var occupant in draft.Occupants)
        {
            this.callbackLogger.Add($"  occupant {occupant.NameWithWorld} ({occupant.Job})");
        }

        foreach (var line in draft.Blockers.Concat(draft.Warnings))
        {
            this.callbackLogger.Add("  " + line);
        }

        var reserved = this.tracker.Current?.Result.Slots.Count(s => s.Kind == SlotKind.Reserved) ?? 0;
        var sync = SyncDraftBuilder.Build(read.Listing, party.ToSeatedMembers(), reserved);
        this.callbackLogger.Add("Sync would send: " + string.Join(", ", sync.Seats.Select(s => s.Occupant is { } o ? $"{o.NameWithWorld} ({o.Job})" : "open " + string.Join("/", s.Open!))));
        foreach (var line in sync.Blockers.Concat(sync.Warnings))
        {
            this.callbackLogger.Add("  " + line);
        }
    }

    // ---- Helpers ---------------------------------------------------------------------------------------------------

    private static void Error(string message)
    {
        using (ImRaii.PushColor(ImGuiCol.Text, ImGuiColors.DalamudRed))
        {
            ImGui.TextWrapped(message);
        }
    }

    private static void Warning(string message)
    {
        using (ImRaii.PushColor(ImGuiCol.Text, ImGuiColors.DalamudYellow))
        {
            ImGui.TextWrapped(message);
        }
    }

    private static string FormatAgo(DateTimeOffset at)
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
