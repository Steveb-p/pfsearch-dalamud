using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using PfSearch.Core.Drafting;
using PfSearch.Core.Jobs;
using PfSearch.Core.Model;
using PfSearch.Core.Reconciliation;

namespace PfSearch.Game;

internal enum ApplyState
{
    Idle,
    Running,
    Succeeded,

    /// <summary>Stopped on purpose; the leader has to do or check something in-game.</summary>
    NeedsLeader,
    Failed,
}

/// <summary>The recruitment, party and desired slots, computed on the framework thread at the moment they're used.</summary>
internal sealed record ApplyContext(Recruitment Recruitment, PartySnapshot Party, ReconcileResult Result);

/// <summary>
/// Brings the Party Finder listing in line with the desired slots by driving the game's own windows, as the leader
/// would by hand. Runs only when the leader presses "Apply to Party Finder"; nothing here is ever triggered by a poll.
/// </summary>
/// <remarks>
/// <para>Flow (every step checks its precondition and stops with a message instead of carrying on blind):</para>
/// <list type="number">
/// <item>Preconditions: logged in, party leader (or solo), not in combat/duty/zoning, no criteria window already open,
/// and the desired slots fit the party at all.</item>
/// <item>Open the Party Finder window and press its Recruit Members button (node 46). With a listing up that opens
/// your listing's details: press Edit (109) — or, in <see cref="ApplyMode.EndThenRepost"/>, End Recruitment (110),
/// wait for the listing to end (confirming a prompt should the game show one), and press Recruit Members again.
/// Without a listing it opens Recruitment Criteria.</item>
/// <item>In Recruitment Criteria: read the game's seating from <c>StoredRecruitmentInfo.MemberContentIds</c>, plan the
/// seats (<see cref="SeatLayoutPlanner"/>), write the masks into <c>StoredRecruitmentInfo.SlotFlags</c>, and call
/// <c>PopulateRecruitmentCriteriaPopup</c> so the window reflects them.</item>
/// <item>Press the window's Recruit Members button (113) by replaying its own click event, re-writing the masks on
/// that same frame (PfPresets found the submit reads them from the agent at that point).</item>
/// <item>Watch the result. A yes/no prompt (e.g. the game's party-composition warning) is left for the leader.</item>
/// </list>
/// <para>Unverified UI facts (ids, argument meanings) live in <see cref="PartyFinderUi"/>.</para>
/// </remarks>
internal sealed class PartyFinderApplier : IDisposable
{
    private readonly IFramework framework;
    private readonly IGameGui gameGui;
    private readonly ICondition condition;
    private readonly IPluginLog log;
    private readonly Configuration config;
    private readonly GameLookups gameData;
    private readonly Func<ApplyContext?> contextProvider;
    private readonly Action<ApplyContext> onApplied;
    private readonly object gate = new();
    private readonly List<string> steps = [];

    private CancellationTokenSource? cts;
    private ApplyState state = ApplyState.Idle;
    private string status = "";

    /// <param name="contextProvider">Called on the framework thread; recomputes the desired slots from the open recruitment and the party.</param>
    /// <param name="onApplied">Called on the framework thread after the listing went up with the given context.</param>
    public PartyFinderApplier(
        IFramework framework,
        IGameGui gameGui,
        ICondition condition,
        IPluginLog log,
        Configuration config,
        GameLookups gameData,
        Func<ApplyContext?> contextProvider,
        Action<ApplyContext> onApplied)
    {
        this.framework = framework;
        this.gameGui = gameGui;
        this.condition = condition;
        this.log = log;
        this.config = config;
        this.gameData = gameData;
        this.contextProvider = contextProvider;
        this.onApplied = onApplied;
    }

    public ApplyState State
    {
        get { lock (this.gate) { return this.state; } }
    }

    public string Status
    {
        get { lock (this.gate) { return this.status; } }
    }

    public bool IsBusy => this.State == ApplyState.Running;

    public IReadOnlyList<string> GetSteps()
    {
        lock (this.gate)
        {
            return this.steps.ToList();
        }
    }

    /// <summary>Starts an apply. Call only from the leader's button press.</summary>
    public void Start()
    {
        lock (this.gate)
        {
            if (this.state == ApplyState.Running)
            {
                return;
            }

            this.state = ApplyState.Running;
            this.status = "Starting…";
            this.steps.Clear();
            this.cts?.Dispose();
            this.cts = new CancellationTokenSource();
        }

        var token = this.cts.Token;
        _ = Task.Run(() => this.RunAsync(token), token);
    }

    public void Cancel() => this.cts?.Cancel();

    public void Dispose()
    {
        this.cts?.Cancel();
        this.cts?.Dispose();
    }

    private async Task RunAsync(CancellationToken ct)
    {
        try
        {
            var pre = await this.framework.RunOnFrameworkThread(this.CheckPreconditions).ConfigureAwait(false);
            if (pre.Error != null)
            {
                this.Finish(ApplyState.Failed, pre.Error);
                return;
            }

            var editing = pre.Recruiting && this.config.ApplyMode == ApplyMode.EditListing;
            this.Step(pre.Recruiting ? "Your listing is up." : "No listing is up; a new one will be posted.");

            if (!await this.OpenPartyFinderAsync(requireDataCenterTab: !pre.Recruiting, ct).ConfigureAwait(false)
                || !await this.WaitAndClickAsync(PartyFinderUi.LookingForGroupAddon, PartyFinderUi.RecruitMembersButtonId, "Party Finder → Recruit Members", ct).ConfigureAwait(false))
            {
                return;
            }

            if (pre.Recruiting)
            {
                // A details window still open from before can take the click while the game reopens it, and drop it.
                await Task.Delay(PartyFinderUi.SettleMs, ct).ConfigureAwait(false);
                if (editing)
                {
                    if (!await this.WaitAndClickAsync(PartyFinderUi.DetailAddon, PartyFinderUi.DetailEditButtonId, "Your listing → Edit", ct).ConfigureAwait(false))
                    {
                        return;
                    }
                }
                else if (!await this.EndListingAsync(ct).ConfigureAwait(false)
                         || !await this.OpenPartyFinderAsync(requireDataCenterTab: true, ct).ConfigureAwait(false)
                         || !await this.WaitAndClickAsync(PartyFinderUi.LookingForGroupAddon, PartyFinderUi.RecruitMembersButtonId, "Party Finder → Recruit Members", ct).ConfigureAwait(false))
                {
                    return;
                }
            }

            if (!await this.WaitForAddonAsync(PartyFinderUi.ConditionAddon, "Recruitment Criteria", ct).ConfigureAwait(false))
            {
                return;
            }

            await Task.Delay(PartyFinderUi.SettleMs, ct).ConfigureAwait(false);

            var write = await this.framework.RunOnFrameworkThread(() => this.WriteSlots(editing, posting: !pre.Recruiting)).ConfigureAwait(false);
            if (write.Error != null)
            {
                this.Finish(ApplyState.Failed, write.Error + " Nothing was submitted; the Recruitment Criteria window is still open.");
                return;
            }

            if (!this.config.AutoSubmit || write.Review != null)
            {
                this.Finish(ApplyState.NeedsLeader,
                    (write.Review is { } review ? review + " Pick the duty there. " : "")
                    + "The slots are written: check the window and press Recruit Members yourself; the plugin compares the listing with the recruitment once it's up.");
                return;
            }

            await this.framework.DelayTicks(2, ct).ConfigureAwait(false);
            if (!await this.WaitForCriteriaAgainAsync(ct).ConfigureAwait(false))
            {
                return;
            }

            var submitError = await this.framework.RunOnFrameworkThread(() => this.Submit(write)).ConfigureAwait(false);
            if (submitError != null)
            {
                var stillOpen = await this.framework.RunOnFrameworkThread(() => GameUi.IsAddonOpen(this.gameGui, PartyFinderUi.ConditionAddon)).ConfigureAwait(false);
                this.Finish(ApplyState.Failed, submitError + (stillOpen ? " The Recruitment Criteria window is still open with the slots written." : " Nothing was submitted."));
                return;
            }

            await this.WatchOutcomeAsync(write, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            this.Finish(ApplyState.Failed, "Cancelled. Whatever window is open stays as it is.");
        }
        catch (Exception e)
        {
            this.log.Error(e, "Apply to Party Finder failed");
            this.Finish(ApplyState.Failed, $"Unexpected error: {e.Message}. Stopped; see /xllog.");
        }
    }

    // ---- Steps -----------------------------------------------------------------------------------------------------

    private sealed record Preconditions(string? Error, bool Recruiting);

    private unsafe Preconditions CheckPreconditions()
    {
        var context = this.contextProvider();
        if (context == null)
        {
            return new Preconditions("No open recruitment loaded, or not logged in.", false);
        }

        if (context.Recruitment.IsClosedAt(DateTimeOffset.UtcNow))
        {
            return new Preconditions("The recruitment is closed in pfsear.ch.", false);
        }

        if (this.condition[ConditionFlag.InCombat] || this.condition[ConditionFlag.BoundByDuty]
            || this.condition[ConditionFlag.BetweenAreas] || this.condition[ConditionFlag.OccupiedInCutSceneEvent])
        {
            return new Preconditions("The Party Finder can't be used right now (combat, duty, zoning or cutscene).", false);
        }

        if (!context.Party.IsLocalPlayerLeader)
        {
            return new Preconditions("Only the party leader can change the Party Finder listing.", false);
        }

        if (GameUi.IsAddonOpen(this.gameGui, PartyFinderUi.ConditionAddon))
        {
            return new Preconditions("The Recruitment Criteria window is already open. Close it (or finish it) first.", false);
        }

        var agent = AgentLookingForGroup.Instance();
        if (agent == null)
        {
            return new Preconditions("The Party Finder agent isn't available.", false);
        }

        // Dry run against an assumed fresh seating, so an impossible layout stops before any window opens.
        var seats = agent->StoredRecruitmentInfo.NumberOfSlotsInMainParty is >= 1 and <= SeatLayoutPlanner.MaxSeats
            ? agent->StoredRecruitmentInfo.NumberOfSlotsInMainParty
            : SeatLayoutPlanner.MaxSeats;
        var partySize = context.Party.Members.Count;
        if (partySize >= seats)
        {
            return new Preconditions("Your party is full; there's nothing to recruit for.", false);
        }

        var dryRun = SeatLayoutPlanner.Plan(context.Result.Slots, seats, Enumerable.Range(0, seats).Select(i => i < partySize).ToList(), partySize);
        if (!dryRun.IsValid)
        {
            return new Preconditions(string.Join(" ", dryRun.Errors), false);
        }

        return new Preconditions(null, GameUi.IsRecruiting());
    }

    /// <summary>
    /// Opens the Party Finder fresh: one that was open already, or still closing after the listing ended, can take the
    /// Recruit Members press with nothing coming up (seen in game), so it's closed first.
    /// </summary>
    private async Task<bool> OpenPartyFinderAsync(bool requireDataCenterTab, CancellationToken ct)
    {
        if (!await this.ClosePartyFinderAsync(ct).ConfigureAwait(false))
        {
            return false;
        }

        var opened = await this.framework.RunOnFrameworkThread(this.ShowPartyFinder).ConfigureAwait(false);

        if (!opened || !await this.WaitForAddonAsync(PartyFinderUi.LookingForGroupAddon, "Party Finder", ct).ConfigureAwait(false))
        {
            if (!opened)
            {
                this.Finish(ApplyState.Failed, "Couldn't open the Party Finder window.");
            }

            return false;
        }

        if (requireDataCenterTab)
        {
            var tab = await this.framework.RunOnFrameworkThread(ReadSearchAreaTab).ConfigureAwait(false);
            if (tab != PartyFinderUi.DataCenterSearchTab)
            {
                // Posting only works from the Data Center tab (PfPresets). Don't flip it behind the leader's back.
                this.Finish(ApplyState.NeedsLeader, "Switch the Party Finder to the Data Center tab, then press Apply again.");
                return false;
            }
        }

        // Its buttons can be there a frame before they take a press.
        await Task.Delay(PartyFinderUi.SettleMs, ct).ConfigureAwait(false);
        return true;
    }

    /// <summary>Closes the Party Finder window, as its close button does, and waits for it to go. True when it's closed.</summary>
    private async Task<bool> ClosePartyFinderAsync(CancellationToken ct)
    {
        if (!await this.framework.RunOnFrameworkThread(this.PartyFinderVisible).ConfigureAwait(false))
        {
            return true;
        }

        if (!await this.framework.RunOnFrameworkThread(GameUi.HidePartyFinder).ConfigureAwait(false))
        {
            this.Finish(ApplyState.Failed, "Couldn't close the Party Finder window to open it again.");
            return false;
        }

        if (!await this.WaitUntilAsync(() => !this.PartyFinderVisible(), "the Party Finder window to close", ct).ConfigureAwait(false))
        {
            return false;
        }

        this.Step("Closed the Party Finder window, to open it again.");
        return true;
    }

    private bool PartyFinderVisible() => this.gameGui.GetAddonByName(PartyFinderUi.LookingForGroupAddon).IsVisible;

    private async Task<bool> EndListingAsync(CancellationToken ct)
    {
        if (!await this.WaitAndClickAsync(PartyFinderUi.DetailAddon, PartyFinderUi.DetailEndButtonId, "Your listing → End Recruitment", ct).ConfigureAwait(false))
        {
            return false;
        }

        // The game ended the listing at once when tried (2026-11-29), with no prompt. Should it ask first, the leader asked
        // for end-and-repost by pressing Apply in this mode, so a yes/no that appears right after the End click is
        // confirmed; its text goes into the step log.
        var deadline = Environment.TickCount64 + PartyFinderUi.WindowTimeoutMs;
        var confirmed = false;
        while (Environment.TickCount64 < deadline)
        {
            ct.ThrowIfCancellationRequested();
            if (!await this.framework.RunOnFrameworkThread(GameUi.IsRecruiting).ConfigureAwait(false))
            {
                this.Step("Listing ended.");

                // The game closes its Party Finder windows as the listing ends; let that finish before reopening them.
                await Task.Delay(PartyFinderUi.SettleMs, ct).ConfigureAwait(false);
                return true;
            }

            if (!confirmed)
            {
                var result = await this.framework.RunOnFrameworkThread(this.TryConfirmYesNo).ConfigureAwait(false);
                if (result.Done)
                {
                    this.Step($"Confirmed: \"{result.Prompt}\"");
                    confirmed = true;
                }
            }

            await Task.Delay(PartyFinderUi.PollStepMs, ct).ConfigureAwait(false);
        }

        this.Finish(ApplyState.Failed, "Pressed End Recruitment, but the listing is still up. Check the game; nothing else was done.");
        return false;
    }

    /// <summary>
    /// Waits for Recruitment Criteria to be ready again before submitting: refreshing it after writing the slots can
    /// set it up anew, and for a moment it isn't there to press.
    /// </summary>
    private async Task<bool> WaitForCriteriaAgainAsync(CancellationToken ct)
    {
        var deadline = Environment.TickCount64 + PartyFinderUi.WindowTimeoutMs;
        var waited = false;
        while (Environment.TickCount64 < deadline)
        {
            ct.ThrowIfCancellationRequested();
            if (await this.framework.RunOnFrameworkThread(() => GameUi.IsAddonOpen(this.gameGui, PartyFinderUi.ConditionAddon)).ConfigureAwait(false))
            {
                if (waited)
                {
                    this.Step("Recruitment Criteria window is back.");
                }

                return true;
            }

            if (!waited)
            {
                this.Step("Recruitment Criteria window went away after the slots were written; waiting for it.");
                waited = true;
            }

            await Task.Delay(PartyFinderUi.PollStepMs, ct).ConfigureAwait(false);
        }

        this.Finish(ApplyState.Failed, "The Recruitment Criteria window closed after the slots were written, so nothing was submitted."
                                       + (this.config.RefreshCriteriaWindowAfterWrite
                                           ? " Refreshing it may be what closes it: untick \"Refresh criteria window after writing\" in the debug window and press Apply again."
                                           : ""));
        return false;
    }

    /// <param name="Review">What the leader has to put right in the window before it's posted.</param>
    /// <param name="Password">The raw password value written (a private listing), or null to leave the game's as it is.</param>
    private sealed record WriteResult(
        string? Error,
        ApplyContext? Context,
        SeatLayoutPlan? Plan,
        string? Review,
        ushort? Password = null);

    /// <param name="posting">No listing was up: the window has whatever was last recruited for, so its duty is checked too.</param>
    private unsafe WriteResult WriteSlots(bool editing, bool posting)
    {
        var addon = GameUi.GetReadyAddon(this.gameGui, PartyFinderUi.ConditionAddon);
        if (addon == null)
        {
            return new WriteResult("The Recruitment Criteria window closed.", null, null, null);
        }

        var agent = AgentLookingForGroup.Instance();
        if (agent == null)
        {
            return new WriteResult("The Party Finder agent isn't available.", null, null, null);
        }

        var context = this.contextProvider();
        if (context == null)
        {
            return new WriteResult("The recruitment or party is no longer available.", null, null, null);
        }

        var info = &agent->StoredRecruitmentInfo;
        if (info->NumberOfGroups > 1)
        {
            return new WriteResult("This is an alliance listing; only normal parties are supported.", null, null, null);
        }

        int seatCount = info->NumberOfSlotsInMainParty;
        if (seatCount is < 1 or > SeatLayoutPlanner.MaxSeats)
        {
            return new WriteResult($"The window reports {seatCount} party seats. Pick the duty first, then press Apply again.", null, null, null);
        }

        // Which seats the game has put party members in. Ignore ids that aren't in the party any more.
        var partyIds = context.Party.ContentIds.Where(id => id != 0).ToHashSet();
        var occupied = new List<bool>();
        for (var i = 0; i < seatCount; i++)
        {
            var id = info->MemberContentIds[i];
            occupied.Add(id != 0 && (partyIds.Count == 0 || partyIds.Contains(id)));
        }

        var plan = SeatLayoutPlanner.Plan(context.Result.Slots, seatCount, occupied, context.Party.Members.Count);
        foreach (var warning in plan.Warnings)
        {
            this.Step("Note: " + warning);
        }

        if (!plan.IsValid)
        {
            return new WriteResult(string.Join(" ", plan.Errors), context, plan, null);
        }

        // Made private while only reserved members are left to join, as ticking Private in this window would. Otherwise
        // private or not is the leader's choice, and a private one gets the recruitment's password.
        ushort? password = null;
        var wantPrivate = context.Result.LetInReserved || PartyFinderUi.DecodePassword(info->Password).IsPrivate;
        if (wantPrivate && context.Recruitment.Password is { } wanted)
        {
            password = PartyFinderUi.EncodePassword(wanted, out var passwordError);
            if (password == null)
            {
                return new WriteResult(passwordError, context, plan, null);
            }
        }
        else if (context.Result.LetInReserved)
        {
            return new WriteResult("Only reserved members are left to join, through a private listing with the recruitment's password, and it has none. "
                                   + "Generate or set one in the pfsear.ch window first.", context, plan, null);
        }

        var before = Enumerable.Range(0, seatCount).Select(i => PartyFinderSlotMask.ToHex(info->SlotFlags[i])).ToList();
        WriteMasks(info, plan);
        if (password is { } raw)
        {
            info->Password = raw;
            this.Step("Private, with the recruitment's password.");
        }

        this.Step($"Seats before: {string.Join(", ", before)}");
        foreach (var seat in plan.Seats)
        {
            this.Step($"Seat {seat.SeatIndex + 1}: {seat.Description}");
        }

        if (this.config.RefreshCriteriaWindowAfterWrite)
        {
            agent->PopulateRecruitmentCriteriaPopup(GameUi.IsRecruiting(), PartyFinderUi.PopulateSecondArgument);
            if (!MasksMatch(info, plan))
            {
                // Populate is documented as agent -> window only. If it changed the agent's masks, our model of
                // the window is wrong: put them back (they're re-asserted at submit anyway) and say so.
                this.Step("Warning: refreshing the window changed the slot masks; rewrote them. Consider turning off \"Refresh criteria window after writing\".");
                WriteMasks(info, plan);
            }

            if (password is { } raw2 && info->Password != raw2)
            {
                this.Step("Warning: refreshing the window changed the password; rewrote it.");
                info->Password = raw2;
            }
        }

        return new WriteResult(null, context, plan, editing ? null : this.DutyToReview(info, context.Recruitment, posting), password);
    }

    private unsafe string? DutyToReview(AgentLookingForGroup.RecruitmentSub* info, Recruitment recruitment, bool posting)
    {
        if (info->SelectedDutyId == 0)
        {
            return "No duty is selected in the Recruitment Criteria window.";
        }

        var dutyType = *((byte*)info + PartyFinderUi.DutyTypeOffset);
        return posting ? ListingDuty.Mismatch(dutyType, info->SelectedDutyId, this.gameData.Duty(dutyType, info->SelectedDutyId).Name, recruitment.Duty) : null;
    }

    private unsafe string? Submit(WriteResult write)
    {
        var addon = GameUi.GetReadyAddon(this.gameGui, PartyFinderUi.ConditionAddon);
        if (addon == null)
        {
            return "The Recruitment Criteria window closed before submitting.";
        }

        var agent = AgentLookingForGroup.Instance();
        if (agent == null || write.Plan == null)
        {
            return "The Party Finder agent isn't available.";
        }

        // Same frame as the click: whatever the window did in between, the submit reads these.
        WriteMasks(&agent->StoredRecruitmentInfo, write.Plan);
        if (write.Password is { } password)
        {
            agent->StoredRecruitmentInfo.Password = password;
        }

        if (PartyFinderUi.ConditionSubmitCallbackValues is { } values)
        {
            this.Step($"Firing Recruitment Criteria callback [{string.Join(", ", values)}].");
            return GameUi.FireIntCallback(addon, values) ? null : "Firing the submit callback failed.";
        }

        this.Step("Pressing Recruit Members.");
        return GameUi.ClickButton(addon, PartyFinderUi.ConditionRecruitButtonId, out var error)
            ? null
            : $"Couldn't press Recruit Members: {error}.";
    }

    private async Task WatchOutcomeAsync(WriteResult write, CancellationToken ct)
    {
        var deadline = Environment.TickCount64 + PartyFinderUi.SubmitOutcomeTimeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            ct.ThrowIfCancellationRequested();
            var outcome = await this.framework.RunOnFrameworkThread(() => this.CheckOutcome(write)).ConfigureAwait(false);

            switch (outcome.Kind)
            {
                case 1:
                    var open = write.Plan!.Seats.Count(s => s.Mask is > 0);
                    var omitted = write.Plan.Seats.Count(s => s.Mask == 0);
                    this.Finish(ApplyState.Succeeded, $"Listing posted: {open} open seat(s), {omitted} omitted.");
                    return;
                case 2:
                    // Typically "cannot carry out the selected objective with this party composition". Not ours to answer.
                    this.Finish(ApplyState.NeedsLeader,
                        $"The game asks: \"{outcome.Text}\" Answer it in-game; once the listing is up, the plugin compares it with the recruitment.");
                    return;
            }

            await Task.Delay(PartyFinderUi.PollStepMs, ct).ConfigureAwait(false);
        }

        var stillOpen = await this.framework.RunOnFrameworkThread(() => GameUi.IsAddonOpen(this.gameGui, PartyFinderUi.ConditionAddon)).ConfigureAwait(false);
        this.Finish(ApplyState.Failed, stillOpen
            ? "Pressed Recruit Members, but the Recruitment Criteria window is still open. Check it in-game."
            : "The window closed, but the listing doesn't look active. Check the Party Finder in-game.");
    }

    // ---- Framework-thread helpers (pointers stay out of the async methods) ----------------------------------------

    private bool ShowPartyFinder() => GameUi.ShowPartyFinder(this.gameGui);

    private static unsafe byte ReadSearchAreaTab()
    {
        var agent = AgentLookingForGroup.Instance();
        return agent == null ? byte.MaxValue : agent->SearchAreaTab;
    }

    private unsafe (bool Done, string Prompt) TryConfirmYesNo()
    {
        var addon = GameUi.GetReadyAddon(this.gameGui, PartyFinderUi.YesNoAddon);
        if (addon == null)
        {
            return (false, "");
        }

        var prompt = GameUi.ReadYesNoPrompt(addon);
        if (GameUi.ClickYes(addon, out var error))
        {
            return (true, prompt);
        }

        this.log.Debug($"[Apply] Yes button not clickable yet: {error}");
        return (false, prompt);
    }

    private (bool Clicked, string Error) TryClick(string addonName, uint buttonId) => GameUi.TryClick(this.gameGui, addonName, buttonId);

    /// <returns>0 nothing yet, 1 listing is up, 2 a yes/no prompt appeared (Text is its prompt).</returns>
    private unsafe (int Kind, string Text) CheckOutcome(WriteResult write)
    {
        var yesNo = GameUi.GetReadyAddon(this.gameGui, PartyFinderUi.YesNoAddon);
        if (yesNo != null)
        {
            return (2, GameUi.ReadYesNoPrompt(yesNo));
        }

        if (!GameUi.IsAddonOpen(this.gameGui, PartyFinderUi.ConditionAddon) && GameUi.IsRecruiting())
        {
            this.onApplied(write.Context!);
            return (1, "");
        }

        return (0, "");
    }

    // ---- Helpers ---------------------------------------------------------------------------------------------------

    internal static unsafe void WriteMasks(AgentLookingForGroup.RecruitmentSub* info, SeatLayoutPlan plan)
    {
        foreach (var seat in plan.Seats)
        {
            if (seat.Mask is { } mask)
            {
                info->SlotFlags[seat.SeatIndex] = mask;
            }
        }
    }

    internal static unsafe bool MasksMatch(AgentLookingForGroup.RecruitmentSub* info, SeatLayoutPlan plan)
        => plan.Seats.All(s => s.Mask is not { } mask || info->SlotFlags[s.SeatIndex] == mask);

    private async Task<bool> WaitForAddonAsync(string addonName, string label, CancellationToken ct)
    {
        if (await this.WaitUntilAsync(() => GameUi.IsAddonOpen(this.gameGui, addonName), $"the {label} window", ct).ConfigureAwait(false))
        {
            this.Step($"{label} window is open.");
            return true;
        }

        return false;
    }

    private async Task<bool> WaitAndClickAsync(string addonName, uint buttonId, string label, CancellationToken ct)
    {
        var deadline = Environment.TickCount64 + PartyFinderUi.WindowTimeoutMs;
        var lastError = "window not open";
        while (Environment.TickCount64 < deadline)
        {
            ct.ThrowIfCancellationRequested();
            var (clicked, error) = await this.framework.RunOnFrameworkThread(() => this.TryClick(addonName, buttonId)).ConfigureAwait(false);

            if (clicked)
            {
                this.Step($"Pressed {label}.");
                await this.framework.DelayTicks(1, ct).ConfigureAwait(false);
                return true;
            }

            lastError = error;
            await Task.Delay(PartyFinderUi.PollStepMs, ct).ConfigureAwait(false);
        }

        this.Finish(ApplyState.Failed, $"Couldn't press {label} ({addonName}): {lastError}. Stopped there.");
        return false;
    }

    private async Task<bool> WaitUntilAsync(Func<bool> predicate, string what, CancellationToken ct)
    {
        var deadline = Environment.TickCount64 + PartyFinderUi.WindowTimeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            ct.ThrowIfCancellationRequested();
            if (await this.framework.RunOnFrameworkThread(predicate).ConfigureAwait(false))
            {
                return true;
            }

            await Task.Delay(PartyFinderUi.PollStepMs, ct).ConfigureAwait(false);
        }

        this.Finish(ApplyState.Failed, $"Timed out waiting for {what}. Stopped there.");
        return false;
    }

    private void Step(string message)
    {
        this.log.Information("[Apply] " + message);
        lock (this.gate)
        {
            this.steps.Add($"{DateTime.Now:HH:mm:ss.fff} {message}");
            this.status = message;
        }
    }

    private void Finish(ApplyState result, string message)
    {
        this.Step(message);
        lock (this.gate)
        {
            this.state = result;
            this.status = message;
        }
    }
}
