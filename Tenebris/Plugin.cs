using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Tenebris.Game;
using Tenebris.Services;
using Tenebris.Windows;

namespace Tenebris;

/// <summary>
/// Tenebris: keeps the leader's Party Finder listing in line with their open tenebris recruitment.
/// </summary>
/// <remarks>
/// Policy line this design keeps to: the background poll only ever talks to tenebris over HTTP; every game-affecting
/// action (ending/posting/editing the listing) happens only as the direct result of the leader pressing
/// "Apply to Party Finder", and only writes slot settings the game's own Recruitment Criteria window can produce.
/// </remarks>
public sealed class Plugin : IDalamudPlugin
{
    private const string CommandName = "/tenebris";

    private readonly IDalamudPluginInterface pluginInterface;
    private readonly ICommandManager commandManager;
    private readonly IFramework framework;
    private readonly Configuration config;
    private readonly WindowSystem windowSystem = new("Tenebris");
    private readonly NotificationService notifications;
    private readonly TenebrisSession session;
    private readonly ListingTracker tracker;
    private readonly PartyFinderApplier applier;
    private readonly PfCallbackLogger callbackLogger;
    private readonly MainWindow mainWindow;
    private readonly OpenRecruitmentWindow openRecruitmentWindow;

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
        IDataManager dataManager)
    {
        this.pluginInterface = pluginInterface;
        this.commandManager = commandManager;
        this.framework = framework;

        this.config = pluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        var version = pluginInterface.Manifest.AssemblyVersion.ToString();

        this.notifications = new NotificationService(notificationManager, chatGui, this.config);
        this.session = new TenebrisSession(this.config, log, this.notifications, version);

        var partyProvider = new PartySnapshotProvider(partyList, playerState, dataManager);
        this.tracker = new ListingTracker(this.config, this.SaveConfig, this.session, partyProvider, this.notifications, log);
        this.applier = new PartyFinderApplier(
            framework,
            gameGui,
            condition,
            log,
            this.config,
            () =>
            {
                this.tracker.Update(force: true);
                return this.tracker.Current is { } view ? new ApplyContext(view.Recruitment, view.Party, view.Result) : null;
            },
            context => this.tracker.MarkApplied(context.Recruitment, context.Result.Slots));
        this.callbackLogger = new PfCallbackLogger(addonLifecycle, gameInterop, log);

        this.openRecruitmentWindow = new OpenRecruitmentWindow(this.config, this.session);
        this.mainWindow = new MainWindow(
            this.config,
            this.SaveConfig,
            this.session,
            this.tracker,
            this.applier,
            this.callbackLogger,
            gameGui,
            condition,
            partyProvider,
            new ListingReader(dataManager),
            this.openRecruitmentWindow);
        this.windowSystem.AddWindow(this.mainWindow);
        this.windowSystem.AddWindow(this.openRecruitmentWindow);

        commandManager.AddHandler(CommandName, new CommandInfo(this.OnCommand)
        {
            HelpMessage = "Open the Tenebris window (your open recruitment and Party Finder reservations).",
        });

        pluginInterface.UiBuilder.Draw += this.windowSystem.Draw;
        pluginInterface.UiBuilder.OpenMainUi += this.mainWindow.Toggle;
        pluginInterface.UiBuilder.OpenConfigUi += this.mainWindow.Toggle;
        framework.Update += this.OnFrameworkUpdate;
    }

    public void Dispose()
    {
        this.framework.Update -= this.OnFrameworkUpdate;
        this.pluginInterface.UiBuilder.Draw -= this.windowSystem.Draw;
        this.pluginInterface.UiBuilder.OpenMainUi -= this.mainWindow.Toggle;
        this.pluginInterface.UiBuilder.OpenConfigUi -= this.mainWindow.Toggle;
        this.commandManager.RemoveHandler(CommandName);

        this.windowSystem.RemoveAllWindows();
        this.mainWindow.Dispose();
        this.callbackLogger.Dispose();
        this.applier.Dispose();
        this.session.Dispose();
    }

    private void OnCommand(string command, string args) => this.mainWindow.Toggle();

    private void OnFrameworkUpdate(IFramework framework)
    {
        this.tracker.Update();
        this.notifications.Drain();
    }

    private void SaveConfig() => this.pluginInterface.SavePluginConfig(this.config);
}
