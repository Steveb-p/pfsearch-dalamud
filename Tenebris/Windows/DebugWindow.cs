using System;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin.Services;
using Tenebris.Core.Api;
using Tenebris.Core.Drafting;
using Tenebris.Core.Jobs;
using Tenebris.Core.Reconciliation;
using Tenebris.Game;
using Tenebris.Services;

namespace Tenebris.Windows;

/// <summary>For finding out what the game does: URL overrides, logging the Party Finder's windows, and dumps of what the plugin reads.</summary>
internal sealed class DebugWindow : Window
{
    private readonly Configuration config;
    private readonly Action saveConfig;
    private readonly TenebrisSession session;
    private readonly ListingTracker tracker;
    private readonly PfCallbackLogger callbackLogger;
    private readonly IGameGui gameGui;
    private readonly ICondition condition;
    private readonly PartySnapshotProvider partyProvider;
    private readonly GameSync gameSync;
    private readonly ListingCapture listingCapture;
    private readonly DraftFactory draftFactory;
    private readonly ListingBrowser listingBrowser;
    private readonly FriendListRows friendListRows;

    public DebugWindow(
        Configuration config,
        Action saveConfig,
        TenebrisSession session,
        ListingTracker tracker,
        PfCallbackLogger callbackLogger,
        IGameGui gameGui,
        ICondition condition,
        PartySnapshotProvider partyProvider,
        GameSync gameSync,
        ListingCapture listingCapture,
        DraftFactory draftFactory,
        ListingBrowser listingBrowser,
        FriendListRows friendListRows)
        : base("pfsear.ch debug###TenebrisDebug")
    {
        this.config = config;
        this.saveConfig = saveConfig;
        this.session = session;
        this.tracker = tracker;
        this.callbackLogger = callbackLogger;
        this.gameGui = gameGui;
        this.condition = condition;
        this.partyProvider = partyProvider;
        this.gameSync = gameSync;
        this.listingCapture = listingCapture;
        this.draftFactory = draftFactory;
        this.listingBrowser = listingBrowser;
        this.friendListRows = friendListRows;
        this.SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(860, 480),
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
        };
    }

    public void Show()
    {
        this.IsOpen = true;
        this.BringToFront();
    }

    public override void Draw()
    {
        this.DrawUrlOverrides();
        UiKit.Section("Party Finder discovery");
        UiText.Wrapped(UiKit.Grey, "For finding the real window ids and callback values in-game. Logging only observes; it never changes anything. Lines also go to /xllog.");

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
            foreach (var line in RecruitmentInspector.DumpRecruitment(this.condition, this.gameGui))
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

        ImGui.SameLine();
        if (ImGui.Button("Dump Party Finder rows"))
        {
            foreach (var line in PartyFinderRows.Dump(this.gameGui, this.listingBrowser.Lookups))
            {
                this.callbackLogger.Add(line);
            }
        }

        if (ImGui.Button("Dump Friend List rows"))
        {
            foreach (var line in this.friendListRows.Dump())
            {
                this.callbackLogger.Add(line);
            }
        }

        ImGui.SameLine();
        if (ImGui.Button("Dump listing as a recruitment draft"))
        {
            this.DumpDraft();
        }

        ImGui.SameLine();
        if (ImGui.Button("Dump the party's received listing and criteria"))
        {
            this.DumpCapturedListing();
        }

        ImGui.SameLine();
        if (ImGui.Button("Clear"))
        {
            this.callbackLogger.Clear();
        }

        using var child = ImRaii.Child("##debuglog", new Vector2(0, -1), true, ImGuiWindowFlags.HorizontalScrollbar);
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
        var source = this.gameSync.Source();
        this.callbackLogger.Add($"Sync source: {source.Kind}: {source.Reason}");
        if (this.gameSync.CriteriaCheck() is { } criteria)
        {
            this.callbackLogger.Add($"Recruitment Criteria: {(criteria.Usable ? "usable" : "not usable")}: {criteria.Reason}");
        }

        var captured = this.gameSync.CapturedForCurrentLeader() ?? this.listingCapture.LatestFromAnyMember;
        if (captured == null)
        {
            this.callbackLogger.Add("No listing from anyone in your party received yet. Open the Party Finder and find it.");
            return;
        }

        var now = DateTimeOffset.UtcNow;
        this.callbackLogger.Add($"{(captured.FromDetails ? "Listing details" : "Received listing")} {captured.ListingId} by {captured.RecruiterNameWithWorld} (content id {captured.RecruiterContentId:X}), "
                                + $"{MemberSyncBuilder.FormatAge(captured.Age(now))} ago: {captured.SlotsFilled}/{captured.SlotsAvailable} filled, {captured.Parties} party");
        for (var i = 0; i < captured.Seats.Count; i++)
        {
            var seat = captured.Seats[i];
            this.callbackLogger.Add($"  seat {i + 1}{(i < captured.SlotsAvailable ? "" : " (beyond slots available)")}: "
                                    + $"job present {seat.JobPresentClassJobId} ({JobCatalog.CodeForClassJobId(seat.JobPresentClassJobId) ?? "-"}), "
                                    + $"accepts {PartyFinderSlotMask.ToHex(seat.Mask)} {PartyFinderSlotMask.Describe(seat.Mask)}"
                                    + (captured.FromDetails ? $", member={seat.MemberContentId:X}" : ""));
        }

        var party = this.partyProvider.Capture();
        var reserved = this.tracker.Current?.Result.Slots.Count(s => s.Kind == SlotKind.Reserved) ?? 0;
        var sync = MemberSyncBuilder.Build(captured, party.ToSeatedMembers(), reserved, now);
        this.callbackLogger.Add("Member sync would send: " + string.Join(", ", sync.Seats.Select(s => s.Occupant is { } o ? $"{o.NameWithWorld} ({o.Job})" : (s.Held != null ? "held " : "open ") + string.Join("/", s.Jobs))));
        foreach (var line in sync.Blockers.Concat(sync.Warnings))
        {
            this.callbackLogger.Add("  " + line);
        }
    }

    /// <summary>Logs what "Open from my listing" would draft, without opening anything or sending anything.</summary>
    private void DumpDraft()
    {
        if (this.draftFactory.Build(out var error) is not { } draft)
        {
            this.callbackLogger.Add("Draft: " + error);
            return;
        }

        this.callbackLogger.Add($"Draft from {draft.Source}: title \"{draft.Title}\", duty: {draft.Duty.Explanation}");
        this.callbackLogger.Add($"  notes \"{draft.Notes.Replace("\n", " / ")}\"");
        for (var i = 0; i < draft.Slots.Count; i++)
        {
            var slot = draft.Slots[i];
            this.callbackLogger.Add($"  slot {i + 1} {draft.SlotLabel(i) ?? "-"}{(slot.IsLeader ? " (you)" : "")}: {PartyFinderSlotMask.DescribeCodes(slot.Jobs)}"
                                    + (slot.DroppedJobs.Count > 0 ? $" (dropped {string.Join("/", slot.DroppedJobs)})" : ""));
        }

        for (var i = 0; i < draft.Occupants.Count; i++)
        {
            this.callbackLogger.Add($"  occupant {draft.OccupantLabel(i) ?? "-"} {draft.Occupants[i].NameWithWorld} ({draft.Occupants[i].Job})");
        }

        foreach (var line in draft.Blockers.Concat(draft.Warnings))
        {
            this.callbackLogger.Add("  " + line);
        }

        this.callbackLogger.Add("Prefilled link: " + PrefillLink.Build(this.config.GetWebsiteUrl(), draft.ToPrefill()));
    }

    /// <summary>The debug overrides of the server's URLs.</summary>
    private void DrawUrlOverrides()
    {
        UiKit.Section("Override URLs");
        var url = this.config.BaseUrl;
        ImGui.SetNextItemWidth(300 * UiKit.Scale);
        if (ImGui.InputTextWithHint("API URL", TenebrisServers.Url(this.config.Server), ref url, 256))
        {
            this.config.BaseUrl = url;
        }

        if (ImGui.IsItemDeactivatedAfterEdit())
        {
            this.SettingsChanged();
        }

        UiKit.Tooltip("Where the game reaches pfsear.ch instead of the server picked in Settings, e.g. http://localhost:8124. Leave empty to use the server.");

        var website = this.config.WebsiteUrl;
        ImGui.SetNextItemWidth(300 * UiKit.Scale);
        if (ImGui.InputTextWithHint("Website URL", "same as the API URL", ref website, 256))
        {
            this.config.WebsiteUrl = website;
        }

        if (ImGui.IsItemDeactivatedAfterEdit())
        {
            this.saveConfig();
        }

        UiKit.Tooltip("Where your browser is signed in to pfsear.ch, for the links the plugin opens. Leave empty to use the API URL.");
    }

    private void SettingsChanged()
    {
        this.saveConfig();
        this.session.OnSettingsChanged();
    }
}
