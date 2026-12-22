using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Components;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin.Services;
using Dalamud.Utility;
using Tenebris.Core.Api;
using Tenebris.Core.Drafting;
using Tenebris.Core.Jobs;
using Tenebris.Core.Model;
using Tenebris.Core.Reconciliation;
using Tenebris.Core.Ui;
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

    // "/tenebris callin": open the call-in confirmation on the next draw.
    private bool callInRequested;
    private readonly GameSync gameSync;
    private readonly ListingCapture listingCapture;
    private readonly RecruitmentPanels panels;
    private readonly DraftFactory draftFactory;
    private readonly ListingBrowser listingBrowser;

    // A tab to switch to on the next draw.
    private Tab? selectTab;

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
        GameSync gameSync,
        ListingCapture listingCapture,
        RecruitmentPanels panels,
        DraftFactory draftFactory,
        ListingBrowser listingBrowser)
        : base("pfsear.ch###TenebrisMain")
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
        this.gameSync = gameSync;
        this.listingCapture = listingCapture;
        this.panels = panels;
        this.draftFactory = draftFactory;
        this.listingBrowser = listingBrowser;

        this.SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(520, 420),
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
        };
    }

    /// <summary>Opens the Saved parties window.</summary>
    public Action? OpenSavedParties { get; set; }

    /// <summary>Opens the window that imports the friend list and blacklist from the game.</summary>
    public Action? OpenImport { get; set; }

    /// <summary>What the marks in the game's Friend List go by, for the debug section.</summary>
    public Func<List<string>>? DumpFriendListRows { get; set; }

    public void Dispose()
    {
    }

    private enum Tab
    {
        Recruitment,
        PartyFinder,
        Settings,
        Debug,
    }

    private static float LabelWidth => 120 * UiKit.Scale;

    public override void OnOpen()
    {
        this.session.CheckIfStale();
        if (!this.config.GetConnection().IsComplete)
        {
            this.selectTab = Tab.Settings;
            return;
        }

        this.session.LoadParties();
    }

    public override void Draw()
    {
        var snapshot = this.session.GetSnapshot();
        var configured = this.config.GetConnection().IsComplete;
        var recruitment = configured && snapshot.State == RecruitmentState.Open ? snapshot.Recruitment : null;
        if (recruitment == null)
        {
            this.callInRequested = false;
        }

        this.DrawStatusStrip(snapshot, configured);
        ImGui.Spacing();

        var view = recruitment != null ? this.panels.CurrentView(recruitment) : null;
        var plan = recruitment != null ? this.CallInPlanFor(recruitment) : null;
        var footerHeight = recruitment != null ? this.FooterHeight(recruitment, snapshot) : 0;
        using (var tabs = ImRaii.TabBar("##tabs"))
        {
            if (tabs.Success)
            {
                var pending = recruitment?.Registrations.Count(r => r.IsPending) ?? 0;
                this.DrawTab(pending > 0 ? $"Recruitment ({pending})###recruitment" : "Recruitment###recruitment", Tab.Recruitment, footerHeight, null,
                    () => this.DrawRecruitmentTab(snapshot, configured));
                if (recruitment != null)
                {
                    var attention = Attention(view);
                    this.DrawTab(attention > 0 ? $"Party Finder ({attention})###partyFinder" : "Party Finder###partyFinder", Tab.PartyFinder, footerHeight,
                        attention > 0 ? UiKit.Orange : null, () => this.DrawPartyFinderTab(recruitment, view, snapshot));
                }

                this.DrawTab("Settings###settings", Tab.Settings, footerHeight, null, () => this.DrawSettings(snapshot));
                this.DrawTab("Debug###debug", Tab.Debug, footerHeight, null, this.DrawDebug);
            }
        }

        if (recruitment != null)
        {
            this.DrawFooter(recruitment, view, plan!, snapshot);
            this.DrawCallInPopup(recruitment, plan!, snapshot);
        }
    }

    /// <summary>How much in the Party Finder tab needs doing: the listing's changes and tenebris's.</summary>
    private static int Attention(ListingView? view)
        => view == null ? 0
            : (view.ListingMatches || (view.IsOwner && !view.ListingActive) ? 0 : view.Changes.Count)
              + (view.Freshness is { UpToDate: false } freshness ? freshness.Changes.Count : 0);

    private void DrawTab(string label, Tab tab, float footerHeight, Vector4? color, Action body)
    {
        var flags = this.selectTab == tab ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;
        bool open;
        using (ImRaii.PushColor(ImGuiCol.Text, color ?? default, color != null))
        {
            open = ImGui.BeginTabItem(label, flags);
        }

        if (this.selectTab == tab)
        {
            this.selectTab = null;
        }

        if (!open)
        {
            return;
        }

        try
        {
            using var child = ImRaii.Child("##tabBody", new Vector2(0, -footerHeight), false);
            if (child.Success)
            {
                ImGui.Spacing();
                body();
            }
        }
        finally
        {
            ImGui.EndTabItem();
        }
    }

    // ---- Status strip and footer -----------------------------------------------------------------------------------

    /// <summary>The line at the top: whether tenebris is reachable, which server, who you are there, and when it was last checked.</summary>
    private void DrawStatusStrip(SessionSnapshot snapshot, bool configured)
    {
        using var strip = UiKit.Strip("##strip");
        if (!strip.Success)
        {
            return;
        }

        var (color, tooltip) = !configured ? (UiKit.Orange, "Not set up: paste your plugin token under Settings.")
            : snapshot.TokenRejected ? (UiKit.Red, snapshot.MeError ?? "pfsear.ch didn't accept the plugin token.")
            : snapshot.Error != null ? (UiKit.Red, snapshot.Error)
            : snapshot.MeError != null ? (UiKit.Red, snapshot.MeError)
            : snapshot.Me != null || snapshot.LastPollAt != null ? (UiKit.Green, "Connected to pfsear.ch.")
            : (UiKit.Muted, "Not checked yet.");
        UiKit.Dot(color, tooltip);
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(this.ServerName());
        if (!configured)
        {
            ImGui.SameLine();
            ImGui.TextColored(UiKit.Orange, "not set up yet");
            return;
        }

        if (snapshot.Me != null)
        {
            ImGui.SameLine();
            ImGui.TextDisabled("· " + snapshot.Me.User.Describe());
        }

        UiKit.RightAligned("##checking", () =>
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextDisabled(RecruitmentPanels.CheckedText(snapshot, withNext: false));
            UiKit.Tooltip(RecruitmentPanels.CheckedText(snapshot, withNext: true));
            ImGui.SameLine();
            if (UiKit.IconButton("##savedparties", FontAwesomeIcon.Users, "Saved parties: who you play with, on which jobs, and who you share them with.") && this.OpenSavedParties is { } open)
            {
                open();
            }

            ImGui.SameLine();
            if (UiKit.IconButton("##import", FontAwesomeIcon.UserPlus, "Import from the game: add your friend list or blacklist there to yours on pfsear.ch."))
            {
                this.OpenImport?.Invoke();
            }

            ImGui.SameLine();
            this.panels.DrawRefreshButton();
            ImGui.SameLine();
            this.panels.DrawBackgroundChecksToggle("Auto-refresh");
        });
    }

    private string ServerName()
    {
        if (string.IsNullOrWhiteSpace(this.config.BaseUrl))
        {
            return TenebrisServers.Name(this.config.Server);
        }

        var url = this.config.GetApiUrl();
        return Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Authority + " (override)" : url;
    }

    /// <summary>The footer's height, so the tab above leaves room for it.</summary>
    private float FooterHeight(Recruitment recruitment, SessionSnapshot snapshot)
    {
        var style = ImGui.GetStyle();
        var rows = ImGui.GetFrameHeightWithSpacing();
        if (this.panels.CloseRequested(recruitment))
        {
            var question = ImGui.CalcTextSize(RecruitmentPanels.CloseQuestion(recruitment), false, ImGui.GetContentRegionAvail().X).Y + style.ItemSpacing.Y;
            rows += question;
        }
        else if (this.FooterMessage(snapshot) != null)
        {
            rows += ImGui.GetTextLineHeightWithSpacing();
        }

        return rows + (style.ItemSpacing.Y * 2) + 1;
    }

    /// <summary>The buttons that act, on every tab: Apply, Update tenebris, Call in and Close. Each acts only when pressed.</summary>
    private void DrawFooter(Recruitment recruitment, ListingView? view, CallInPlan plan, SessionSnapshot snapshot)
    {
        ImGui.Separator();
        if (this.panels.CloseRequested(recruitment))
        {
            this.panels.DrawCloseConfirmation(recruitment);
            return;
        }

        this.DrawApplyButton(recruitment, view);
        ImGui.SameLine();
        this.panels.DrawSyncButton(snapshot, "Update pfsear.ch");
        ImGui.SameLine();
        this.DrawCallInButton(recruitment, plan, snapshot);
        const string close = "Close recruitment…";
        UiKit.RightAligned("##close", () => this.panels.DrawCloseButton(recruitment, snapshot, close));

        if (this.FooterMessage(snapshot) is { } message)
        {
            var line = message.Text.Split('\n')[0];
            ImGui.TextColored(message.Color, line);
            UiKit.Tooltip(line != message.Text ? message.Text : null);
        }
    }

    /// <summary>The latest outcome of a footer button: a failed close, applying, a sync, or a call-in.</summary>
    private (string Text, Vector4 Color)? FooterMessage(SessionSnapshot snapshot)
    {
        if (!snapshot.Close.Busy && snapshot.Close is { Failed: true, Message: { } closeError })
        {
            return (closeError, UiKit.Red);
        }

        if (this.applier.IsBusy || this.applier.State is ApplyState.Failed or ApplyState.NeedsLeader)
        {
            return (this.applier.Status, this.applier.State switch
            {
                ApplyState.Failed => UiKit.Red,
                ApplyState.NeedsLeader => UiKit.Orange,
                _ => UiKit.Grey,
            });
        }

        if (this.panels.SyncStatus(snapshot) is { } sync)
        {
            return sync;
        }

        if (snapshot.CallIn is { Busy: false, Message: { } callIn })
        {
            return (callIn, snapshot.CallIn.Failed ? UiKit.Red : UiKit.Green);
        }

        return null;
    }

    private void DrawApplyButton(Recruitment recruitment, ListingView? view)
    {
        if (this.applier.IsBusy)
        {
            using (ImRaii.Disabled())
            {
                UiKit.ColoredButton("Applying…", UiKit.PrimaryButton);
            }

            ImGui.SameLine();
            if (ImGui.Button("Cancel##apply"))
            {
                this.applier.Cancel();
            }

            UiKit.Tooltip("Stops applying where it is. Anything not yet submitted stays unposted.");
            return;
        }

        // Always pressable while it's being tried out in game: it stops with a message when it can't run.
        var note = view == null ? "Log in to a character first; it stops otherwise."
            : !view.IsOwner ? "Only the party leader can change the listing; it stops otherwise."
            : recruitment.IsClosedAt(DateTimeOffset.UtcNow) ? "The recruitment is closed; it stops."
            : !(view.NeedsApply || !view.ListingActive || view.Comparison is { Compared: false }) ? "The listing already matches; pressing it applies it again anyway."
            : null;
        if (UiKit.ColoredButton("Apply to Party Finder", UiKit.PrimaryButton))
        {
            this.applier.Start();
        }

        UiKit.Tooltip("Opens the game's Party Finder windows and sets the seats to match the recruitment, as you would by hand. Only runs when you press it.\n"
                      + "How it applies is set in the Party Finder tab." + (note != null ? "\n" + note : ""));
    }

    // ---- Call in ---------------------------------------------------------------------------------------------------

    /// <summary>Opens the window's call-in confirmation (for <c>/tenebris callin</c>). Nothing is sent until it's confirmed.</summary>
    public void RequestCallIn()
    {
        this.callInRequested = true;
        this.session.ResetCallInStatus();
    }

    private CallInPlan CallInPlanFor(Recruitment recruitment)
    {
        var party = this.partyProvider.Capture();
        return CallInPlan.For(recruitment, party.IsLoggedIn ? party.Members : []);
    }

    /// <summary>"Call in": lists who tenebris would message, and only calls them in once confirmed.</summary>
    private void DrawCallInButton(Recruitment recruitment, CallInPlan plan, SessionSnapshot snapshot)
    {
        var closed = recruitment.IsClosedAt(DateTimeOffset.UtcNow);
        var busy = snapshot.CallIn.Busy;
        using (ImRaii.Disabled(!plan.HasAnyone || busy || closed))
        {
            if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Bullhorn, busy ? "Calling in…" : $"Call in ({plan.ToCall.Count})"))
            {
                this.callInRequested = true;
                this.session.ResetCallInStatus();
            }
        }

        UiKit.Tooltip((closed ? "The recruitment is closed."
                          : plan.HasAnyone ? "pfsear.ch messages each accepted member who isn't in the party yet (a Discord DM) that they can join now, with the password. You'll see who first."
                          : "Nobody to call in: every accepted member is in the party, as pfsear.ch knows from the last sync.")
                      + (recruitment.CalledInAt is { } calledInAt ? $"\nLast called in {FormatAgo(calledInAt)}." : ""));
    }

    private void DrawCallInPopup(Recruitment recruitment, CallInPlan plan, SessionSnapshot snapshot)
    {
        const string popupId = "Call everyone in?###tenebrisCallIn";
        if (this.callInRequested)
        {
            this.callInRequested = false;
            ImGui.OpenPopup(popupId);
        }

        var open = true;
        if (!ImGui.BeginPopupModal(popupId, ref open, ImGuiWindowFlags.AlwaysAutoResize))
        {
            return;
        }

        this.DrawCallInConfirmation(recruitment, plan, recruitment.IsClosedAt(DateTimeOffset.UtcNow) || snapshot.CallIn.Busy);
        ImGui.EndPopup();
    }

    private void DrawCallInConfirmation(Recruitment recruitment, CallInPlan plan, bool disabled)
    {
        if (!plan.HasAnyone)
        {
            ImGui.TextUnformatted("Nobody to call in: every accepted member is in the party, as pfsear.ch knows from the last sync.");
        }
        else
        {
            ImGui.TextUnformatted(recruitment.Password is { } password
                ? $"pfsear.ch will message these accepted members (a Discord DM, if they allow it) that they can join now, with the password {password}:"
                : "pfsear.ch will message these accepted members (a Discord DM, if they allow it) that they can join now. There's no password to send:");
            foreach (var registration in plan.ToCall)
            {
                ImGui.BulletText($"{registration.Character.NameWithWorld} ({registration.Job}" +
                                 (recruitment.GetSlot(registration.Position)?.Label is { } label ? $", {label})" : ")"));
            }

            if (this.tracker.Current is { TenebrisUpToDate: false, Freshness: { } freshness } && this.tracker.Current.Recruitment.Id == recruitment.Id)
            {
                Warning($"pfsear.ch is out of date with the party ({freshness.Changes.Count} change(s)): update pfsear.ch from the game first, so it calls in the right people.");
            }

            if (plan.InPartyNow.Count > 0)
            {
                Warning($"{string.Join(", ", plan.InPartyNow.Select(r => r.Character.NameWithWorld))} {(plan.InPartyNow.Count == 1 ? "is" : "are")} in your party now, "
                        + "but pfsear.ch hasn't seen it yet, so they'd be called too. Update pfsear.ch from the game first to leave them out.");
            }

            if (this.tracker.Current is { IsOwner: true } view && view.Recruitment.Id == recruitment.Id)
            {
                if (!view.ListingActive)
                {
                    Warning("Your Party Finder listing isn't up yet.");
                }
                else if (view.PrivacyChange is { } privacy)
                {
                    Warning(privacy.Description + ".");
                }
            }
        }

        ImGui.Spacing();
        using (ImRaii.Disabled(!plan.HasAnyone || disabled))
        {
            if (UiKit.ColoredButton("Call them in", UiKit.PrimaryButton))
            {
                this.session.CallIn();
                ImGui.CloseCurrentPopup();
            }
        }

        ImGui.SameLine();
        if (ImGui.Button("Cancel"))
        {
            ImGui.CloseCurrentPopup();
        }
    }

    // ---- Recruitment tab -------------------------------------------------------------------------------------------

    private void DrawRecruitmentTab(SessionSnapshot snapshot, bool configured)
    {
        if (!configured)
        {
            ImGui.TextDisabled(string.IsNullOrWhiteSpace(this.config.Token)
                ? "Paste your plugin token under Settings first."
                : "The API URL override under Settings isn't a valid http(s) URL.");
            if (ImGui.Button("Open Settings"))
            {
                this.selectTab = Tab.Settings;
            }

            this.panels.DrawTokenLink(snapshot);
            return;
        }

        if (snapshot.Error != null)
        {
            Error(snapshot.Error);
        }

        switch (snapshot.State)
        {
            case RecruitmentState.Unknown:
                ImGui.TextDisabled(snapshot.Error == null ? "Checking pfsear.ch…" : "Couldn't check pfsear.ch yet.");
                return;
            case RecruitmentState.NoneOpen:
                this.DrawNoRecruitment(snapshot);
                return;
        }

        var recruitment = snapshot.Recruitment!;
        this.DrawRecruitmentHeader(recruitment, snapshot);

        UiKit.SectionStart("Party");
        ImGui.SameLine();
        this.panels.DrawSlotCounts(recruitment);
        UiKit.SectionEnd();
        this.panels.DrawSlotsTable(recruitment, snapshot);

        var pending = recruitment.Registrations.Count(r => r.IsPending);
        UiKit.SectionStart("Pending registrations");
        ImGui.SameLine();
        UiKit.Chip(pending.ToString(), pending > 0 ? UiKit.Violet : UiKit.Grey);
        UiKit.SectionEnd();
        this.panels.DrawRegistrations(recruitment, snapshot);
    }

    /// <summary>The title and its status, when and where, who leads, the password and the notes.</summary>
    private void DrawRecruitmentHeader(Recruitment recruitment, SessionSnapshot snapshot)
    {
        var closed = recruitment.IsClosedAt(DateTimeOffset.UtcNow);
        this.panels.DrawTitle(recruitment.Title);
        ImGui.SameLine();
        var (status, color) = closed ? ("Closed", UiKit.Red) : recruitment.Full ? ("Full", UiKit.Green) : ("Open", UiKit.Green);
        UiKit.Chip(status, color);
        if (recruitment.IsCoLeader)
        {
            ImGui.SameLine(0, 4 * UiKit.Scale);
            UiKit.Chip("You co-lead this", UiKit.Violet);
        }

        UiKit.RightAligned("##browser", () => UiText.OpenInBrowserButton(WebsiteLinks.Recruitment(this.config.GetWebsiteUrl(), recruitment.Id)));

        var details = new List<string>();
        if (recruitment.Duty != null)
        {
            details.Add(recruitment.Duty.Name);
        }

        if (recruitment.EarliestStart is { } earliest)
        {
            details.Add($"won't start before {earliest.ToLocalTime():ddd d MMM HH:mm}");
        }

        details.Add($"closes by itself {recruitment.ClosesAt.ToLocalTime():ddd d MMM HH:mm}");
        UiText.Wrapped(UiKit.Grey, string.Join(" · ", details));
        UiKit.Tooltip($"Opened {recruitment.OpenedAt.ToLocalTime():ddd d MMM HH:mm} · revision {recruitment.Revision}");

        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted($"Led by {recruitment.Leader.Character.NameWithWorld}");
        if (!recruitment.Leader.IsOnTenebris)
        {
            ImGui.SameLine();
            ImGui.TextDisabled("· not on pfsear.ch");
        }
        if (recruitment.CoLeaders.Count > 0)
        {
            ImGui.SameLine();
            ImGui.TextDisabled($"· co-leader{(recruitment.CoLeaders.Count == 1 ? "" : "s")} " + string.Join(", ", recruitment.CoLeaders.Select(u => u.Describe())));
        }

        this.panels.DrawPassword(recruitment, snapshot, compact: false);

        if (!string.IsNullOrWhiteSpace(recruitment.Notes))
        {
            ImGui.Spacing();
            UiKit.Framed(() => UiText.Wrapped(UiKit.Grey, recruitment.Notes));
        }
    }

    /// <summary>With no recruitment open: a way to open one, from the listing or on the website.</summary>
    private void DrawNoRecruitment(SessionSnapshot snapshot)
    {
        RecruitmentPanels.DrawClosed(snapshot);
        var source = this.panels.DraftSource();
        var line = ImGui.GetTextLineHeightWithSpacing();
        var block = (line * 1.4f) + (line * 2) + ImGui.GetFrameHeightWithSpacing() + line + (ImGui.GetStyle().ItemSpacing.Y * 4);
        ImGui.SetCursorPosY(ImGui.GetCursorPosY() + MathF.Max(0, (ImGui.GetContentRegionAvail().Y - block) / 2));

        const string title = "No open recruitment";
        UiKit.Center(this.panels.TitleWidth(title));
        this.panels.DrawTitle(title);

        ImGui.Spacing();
        var width = MathF.Min(440 * UiKit.Scale, ImGui.GetContentRegionAvail().X);
        UiKit.Center(width);
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + width);
        UiText.Wrapped(UiKit.Grey, "Put your Party Finder listing up, then open a recruitment for it on pfsear.ch. "
                                   + "The plugin can draft one from the listing for you to check first.");
        ImGui.PopTextWrapPos();

        ImGui.Spacing();
        const string fromListing = "Open from my listing";
        const string onWebsite = "Open on pfsear.ch";
        UiKit.Center(UiKit.ButtonWidth(fromListing) + ImGui.GetStyle().ItemSpacing.X + UiKit.IconButtonWidth(FontAwesomeIcon.ExternalLinkAlt)
                     + ImGui.CalcTextSize(onWebsite).X + ImGui.GetStyle().ItemInnerSpacing.X);
        this.panels.DrawOpenFromListing(source, primary: true);
        ImGui.SameLine();
        this.panels.DrawOpenOnWebsite(source, onWebsite);

        UiKit.Center(MathF.Min(ImGui.CalcTextSize(source.Reason).X, ImGui.GetContentRegionAvail().X));
        UiText.Wrapped(source.Kind == SyncSourceKind.None ? UiKit.Orange : UiKit.Grey, source.Reason);
        if (this.panels.OpenFromListingError is { } error)
        {
            Error(error);
        }
    }

    // ---- Party Finder tab ------------------------------------------------------------------------------------------

    private void DrawPartyFinderTab(Recruitment recruitment, ListingView? view, SessionSnapshot snapshot)
    {
        if (view == null)
        {
            ImGui.TextDisabled("Log in to a character to compare the recruitment with your party.");
            return;
        }

        UiKit.Section("Your listing", view.Source != null ? "compared with " + view.Source : null);
        if (!view.IsOwner)
        {
            UiText.Wrapped(UiKit.Grey, $"{view.Party.PartyLeader()?.NameWithWorld ?? "The party leader"} leads the party and owns the listing; only they can change it.");
        }

        this.DrawListingComparison(view);
        this.panels.DrawOpenPartyFinder();

        UiKit.Section("Party", $"{view.Party.Members.Count} of {FullPartyRule.FullParty}");
        this.DrawPartyMembers(view);
        foreach (var warning in view.Result.Warnings.Concat(view.Result.SyncHints))
        {
            Warning(warning);
        }

        if (view.Result.OutsideRoster.Count > 0)
        {
            var names = view.Result.OutsideRoster.Select(m => m.NameWithWorld).ToList();
            Warning($"{string.Join(", ", names)} {(names.Count == 1 ? "is" : "are")} in the party without a pfsear.ch slot.");
        }

        if (view.IsOwner)
        {
            UiKit.Section("Apply", "with the button below");
            this.DrawApplyOptions(recruitment);
        }

        UiKit.Section("pfsear.ch");
        this.panels.DrawFreshness(view, snapshot);
        ImGui.Spacing();
        this.panels.DrawSync(snapshot, compact: false);
    }

    /// <summary>Who's in the party, with their jobs, as many to a line as fit.</summary>
    private void DrawPartyMembers(ListingView view)
    {
        var first = true;
        foreach (var member in view.Party.Members)
        {
            var width = (22 * UiKit.Scale) + ImGui.GetStyle().ItemSpacing.X + ImGui.CalcTextSize(member.Name).X;
            if (!first)
            {
                ImGui.SameLine(0, 16 * UiKit.Scale);
                if (ImGui.GetContentRegionAvail().X < width)
                {
                    ImGui.NewLine();
                }
            }

            first = false;
            using (ImRaii.Group())
            {
                this.panels.DrawMember(member.JobCode, member.Name, ImGuiColors.DalamudWhite, 22);
            }

            UiKit.Tooltip($"{member.NameWithWorld} ({member.JobCode ?? "?"})");
        }

        if (first)
        {
            ImGui.TextDisabled("Nobody: you're not in a party.");
        }
    }

    /// <summary>How the party's listing compares with the recruitment: the owner's to change, or a member's to pass on.</summary>
    private void DrawListingComparison(ListingView view)
    {
        if (view.IsOwner && !view.ListingActive)
        {
            StatusLine(UiKit.Orange, "No listing up. Applying posts one with:");
            UiKit.Framed(() => Bullets(view.Changes.Select(c => c.Description)));
            this.DrawKeepPublic(view, "Post it public instead");
            return;
        }

        if (view.IsOwner && view.CriteriaWindowOpen)
        {
            UiText.Wrapped(UiKit.Grey, "Recruitment Criteria is open: this compares what's in that window, which isn't posted until you press Recruit Members.");
        }

        if (view.Comparison is not { Compared: true } comparison)
        {
            StatusLine(UiKit.Yellow, view.Comparison?.Problem ?? "Couldn't be compared.");
            if (view.PrivacyChange is { } privacy)
            {
                UiKit.Framed(() => Bullets([privacy.Description]));
                this.DrawKeepPublic(view, "Keep it public");
            }

            return;
        }

        if (view.ListingMatches)
        {
            // Only the listing: whether tenebris itself is up to date with the party shows in its own section.
            StatusLine(UiKit.Green, view.IsOwner ? "Matches the recruitment. Nothing to change in it." : "Matches the recruitment.");
            return;
        }

        var count = view.Changes.Count;
        StatusLine(UiKit.Orange, $"Differs from the recruitment: {count} change{(count == 1 ? "" : "s")}" + (view.IsOwner ? "" : ". Only the party leader can change it"));
        UiKit.Framed(() =>
        {
            Bullets(view.Changes.Select(c => c.Description));
            if (comparison.ExpectedOmitted != comparison.ActualOmitted)
            {
                ImGui.TextDisabled($"Omitted seats: {comparison.ActualOmitted} in the listing, {comparison.ExpectedOmitted} needed.");
            }
        });
        if (view.PrivacyChange != null)
        {
            this.DrawKeepPublic(view, "Keep it public");
        }
    }

    /// <summary>For a leader who made the listing public on purpose: turns off the private mode, so it isn't asked for any more.</summary>
    private void DrawKeepPublic(ListingView view, string label)
    {
        if (!view.IsOwner || !this.config.PrivateWithPassword || view.Result.LetInReserved)
        {
            return;
        }

        if (ImGui.Button(label))
        {
            this.config.PrivateWithPassword = false;
            this.saveConfig();
        }

        UiKit.Tooltip("Turns off \"Private, with the password\" under Apply: the listing stays public, and the plugin stops asking for a private one.");
    }

    private static void StatusLine(Vector4 color, string text)
    {
        UiKit.Dot(color);
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        UiText.Wrapped(color, text);
    }

    private static void Bullets(IEnumerable<string> lines)
    {
        foreach (var line in lines)
        {
            ImGui.TextWrapped("• " + line);
        }
    }

    /// <summary>How "Apply to Party Finder" changes the listing, and how the last one went. The button itself is in the footer.</summary>
    private void DrawApplyOptions(Recruitment recruitment)
    {
        var mode = this.config.ApplyMode;
        if (ImGui.RadioButton("Edit the listing in place", mode == ApplyMode.EditListing))
        {
            this.config.ApplyMode = ApplyMode.EditListing;
            this.saveConfig();
        }

        UiKit.Tooltip("Apply opens your listing, presses Edit, sets the seats and posts it again. The listing stays up throughout.");
        ImGui.SameLine(0, 16 * UiKit.Scale);
        if (ImGui.RadioButton("End it, then post again", mode == ApplyMode.EndThenRepost))
        {
            this.config.ApplyMode = ApplyMode.EndThenRepost;
            this.saveConfig();
        }

        UiKit.Tooltip("Apply ends your listing, then posts a new one with the seats set.");

        var autoSubmit = this.config.AutoSubmit;
        if (ImGui.Checkbox("Press Recruit Members for me", ref autoSubmit))
        {
            this.config.AutoSubmit = autoSubmit;
            this.saveConfig();
        }

        UiKit.Tooltip("On: Apply submits the listing for you.\nOff: it sets the seats and stops with the Recruitment Criteria window open, for you to check and press Recruit Members.");

        var hasPassword = recruitment.Password != null;
        var privateMode = this.config.PrivateWithPassword && hasPassword;
        using (ImRaii.Disabled(!hasPassword))
        {
            if (ImGui.Checkbox(hasPassword ? $"Private, with the password {recruitment.Password}" : "Private, with the recruitment's password", ref privateMode))
            {
                this.config.PrivateWithPassword = privateMode;
                this.saveConfig();
            }
        }

        UiKit.Tooltip(hasPassword
            ? $"Apply also makes your listing private with the password {recruitment.Password}, as ticking Private in Recruitment Criteria does, "
              + "so only people you give it to can join. The comparison above checks it too."
            : "The recruitment has no password on pfsear.ch. Set or generate one in the Recruitment tab first.");
        if (this.panels.CurrentView(recruitment)?.Result.LetInReserved == true)
        {
            UiKit.Hint("Private anyway while only reserved members are left to join: their seats open for them, and the password keeps everyone else out.");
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
            ApplyState.Succeeded => UiKit.Green,
            ApplyState.Failed => UiKit.Red,
            ApplyState.NeedsLeader => UiKit.Orange,
            _ => ImGuiColors.DalamudWhite,
        };
        ImGui.Spacing();
        UiText.Wrapped(color, this.applier.Status);
        using var node = ImRaii.TreeNode("Steps###applysteps");
        if (node.Success)
        {
            foreach (var step in this.applier.GetSteps())
            {
                ImGui.TextDisabled(step);
            }
        }
    }

    // ---- Settings tab ----------------------------------------------------------------------------------------------

    private void DrawSettings(SessionSnapshot snapshot)
    {
        var configured = this.config.GetConnection().IsComplete;
        UiKit.Section("Connection");
        this.DrawServer();

        Label("Plugin token");
        var token = this.config.Token;
        ImGui.SetNextItemWidth(300 * UiKit.Scale);
        if (ImGui.InputText("##token", ref token, 512, ImGuiInputTextFlags.Password))
        {
            this.config.Token = token;
        }

        if (ImGui.IsItemDeactivatedAfterEdit())
        {
            this.SettingsChanged();
        }

        UiKit.Tooltip("Create one in pfsear.ch under Settings → Plugin tokens. It's shown only once.");
        ImGui.SameLine();
        using (ImRaii.Disabled(!configured || snapshot.MeBusy))
        {
            if (ImGui.Button("Test connection"))
            {
                this.session.TestConnection();
            }
        }

        using (ImRaii.PushIndent(LabelWidth, false))
        {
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
                UiKit.Icon(FontAwesomeIcon.Check, UiKit.Green);
                ImGui.SameLine();
                ImGui.TextColored(UiKit.Green, $"Connected as {snapshot.Me.User.Describe()}");
                if (snapshot.Me.Characters.Count > 0)
                {
                    UiText.Wrapped(UiKit.Grey, "Characters: " + string.Join(", ", snapshot.Me.Characters.Select(c => c.NameWithWorld)));
                }
            }

            this.panels.DrawTokenLink(snapshot);
            if (this.config.GetConnection().IsInsecure)
            {
                Warning("That URL is plain http: your token would be sent unencrypted.");
            }

            this.DrawUrlOverrides();
        }

        UiKit.Section("Checking pfsear.ch");
        this.panels.DrawBackgroundChecksToggle("Auto-refresh every");
        using (ImRaii.Disabled(!this.config.BackgroundChecks))
        {
            ImGui.SameLine();
            var interval = this.config.GetPollIntervalSeconds();
            ImGui.SetNextItemWidth(160 * UiKit.Scale);
            if (ImGui.SliderInt("##interval", ref interval, Configuration.MinimumPollIntervalSeconds, 300, "%d s"))
            {
                this.config.PollIntervalSeconds = Math.Max(Configuration.MinimumPollIntervalSeconds, interval);
            }

            if (ImGui.IsItemDeactivatedAfterEdit())
            {
                this.SettingsChanged();
            }
        }

        UiKit.Hint("Off: only when a pfsear.ch window opens, on Refresh, and after your own actions here.");

        var closeWhenFull = this.config.CloseWhenPartyFull;
        if (ImGui.Checkbox("Close the recruitment once my party is full", ref closeWhenFull))
        {
            this.config.CloseWhenPartyFull = closeWhenFull;
            this.saveConfig();
        }

        UiKit.Hint($"After the party has been at {FullPartyRule.FullParty} for {FullPartyRule.Settle.TotalSeconds:0} s; it tells you. You can open a new one any time.");

        UiKit.Section("Notifications");
        var toast = this.config.NotifyToast;
        if (ImGui.Checkbox("Toast", ref toast))
        {
            this.config.NotifyToast = toast;
            this.saveConfig();
        }

        ImGui.SameLine(0, 16 * UiKit.Scale);
        var chat = this.config.NotifyChat;
        if (ImGui.Checkbox("Line in my chat log", ref chat))
        {
            this.config.NotifyChat = chat;
            this.saveConfig();
        }

        UiKit.Hint("For a new registration seen in the background, or a listing that needs a change.");

        UiKit.Section("Party Finder list");
        var mark = this.config.MarkRecruitingListings;
        if (ImGui.Checkbox("Mark listings recruiting on pfsear.ch", ref mark))
        {
            this.config.MarkRecruitingListings = mark;
            this.saveConfig();
        }

        UiKit.Tooltip("A badge beside each listing in the game's Party Finder with an open recruitment you can see. Hover it for the open spots.");
        UiKit.Hint("Sends the listings you browse to pfsear.ch: their IDs, recruiters and home worlds. Off, it sends none.");
        if (mark && this.listingBrowser.Error is { } lookupError)
        {
            UiText.Warning($"Couldn't look the listings up: {lookupError}");
        }

        UiKit.Section("Friend List");
        var markFriends = this.config.MarkListedFriends;
        if (ImGui.Checkbox("Mark who's on my pfsear.ch friend list", ref markFriends))
        {
            this.config.MarkListedFriends = markFriends;
            this.saveConfig();
        }

        UiKit.Hint("A badge beside each of them in the game's Friend List. Nothing about your friends is sent for it.");

        UiKit.Section("Compact panel");
        var companion = this.config.ShowNextToPartyFinder;
        if (ImGui.Checkbox("Show it next to my party's Party Finder windows", ref companion))
        {
            this.config.ShowNextToPartyFinder = companion;
            this.saveConfig();
        }

        UiKit.Tooltip("A compact pfsear.ch panel beside Recruitment Criteria, or your party's listing's details, while either is open.");

        var detached = this.config.DetachedPanel;
        if (ImGui.Checkbox("Detach it: keep it open wherever I drag it", ref detached))
        {
            this.config.DetachedPanel = detached;
            this.saveConfig();
        }

        UiKit.Tooltip("The panel stays open on its own, Party Finder windows or not, with a button to open\n"
                      + "Recruitment Criteria (or your listing). Closing it puts it back beside the Party Finder windows.");
        UiKit.Hint("Also the button in the panel's title bar, or /pfsearch panel.");
    }

    private static void Label(string text)
    {
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(text);
        ImGui.SameLine(LabelWidth);
    }

    /// <summary>pfsear.ch or test.pfsear.ch.</summary>
    private void DrawServer()
    {
        var apiOverridden = !string.IsNullOrWhiteSpace(this.config.BaseUrl);
        Label("Server");
        using (ImRaii.Disabled(apiOverridden))
        {
            var first = true;
            foreach (var server in Enum.GetValues<TenebrisServer>())
            {
                if (!first)
                {
                    ImGui.SameLine(0, 16 * UiKit.Scale);
                }

                first = false;
                if (ImGui.RadioButton(TenebrisServers.Name(server), this.config.Server == server) && this.config.Server != server)
                {
                    this.config.Server = server;
                    this.SettingsChanged();
                }

                if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                {
                    ImGui.SetTooltip(TenebrisServers.Url(server) + "\nEach server has its own plugin tokens: create one there for the server you pick.");
                }
            }
        }

        if (this.config.HasUrlOverride)
        {
            using var indent = ImRaii.PushIndent(LabelWidth, false);
            Warning($"Overridden (debug): API at {this.config.GetApiUrl()}, website at {this.config.GetWebsiteUrl()}.");
        }
    }

    /// <summary>The debug overrides of the server's URLs.</summary>
    private void DrawUrlOverrides()
    {
        if (!ImGui.TreeNode("Override URLs (debug)###urlOverride"))
        {
            return;
        }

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

        UiKit.Tooltip("Where the game reaches pfsear.ch instead of the server picked above, e.g. http://localhost:8124. Leave empty to use the server.");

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
        ImGui.TreePop();
    }

    private void SettingsChanged()
    {
        this.saveConfig();
        this.session.OnSettingsChanged();
    }

    // ---- Debug -----------------------------------------------------------------------------------------------------

    private void DrawDebug()
    {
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

        ImGui.SameLine();
        if (ImGui.Button("Dump Friend List rows"))
        {
            foreach (var line in this.DumpFriendListRows?.Invoke() ?? [])
            {
                this.callbackLogger.Add(line);
            }
        }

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

    // ---- Helpers ---------------------------------------------------------------------------------------------------

    private static void Error(string message) => UiText.Error(message);

    private static void Warning(string message) => UiText.Warning(message);

    private static string FormatAgo(DateTimeOffset at) => UiText.Ago(at);
}
