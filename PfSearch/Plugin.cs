using System;
using System.IO;
using Dalamud.Game.Command;
using Dalamud.Interface;
using Dalamud.Interface.ImGuiNotification;
using Dalamud.Interface.ManagedFontAtlas;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Newtonsoft.Json;
using PfSearch.Core.Drafting;
using PfSearch.Core.Model;
using PfSearch.Game;
using PfSearch.Services;
using PfSearch.Windows;

namespace PfSearch;

/// <summary>
/// pfsear.ch: keeps the leader's Party Finder listing in line with their open pfsear.ch recruitment.
/// </summary>
/// <remarks>
/// Policy line this design keeps to: the poll (in the background only when the leader turned that on) and closing a
/// recruitment once the party filled up only ever talk to pfsear.ch over HTTP; every game-affecting
/// action (ending/posting/editing the listing) happens only as the direct result of the leader pressing
/// "Apply to Party Finder", and only writes slot settings the game's own Recruitment Criteria window can produce.
/// "Open Recruitment Criteria" only opens the Party Finder's own windows, also only on the player's click.
/// </remarks>
public sealed class Plugin : IDalamudPlugin
{
    private const string CommandName = "/pfsearch";

    private readonly IDalamudPluginInterface pluginInterface;
    private readonly ICommandManager commandManager;
    private readonly IFramework framework;
    private readonly Configuration config;
    private readonly WindowSystem windowSystem = new("PfSearchCompanion");
    private readonly NotificationService notifications;
    private readonly PfSearchSession session;
    private readonly ListingTracker tracker;
    private readonly PartyFinderApplier applier;
    private readonly PfCallbackLogger callbackLogger;
    private readonly MainWindow mainWindow;
    private readonly RecruitmentPanels panels;
    private readonly PartyFinderCompanionWindow companionWindow;
    private readonly PeopleWindow peopleWindow;
    private readonly SettingsWindow settingsWindow;
    private readonly DebugWindow debugWindow;
    private readonly ListImportSession listImport;
    private readonly ShareableCharacterSearch shareable;
    private readonly HistoryLoader history;
    private readonly FriendListMenu friendListMenu;
    private readonly FriendListMarker friendListMarker;
    private readonly OpenRecruitmentWindow openRecruitmentWindow;
    private readonly GameSync gameSync;
    private readonly PartyFinderOpener partyFinderOpener;
    private readonly ListingCapture listingCapture;
    private readonly CriteriaWatcher criteriaWatcher;
    private readonly OwnListingWatcher ownListing;
    private readonly ListingBrowser listingBrowser;
    private readonly ListingIndicator listingIndicator;
    private readonly FullPartyCloser fullPartyCloser;
    private readonly PartyChangeSync partyChanges;
    private readonly ListingReporter listingReporter;
    private readonly IChatGui chatGui;
    private readonly IFontHandle titleFont;
    private readonly AccountConnection account;

    public Plugin(
        IDalamudPluginInterface pluginInterface,
        ICommandManager commandManager,
        IFramework framework,
        IPluginLog log,
        IPartyList partyList,
        IPlayerState playerState,
        ICondition condition,
        IGameGui gameGui,
        IChatGui chatGui,
        INotificationManager notificationManager,
        IAddonLifecycle addonLifecycle,
        IGameInteropProvider gameInterop,
        IDataManager dataManager,
        IPartyFinderGui partyFinderGui,
        ITextureProvider textureProvider,
        IContextMenu contextMenu)
    {
        this.pluginInterface = pluginInterface;
        this.commandManager = commandManager;
        this.framework = framework;

        this.config = pluginInterface.GetPluginConfig() as Configuration ?? FromTenebris(pluginInterface, log) ?? new Configuration();
        if (this.config.Migrate())
        {
            pluginInterface.SavePluginConfig(this.config);
        }

        var version = pluginInterface.Manifest.AssemblyVersion.ToString();

        this.notifications = new NotificationService(notificationManager, chatGui, this.config);
        this.session = new PfSearchSession(this.config, log, this.notifications, version);

        var partyProvider = new PartySnapshotProvider(partyList, playerState, dataManager);
        var gameData = new GameLookups(dataManager);
        this.ownListing = new OwnListingWatcher(partyFinderGui, addonLifecycle, playerState, log);
        var listingReader = new ListingReader(gameData, this.ownListing);
        this.listingCapture = new ListingCapture(partyFinderGui, partyProvider, addonLifecycle, gameGui, gameData, log);
        this.criteriaWatcher = new CriteriaWatcher(addonLifecycle, gameGui, listingReader, log);
        var jobPicks = new JobPicks();
        this.tracker = new ListingTracker(this.session, partyProvider, listingReader, this.criteriaWatcher, this.listingCapture, gameGui, jobPicks, this.notifications);
        this.fullPartyCloser = new FullPartyCloser(this.config, this.session, this.tracker, partyProvider, condition);
        this.applier = new PartyFinderApplier(
            framework,
            gameGui,
            condition,
            log,
            this.config,
            gameData,
            () =>
            {
                this.tracker.Update(force: true);
                return this.tracker.Current is { } view ? new ApplyContext(view.Recruitment, view.Party, view.Result) : null;
            },
            _ => this.tracker.Update(force: true));
        this.callbackLogger = new PfCallbackLogger(addonLifecycle, gameInterop, log);
        this.partyFinderOpener = new PartyFinderOpener(framework, gameGui, condition, log, partyProvider, this.listingCapture, () => this.applier.IsBusy);

        this.chatGui = chatGui;
        this.gameSync = new GameSync(this.session, this.tracker, partyProvider, listingReader, this.listingCapture, this.criteriaWatcher, jobPicks);
        this.partyChanges = new PartyChangeSync(this.config, this.session, this.tracker, this.gameSync, this.applier, condition, this.notifications, log);
        this.listingReporter = new ListingReporter(this.session, this.tracker, this.partyChanges, condition);
        var icons = new JobIconRenderer(textureProvider, dataManager);
        this.listingBrowser = new ListingBrowser(partyFinderGui, this.config, this.session, log);
        this.listingIndicator = new ListingIndicator(this.config, this.listingBrowser, icons, gameGui, log);
        var draftFactory = new DraftFactory(this.gameSync, partyProvider, listingReader, this.listingCapture, this.criteriaWatcher);
        this.shareable = new ShareableCharacterSearch(this.config, log, this.session.Api);
        this.titleFont = pluginInterface.UiBuilder.FontAtlas.NewDelegateFontHandle(e => e.OnPreBuild(toolkit => toolkit.AddDalamudDefaultFont(UiBuilder.DefaultFontSizePx * 1.3f, null)));
        this.listImport = new ListImportSession(this.config, log, this.session.Api);
        var friendListReader = new FriendListReader(playerState, gameData);
        var friendPicker = new FriendPicker(this.config, this.SaveConfig, this.session, this.listImport, friendListReader, icons);
        var holdForm = new HoldForm(friendPicker, icons);
        this.openRecruitmentWindow = new OpenRecruitmentWindow(this.config, this.session, icons, draftFactory, this.shareable, holdForm, new DutyPicker(gameData), this.titleFont);
        var quickHolds = new QuickHolds(this.session, icons);
        var friendNotes = new FriendNotes(this.listImport);
        var panels = this.panels = new RecruitmentPanels(this.config, this.SaveConfig, this.session, this.tracker, this.gameSync, this.partyChanges, this.partyFinderOpener, this.applier, draftFactory, this.openRecruitmentWindow, icons, holdForm, quickHolds, this.shareable, friendNotes, this.titleFont);
        this.openRecruitmentWindow.SetBackgroundChecks = panels.SetBackgroundChecks;
        var picked = this.session.Picked!;
        var pickedPanels = new RecruitmentPanels(this.config, this.SaveConfig, picked, this.tracker, this.gameSync, this.partyChanges, this.partyFinderOpener, this.applier, draftFactory, this.openRecruitmentWindow, icons, holdForm, new QuickHolds(picked, icons), this.shareable, friendNotes, this.titleFont);
        this.account = new AccountConnection(this.config, this.SaveConfig, this.session, framework, log);
        var connect = new ConnectPanel(this.config, this.account);
        this.mainWindow = new MainWindow(
            this.config,
            this.SaveConfig,
            this.session,
            this.tracker,
            this.applier,
            partyProvider,
            panels,
            pickedPanels,
            connect);
        this.windowSystem.AddWindow(this.mainWindow);
        this.windowSystem.AddWindow(this.openRecruitmentWindow);
        this.companionWindow = new PartyFinderCompanionWindow(this.config, this.SaveConfig, this.session, panels, gameGui, addonLifecycle, this.listingCapture, new SavedPartyListingWriter(gameGui, partyProvider, this.config), () =>
        {
            this.mainWindow.IsOpen = true;
            this.mainWindow.BringToFront();
        });
        this.windowSystem.AddWindow(this.companionWindow);
        this.peopleWindow = new PeopleWindow(
            this.config,
            connect,
            new SavedPartiesPanel(this.config, this.session, icons, partyProvider),
            new CharacterListsPanel(this.config, this.session, this.listImport, friendListReader, new BlacklistReader(playerState)));
        this.windowSystem.AddWindow(this.peopleWindow);
        var friendListRows = new FriendListRows(gameGui, gameData);
        this.friendListMenu = new FriendListMenu(this.config, this.listImport, this.notifications, contextMenu, gameData, log);
        var friendNoteWindow = new FriendNoteWindow(this.config, this.listImport);
        this.windowSystem.AddWindow(friendNoteWindow);
        this.friendListMarker = new FriendListMarker(this.config, this.listImport, this.friendListMenu, friendListRows, friendNoteWindow, log);
        this.debugWindow = new DebugWindow(
            this.config,
            this.SaveConfig,
            this.session,
            this.tracker,
            this.callbackLogger,
            gameGui,
            condition,
            partyProvider,
            this.gameSync,
            this.listingCapture,
            draftFactory,
            this.listingBrowser,
            friendListRows);
        this.windowSystem.AddWindow(this.debugWindow);
        this.settingsWindow = new SettingsWindow(this.config, this.SaveConfig, this.session, panels, connect, this.listingBrowser) { OpenDebug = this.debugWindow.Show };
        this.windowSystem.AddWindow(this.settingsWindow);
        this.mainWindow.OpenSettings = this.settingsWindow.Show;
        var recruitmentsWindow = new RecruitmentsWindow(this.config, connect, this.session, panels, () =>
        {
            this.mainWindow.IsOpen = true;
            this.mainWindow.BringToFront();
        });
        this.windowSystem.AddWindow(recruitmentsWindow);
        this.mainWindow.OpenRecruitments = recruitmentsWindow.Show;
        this.history = new HistoryLoader(this.config, log, this.session.Api);
        var historyWindow = new HistoryWindow(this.config, connect, this.session, this.history);
        this.windowSystem.AddWindow(historyWindow);
        this.mainWindow.OpenHistory = historyWindow.Show;
        this.mainWindow.OpenPeople = this.peopleWindow.Show;
        this.openRecruitmentWindow.OpenMainWindow = () =>
        {
            this.mainWindow.IsOpen = true;
            this.mainWindow.BringToFront();
        };
        this.openRecruitmentWindow.OpenSavedParties = this.peopleWindow.ShowParties;
        this.companionWindow.OpenSavedParties = this.peopleWindow.ShowParties;

        commandManager.AddHandler(CommandName, new CommandInfo(this.OnCommand)
        {
            HelpMessage = "Open the pfsear.ch window (your open recruitment and Party Finder reservations). "
                          + "\"/pfsearch sync\" updates pfsear.ch from your listing and party as they are in game. "
                          + "\"/pfsearch settings\" opens the settings. "
                          + "\"/pfsearch parties\" opens your saved parties. "
                          + "\"/pfsearch friends\" and \"/pfsearch blacklist\" add characters from that list in the game to yours on pfsear.ch. "
                          + "\"/pfsearch panel\" detaches the compact panel from the Party Finder windows, or puts it back. "
                          + "\"/pfsearch callin\" shows who \"Call everyone in\" would message, to confirm. "
                          + "\"/pfsearch debug\" opens the debug window.",
        });

        pluginInterface.UiBuilder.Draw += this.listingIndicator.Draw;
        pluginInterface.UiBuilder.Draw += this.friendListMarker.Draw;
        pluginInterface.UiBuilder.Draw += this.windowSystem.Draw;
        pluginInterface.UiBuilder.OpenMainUi += this.mainWindow.Toggle;
        pluginInterface.UiBuilder.OpenConfigUi += this.settingsWindow.Toggle;
        framework.Update += this.OnFrameworkUpdate;
    }

    public void Dispose()
    {
        this.framework.Update -= this.OnFrameworkUpdate;
        this.pluginInterface.UiBuilder.Draw -= this.listingIndicator.Draw;
        this.pluginInterface.UiBuilder.Draw -= this.friendListMarker.Draw;
        this.pluginInterface.UiBuilder.Draw -= this.windowSystem.Draw;
        this.pluginInterface.UiBuilder.OpenMainUi -= this.mainWindow.Toggle;
        this.pluginInterface.UiBuilder.OpenConfigUi -= this.settingsWindow.Toggle;
        this.commandManager.RemoveHandler(CommandName);

        this.windowSystem.RemoveAllWindows();
        this.callbackLogger.Dispose();
        this.companionWindow.Dispose();
        this.partyFinderOpener.Dispose();
        this.listingBrowser.Dispose();
        this.listingCapture.Dispose();
        this.ownListing.Dispose();
        this.criteriaWatcher.Dispose();
        this.applier.Dispose();
        this.friendListMenu.Dispose();
        this.listImport.Dispose();
        this.shareable.Dispose();
        this.history.Dispose();
        this.account.Dispose();
        this.session.Dispose();
        this.titleFont.Dispose();
    }

    /// <summary>The settings the plugin had while it was called Tenebris (its InternalName then), read once on the first start as pfsear.ch.</summary>
    private static Configuration? FromTenebris(IDalamudPluginInterface pluginInterface, IPluginLog log)
    {
        var file = Path.Combine(pluginInterface.ConfigFile.DirectoryName!, "Tenebris.json");
        if (!File.Exists(file))
        {
            return null;
        }

        try
        {
            var config = JsonConvert.DeserializeObject<Configuration>(File.ReadAllText(file), new JsonSerializerSettings { TypeNameHandling = TypeNameHandling.None });
            if (config != null)
            {
                pluginInterface.SavePluginConfig(config);
                log.Information($"Took over the settings of the Tenebris plugin from {file}.");
            }

            return config;
        }
        catch (Exception e) when (e is IOException or JsonException)
        {
            log.Warning(e, $"Couldn't read the Tenebris plugin's settings from {file}");
            return null;
        }
    }

    private void OnCommand(string command, string args)
    {
        if (string.Equals(args.Trim(), "sync", StringComparison.OrdinalIgnoreCase))
        {
            // The leader typed it: the same manual sync as the window's button.
            var start = this.gameSync.Start((outcome, ok) =>
                this.notifications.Enqueue("Update pfsear.ch from the game", outcome, ok ? NotificationType.Success : NotificationType.Warning));
            if (start.Losses is { } losses)
            {
                this.session.ShowPartys();
                this.mainWindow.IsOpen = true;
                this.panels.AskToSync(losses);
                this.chatGui.Print("Updating pfsear.ch would take open slots away: confirm it in the window.", "pfsear.ch");
            }
            else if (start.Refusal is { } why)
            {
                this.chatGui.PrintError($"Can't update pfsear.ch from the game: {why}", "pfsear.ch");
            }
            else
            {
                this.chatGui.Print("Updating pfsear.ch from the game…", "pfsear.ch");
            }

            return;
        }

        if (string.Equals(args.Trim(), "settings", StringComparison.OrdinalIgnoreCase))
        {
            this.settingsWindow.Show();
            return;
        }

        if (string.Equals(args.Trim(), "debug", StringComparison.OrdinalIgnoreCase))
        {
            this.debugWindow.Show();
            return;
        }

        if (string.Equals(args.Trim(), "parties", StringComparison.OrdinalIgnoreCase))
        {
            this.peopleWindow.ShowParties();
            return;
        }

        if (string.Equals(args.Trim(), "friends", StringComparison.OrdinalIgnoreCase))
        {
            this.peopleWindow.ShowList(CharacterList.Friends);
            return;
        }

        if (string.Equals(args.Trim(), "blacklist", StringComparison.OrdinalIgnoreCase))
        {
            this.peopleWindow.ShowList(CharacterList.Blacklist);
            return;
        }

        if (string.Equals(args.Trim(), "panel", StringComparison.OrdinalIgnoreCase))
        {
            if (!this.config.GetConnection().IsComplete)
            {
                this.chatGui.PrintError("Connect the plugin to pfsear.ch first (/pfsearch settings).", "pfsear.ch");
                return;
            }

            this.companionWindow.SetDetached(!this.config.DetachedPanel);
            return;
        }

        if (string.Equals(args.Trim(), "callin", StringComparison.OrdinalIgnoreCase))
        {
            // Nothing is sent from here: the window lists who'd be called and waits for the leader's confirmation.
            if (this.session.GetPartyRecruitment().State != RecruitmentState.Open)
            {
                this.chatGui.PrintError("None of your open recruitments on pfsear.ch is for this party.", "pfsear.ch");
                return;
            }

            this.mainWindow.IsOpen = true;
            this.mainWindow.RequestCallIn();
            return;
        }

        this.mainWindow.Toggle();
    }

    private void OnFrameworkUpdate(IFramework framework)
    {
        this.ownListing.Update();
        this.tracker.Update();
        this.partyChanges.Update();
        this.listingReporter.Update();
        this.fullPartyCloser.Update();
        this.listingBrowser.Update();
        this.friendListMenu.Update();
        this.notifications.Drain();
    }

    private void SaveConfig() => this.pluginInterface.SavePluginConfig(this.config);
}
