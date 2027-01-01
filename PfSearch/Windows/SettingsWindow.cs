using System;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Components;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using Dalamud.Utility;
using PfSearch.Core.Api;
using PfSearch.Core.Reconciliation;
using PfSearch.Core.Ui;
using PfSearch.Services;

namespace PfSearch.Windows;

/// <summary>What's set once and rarely changed, a tab for each: the connection, how the plugin behaves, and what it adds in game.</summary>
internal sealed class SettingsWindow : Window
{
    private readonly Configuration config;
    private readonly Action saveConfig;
    private readonly PfSearchSession session;
    private readonly RecruitmentPanels panels;
    private readonly ConnectPanel connect;
    private readonly ListingBrowser listingBrowser;

    // The token being typed, used once it's done.
    private string? typedToken;

    public SettingsWindow(Configuration config, Action saveConfig, PfSearchSession session, RecruitmentPanels panels, ConnectPanel connect, ListingBrowser listingBrowser)
        : base("pfsear.ch settings###TenebrisSettings")
    {
        this.config = config;
        this.saveConfig = saveConfig;
        this.session = session;
        this.panels = panels;
        this.connect = connect;
        this.listingBrowser = listingBrowser;
        this.Size = new Vector2(500, 400);
        this.SizeCondition = ImGuiCond.FirstUseEver;
        this.SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(440, 280),
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
        };
    }

    /// <summary>Opens the debug window.</summary>
    public Action? OpenDebug { get; set; }

    private static float LabelWidth => 110 * UiKit.Scale;

    public void Show()
    {
        this.IsOpen = true;
        this.BringToFront();
    }

    public override void Draw()
    {
        using var tabs = ImRaii.TabBar("##settings");
        if (!tabs.Success)
        {
            return;
        }

        DrawTab("Connection", () => this.DrawConnection(this.session.GetSnapshot()));
        DrawTab("Behaviour", this.DrawBehaviour);
        DrawTab("In game", this.DrawInGame);
    }

    private static void DrawTab(string label, Action body)
    {
        using var tab = ImRaii.TabItem(label);
        if (!tab.Success)
        {
            return;
        }

        using var child = ImRaii.Child("##tabBody");
        if (child.Success)
        {
            body();
        }
    }

    private void DrawConnection(SessionSnapshot snapshot)
    {
        ImGui.Spacing();
        this.DrawOverrideWarning();
        if (this.config.GetConnection().IsInsecure)
        {
            UiText.Warning("That URL is plain http: your token would be sent unencrypted.");
        }

        if (!this.config.GetConnection().HasToken || snapshot.TokenRejected || this.connect.Status.WaitingAt != null)
        {
            if (snapshot.TokenRejected)
            {
                UiText.Error("pfsear.ch doesn't accept the plugin's token any more: it was revoked, or isn't from there.");
            }
            else
            {
                UiText.Wrapped(UiKit.Grey, "Connect your pfsear.ch account to run recruitments from the game, and to use your saved parties, friend list and blacklist.");
            }

            this.connect.Draw();
        }
        else
        {
            this.DrawConnected(snapshot);
        }

        ImGui.Spacing();
        using (var other = ImRaii.TreeNode("Connect with a token instead"))
        {
            if (other.Success)
            {
                this.DrawToken();
            }
        }

        UiKit.Section("Troubleshooting");
        if (ImGui.Button("Open the debug window"))
        {
            this.OpenDebug?.Invoke();
        }

        ImGui.SameLine();
        ImGui.TextDisabled("Logs, dumps and URL overrides.");
    }

    /// <summary>Who the plugin is connected as, or why that can't be told.</summary>
    private void DrawConnected(SessionSnapshot snapshot)
    {
        if (snapshot.Me != null)
        {
            UiKit.Icon(FontAwesomeIcon.Check, UiKit.Green);
            ImGui.SameLine();
            ImGui.TextColored(UiKit.Green, $"Connected as {snapshot.Me.User.Describe()}");
            if (snapshot.Me.Characters.Count > 0)
            {
                UiText.Wrapped(UiKit.Grey, "Characters: " + string.Join(", ", snapshot.Me.Characters.Select(c => c.NameWithWorld)));
            }
        }
        else if (snapshot.MeBusy)
        {
            ImGui.TextDisabled("Checking…");
        }
        else if (snapshot.MeError != null)
        {
            UiText.Error(snapshot.MeError);
            if (ImGui.Button("Try again"))
            {
                this.session.TestConnection();
            }

            ImGui.SameLine();
        }
        else
        {
            this.session.EnsureMe();
        }

        this.connect.DrawDisconnect();
        this.connect.DrawError();
    }

    /// <summary>For when the browser can't get back to the game: a token made on the website.</summary>
    private void DrawToken()
    {
        Label("Plugin token");
        var token = this.typedToken ?? this.config.Token;
        ImGui.SetNextItemWidth(220 * UiKit.Scale);
        if (ImGui.InputText("##token", ref token, 512, ImGuiInputTextFlags.Password))
        {
            this.typedToken = token;
        }

        if (ImGui.IsItemDeactivated())
        {
            this.typedToken = null;
        }

        if (ImGui.IsItemDeactivatedAfterEdit())
        {
            this.config.Token = token.Trim();
            this.saveConfig();
            this.session.OnAccountChanged();
        }

        UiKit.Tooltip("Create it in pfsear.ch under Settings → Dalamud plugin. It's shown only once.");
        ImGui.SameLine();
        if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.ExternalLinkAlt, "Create one"))
        {
            Util.OpenLink(WebsiteLinks.PluginTokens(this.config.GetWebsiteUrl()));
        }
    }

    private void DrawBehaviour()
    {
        UiKit.Section("Applying to Party Finder");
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

        UiKit.Section("Recruitment");
        this.panels.DrawBackgroundChecksToggle("Auto-refresh within");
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

        this.panels.DrawPartyChangesToggle("Update pfsear.ch when someone joins or leaves my party");

        var closeWhenFull = this.config.CloseWhenPartyFull;
        if (ImGui.Checkbox("Close it once my party is full", ref closeWhenFull))
        {
            this.config.CloseWhenPartyFull = closeWhenFull;
            this.saveConfig();
        }

        UiKit.Tooltip($"After the party has been at {FullPartyRule.FullParty} for {FullPartyRule.Settle.TotalSeconds:0} s; it tells you. You can open it again for 3 hours.");

        UiKit.Section("Tell me about registrations and needed changes");
        var toast = this.config.NotifyToast;
        if (ImGui.Checkbox("With a toast", ref toast))
        {
            this.config.NotifyToast = toast;
            this.saveConfig();
        }

        ImGui.SameLine(0, 16 * UiKit.Scale);
        var chat = this.config.NotifyChat;
        if (ImGui.Checkbox("In my chat log", ref chat))
        {
            this.config.NotifyChat = chat;
            this.saveConfig();
        }

        if (!this.config.BackgroundChecks && (toast || chat))
        {
            UiText.Wrapped(UiKit.Orange, "Auto-refresh is off, so you only hear about registrations when you open a pfsear.ch window or press Refresh.");
        }
    }

    private void DrawInGame()
    {
        UiKit.Section("Marks in the game's lists");
        var mark = this.config.MarkRecruitingListings;
        if (ImGui.Checkbox("Party Finder: listings recruiting on pfsear.ch", ref mark))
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

        var markFriends = this.config.MarkListedFriends;
        if (ImGui.Checkbox("Friend List: who's on my pfsear.ch friend list", ref markFriends))
        {
            this.config.MarkListedFriends = markFriends;
            this.saveConfig();
        }

        UiKit.Tooltip("A badge beside each of them in the game's Friend List. Nothing about your friends is sent for it.\nClick a badge to change your note on them and their groups. Right-click someone there to add or remove them.");
        using (ImRaii.PushIndent(ImGui.GetFrameHeight() + ImGui.GetStyle().ItemInnerSpacing.X, false))
        using (ImRaii.Disabled(!markFriends))
        {
            var hint = this.config.ShowFriendBadgeHint;
            if (ImGui.Checkbox("Say in the badge's tooltip that it can be clicked", ref hint))
            {
                this.config.ShowFriendBadgeHint = hint;
                this.saveConfig();
            }
        }

        UiKit.Section("Compact panel");
        var companion = this.config.ShowNextToPartyFinder;
        if (ImGui.Checkbox("Show it next to my party's Party Finder windows", ref companion))
        {
            this.config.ShowNextToPartyFinder = companion;
            this.saveConfig();
        }

        UiKit.Tooltip("A compact pfsear.ch panel beside Recruitment Criteria, or your party's listing's details, while either is open.");

        var detached = this.config.DetachedPanel;
        if (ImGui.Checkbox("Detach it, and keep it open wherever I drag it", ref detached))
        {
            this.config.DetachedPanel = detached;
            this.saveConfig();
        }

        UiKit.Tooltip("The panel stays open on its own, Party Finder windows or not, with a button to open\n"
                      + "Recruitment Criteria (or your listing). Closing it puts it back beside the Party Finder windows.\n"
                      + "Also the button in the panel's title bar, or /pfsearch panel.");
    }

    private static void Label(string text)
    {
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(text);
        ImGui.SameLine(LabelWidth);
    }

    /// <summary>Warns while a debug override replaces pfsear.ch.</summary>
    private void DrawOverrideWarning()
    {
        if (this.config.HasUrlOverride)
        {
            UiText.Warning($"Overridden (debug): API at {this.config.GetApiUrl()}, website at {this.config.GetWebsiteUrl()}.");
        }
    }

    private void SettingsChanged()
    {
        this.saveConfig();
        this.session.OnSettingsChanged();
    }
}
