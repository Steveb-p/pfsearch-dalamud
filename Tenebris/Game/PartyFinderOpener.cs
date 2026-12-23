using System;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using Tenebris.Core.Ui;

namespace Tenebris.Game;

/// <summary>
/// Opens the party's own Party Finder window when the player presses the button for it: the Party Finder, then its
/// Recruit Members button, as by hand. That brings up Recruitment Criteria (the leader's to edit without a listing up,
/// the party's to view as a member) or, while the leader's listing is up, its details; the plugin reads them as it does
/// whenever they're open. When the Party Finder was open already and pressing the button there brings nothing up, it
/// closes the Party Finder and opens it again, then presses it once more. Runs only from a button press; never submits
/// or edits anything.
/// </summary>
internal sealed class PartyFinderOpener : IDisposable
{
    private static readonly TimeSpan ShortcutRefresh = TimeSpan.FromMilliseconds(250);

    /// <summary>How long a press on a Party Finder that was open already gets before it's reopened.</summary>
    private const int FirstTryMs = 2500;

    private readonly IFramework framework;
    private readonly IGameGui gameGui;
    private readonly ICondition condition;
    private readonly IPluginLog log;
    private readonly PartySnapshotProvider partyProvider;
    private readonly ListingCapture listingCapture;
    private readonly Func<bool> applying;
    private readonly object gate = new();

    private CancellationTokenSource? cts;
    private bool busy;
    private string? error;
    private PartyFinderShortcutKind shortcut;
    private DateTime shortcutReadAt = DateTime.MinValue;

    /// <param name="applying">Whether "Apply to Party Finder" is driving the same windows right now.</param>
    public PartyFinderOpener(
        IFramework framework,
        IGameGui gameGui,
        ICondition condition,
        IPluginLog log,
        PartySnapshotProvider partyProvider,
        ListingCapture listingCapture,
        Func<bool> applying)
    {
        this.framework = framework;
        this.gameGui = gameGui;
        this.condition = condition;
        this.log = log;
        this.partyProvider = partyProvider;
        this.listingCapture = listingCapture;
        this.applying = applying;
    }

    public bool Busy
    {
        get { lock (this.gate) { return this.busy; } }
    }

    /// <summary>Why the last open didn't get there, or null.</summary>
    public string? Error
    {
        get { lock (this.gate) { return this.error; } }
    }

    /// <summary>What the button would open now; <see cref="PartyFinderShortcutKind.None"/> while it's open already. Framework thread.</summary>
    public PartyFinderShortcutKind Shortcut()
    {
        var now = DateTime.UtcNow;
        if (now - this.shortcutReadAt <= ShortcutRefresh)
        {
            return this.shortcut;
        }

        this.shortcutReadAt = now;
        var party = this.partyProvider.Capture();
        this.shortcut = !party.IsLoggedIn
            ? PartyFinderShortcutKind.None
            : PartyFinderShortcut.Choose(
                GameUi.IsAddonOpen(this.gameGui, PartyFinderUi.ConditionAddon),
                GameUi.IsAddonOpen(this.gameGui, PartyFinderUi.DetailAddon) && this.listingCapture.DetailsShowPartyLeadersListing() && this.listingCapture.DetailsMatchParty(),
                party.IsLocalPlayerLeader,
                GameUi.IsRecruiting());
        return this.shortcut;
    }

    /// <summary>Starts opening it. Call only from the player's button press.</summary>
    public void Start()
    {
        lock (this.gate)
        {
            if (this.busy)
            {
                return;
            }

            this.busy = true;
            this.error = null;
            this.cts?.Dispose();
            this.cts = new CancellationTokenSource();
        }

        var token = this.cts.Token;
        _ = Task.Run(() => this.RunAsync(token), token);
    }

    public void Dispose()
    {
        this.cts?.Cancel();
        this.cts?.Dispose();
    }

    private async Task RunAsync(CancellationToken ct)
    {
        string? failure = null;
        try
        {
            var listWasOpen = await this.framework.RunOnFrameworkThread(() => GameUi.IsAddonOpen(this.gameGui, PartyFinderUi.LookingForGroupAddon)).ConfigureAwait(false);
            failure = await this.framework.RunOnFrameworkThread(this.OpenPartyFinder).ConfigureAwait(false)
                      ?? await this.PressRecruitMembersAsync(listWasOpen ? FirstTryMs : PartyFinderUi.WindowTimeoutMs, ct).ConfigureAwait(false);
            if (failure != null && listWasOpen)
            {
                this.log.Information($"[PF open] On the Party Finder that was open already: {failure} Reopening the Party Finder and pressing it again.");
                failure = await this.ReopenPartyFinderAsync(ct).ConfigureAwait(false)
                          ?? await this.PressRecruitMembersAsync(PartyFinderUi.WindowTimeoutMs, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e)
        {
            this.log.Error(e, "Opening the Party Finder failed");
            failure = $"Unexpected error: {e.Message}. See /xllog.";
        }

        lock (this.gate)
        {
            this.busy = false;
            this.error = failure;
        }

        this.shortcutReadAt = DateTime.MinValue;
    }

    /// <returns>Why it can't, or null once the Party Finder is opening (or there's nothing to open).</returns>
    private string? OpenPartyFinder()
    {
        if (this.applying())
        {
            return "Apply to Party Finder is using the Party Finder windows right now.";
        }

        if (this.condition[ConditionFlag.InCombat] || this.condition[ConditionFlag.BoundByDuty]
            || this.condition[ConditionFlag.BetweenAreas] || this.condition[ConditionFlag.OccupiedInCutSceneEvent])
        {
            return "The Party Finder can't be used right now (combat, duty, zoning or cutscene).";
        }

        this.shortcutReadAt = DateTime.MinValue;
        if (this.Shortcut() == PartyFinderShortcutKind.None)
        {
            return null;
        }

        return GameUi.ShowPartyFinder(this.gameGui) ? null : "Couldn't open the Party Finder window.";
    }

    /// <summary>Closes the Party Finder, waits for it to go, and opens it again.</summary>
    /// <returns>Why it couldn't, or null once it's opening again.</returns>
    private async Task<string?> ReopenPartyFinderAsync(CancellationToken ct)
    {
        if (!await this.framework.RunOnFrameworkThread(GameUi.HidePartyFinder).ConfigureAwait(false))
        {
            return "Couldn't close the Party Finder window to open it again.";
        }

        var deadline = Environment.TickCount64 + PartyFinderUi.WindowTimeoutMs;
        while (await this.framework.RunOnFrameworkThread(() => this.gameGui.GetAddonByName(PartyFinderUi.LookingForGroupAddon).IsVisible).ConfigureAwait(false))
        {
            if (Environment.TickCount64 >= deadline)
            {
                return "The Party Finder window didn't close, so it couldn't be opened again.";
            }

            await Task.Delay(PartyFinderUi.PollStepMs, ct).ConfigureAwait(false);
        }

        return await this.framework.RunOnFrameworkThread(() => GameUi.ShowPartyFinder(this.gameGui)).ConfigureAwait(false)
            ? null
            : "Couldn't open the Party Finder window again.";
    }

    /// <returns>Why it didn't open, or null once Recruitment Criteria or the listing's details are open.</returns>
    private async Task<string?> PressRecruitMembersAsync(int timeoutMs, CancellationToken ct)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        var lastError = "window not open";
        var pressed = false;
        while (Environment.TickCount64 < deadline)
        {
            ct.ThrowIfCancellationRequested();
            var opened = await this.framework.RunOnFrameworkThread(this.PartysWindowOpen).ConfigureAwait(false);
            if (opened)
            {
                return null;
            }

            if (!pressed)
            {
                (pressed, lastError) = await this.framework.RunOnFrameworkThread(() =>
                    GameUi.TryClick(this.gameGui, PartyFinderUi.LookingForGroupAddon, PartyFinderUi.RecruitMembersButtonId)).ConfigureAwait(false);
                if (pressed)
                {
                    this.log.Debug("Pressed Party Finder → Recruit Members for the pfsear.ch panel.");
                }
            }

            await Task.Delay(PartyFinderUi.PollStepMs, ct).ConfigureAwait(false);
        }

        return pressed
            ? "Pressed the Party Finder's Recruit Members button, but neither Recruitment Criteria nor your listing opened."
            : $"Couldn't press the Party Finder's Recruit Members button ({lastError}).";
    }

    private bool PartysWindowOpen()
        => GameUi.IsAddonOpen(this.gameGui, PartyFinderUi.ConditionAddon)
           || (GameUi.IsAddonOpen(this.gameGui, PartyFinderUi.DetailAddon) && this.listingCapture.DetailsShowPartyLeadersListing() && this.listingCapture.DetailsMatchParty());
}
