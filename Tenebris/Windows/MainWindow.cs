using System;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin.Services;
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

    public MainWindow(
        Configuration config,
        Action saveConfig,
        TenebrisSession session,
        ListingTracker tracker,
        PartyFinderApplier applier,
        PfCallbackLogger callbackLogger,
        IGameGui gameGui,
        ICondition condition)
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
        this.DrawRunPicker(snapshot);

        if (snapshot.Run is { } run && run.Id == this.config.SelectedRunId)
        {
            this.DrawRun(run, snapshot);
            this.DrawRegistrations(run, snapshot);
            this.DrawPartyFinder(run);
        }
        else if (this.config.SelectedRunId != null)
        {
            ImGui.Spacing();
            ImGui.TextDisabled(snapshot.RunError != null ? "" : "Loading the run…");
            if (snapshot.RunError != null)
            {
                Error(snapshot.RunError);
            }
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

    // ---- Run picker ------------------------------------------------------------------------------------------------

    private void DrawRunPicker(SessionSnapshot snapshot)
    {
        if (!ImGui.CollapsingHeader("Run", ImGuiTreeNodeFlags.DefaultOpen))
        {
            return;
        }

        using var indent = ImRaii.PushIndent();
        var configured = this.config.GetConnection().IsComplete;

        var preview = snapshot.Run is { } current && current.Id == this.config.SelectedRunId
            ? current.Title
            : snapshot.Runs?.FirstOrDefault(r => r.Id == this.config.SelectedRunId)?.Title
              ?? (this.config.SelectedRunId is { } id ? $"Run #{id}" : "Pick a run…");

        ImGui.SetNextItemWidth(320 * ImGuiHelpers.GlobalScale);
        using (ImRaii.Disabled(!configured))
        {
            using var combo = ImRaii.Combo("##run", preview);
            if (combo.Success)
            {
                if (snapshot.Runs == null || snapshot.Runs.Count == 0)
                {
                    ImGui.TextDisabled(snapshot.Runs == null ? "Press \"Load my runs\" first." : "No upcoming runs you lead.");
                }
                else
                {
                    foreach (var summary in snapshot.Runs)
                    {
                        var label = $"{summary.Title} — {summary.StartsAt.ToLocalTime():ddd d MMM HH:mm}"
                                    + (summary.PendingCount > 0 ? $" ({summary.PendingCount} pending)" : "")
                                    + $"###run{summary.Id}";
                        if (ImGui.Selectable(label, summary.Id == this.config.SelectedRunId))
                        {
                            this.session.SelectRun(summary.Id);
                            this.saveConfig();
                        }
                    }
                }
            }
        }

        ImGui.SameLine();
        using (ImRaii.Disabled(!configured || snapshot.RunsBusy))
        {
            if (ImGui.Button(snapshot.RunsBusy ? "Loading…" : "Load my runs"))
            {
                this.session.RefreshRuns();
            }
        }

        if (this.config.SelectedRunId != null)
        {
            ImGui.SameLine();
            if (ImGui.Button("Refresh now"))
            {
                this.session.RefreshNow();
            }

            ImGui.SameLine();
            if (ImGui.Button("Deselect"))
            {
                this.session.SelectRun(null);
                this.saveConfig();
            }
        }

        if (!configured)
        {
            ImGui.TextDisabled("Set the URL and token under Settings first.");
        }

        if (snapshot.RunsError != null)
        {
            Error(snapshot.RunsError);
        }

        ImGui.Spacing();
    }

    // ---- Run -------------------------------------------------------------------------------------------------------

    private void DrawRun(Run run, SessionSnapshot snapshot)
    {
        using var indent = ImRaii.PushIndent();
        ImGui.TextUnformatted($"{run.Title}{(run.Duty != null ? " — " + run.Duty.Name : "")}");
        ImGui.TextDisabled($"Starts {run.StartsAt.ToLocalTime():dddd d MMMM HH:mm} · leader {run.Leader.Character.NameWithWorld} · revision {run.Revision}");
        if (run.IsCancelled)
        {
            Error("This run is cancelled.");
        }

        var polled = snapshot.LastPollAt is { } at ? $"checked {FormatAgo(at)}" : "not checked yet";
        var next = snapshot.NextPollAt is { } n && n > DateTimeOffset.UtcNow ? $", next in {(int)(n - DateTimeOffset.UtcNow).TotalSeconds} s" : "";
        ImGui.TextDisabled(polled + next);
        if (snapshot.RunError != null)
        {
            Error(snapshot.RunError);
        }

        var view = this.tracker.Current;
        using var table = ImRaii.Table("##composition", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.SizingStretchProp);
        if (!table.Success)
        {
            return;
        }

        ImGui.TableSetupColumn("Slot", ImGuiTableColumnFlags.WidthFixed, 40 * ImGuiHelpers.GlobalScale);
        ImGui.TableSetupColumn("Accepts");
        ImGui.TableSetupColumn("State");
        ImGui.TableHeadersRow();

        foreach (var slot in run.Slots.OrderBy(s => s.Position))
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

    private void DrawRegistrations(Run run, SessionSnapshot snapshot)
    {
        var pending = run.Registrations.Where(r => r.IsPending).OrderBy(r => r.CreatedAt).ToList();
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

        using var table = ImRaii.Table("##pending", 4, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp);
        if (!table.Success)
        {
            return;
        }

        ImGui.TableSetupColumn("Character");
        ImGui.TableSetupColumn("Slot / job", ImGuiTableColumnFlags.WidthFixed, 90 * ImGuiHelpers.GlobalScale);
        ImGui.TableSetupColumn("Asked", ImGuiTableColumnFlags.WidthFixed, 90 * ImGuiHelpers.GlobalScale);
        ImGui.TableSetupColumn("##actions", ImGuiTableColumnFlags.WidthFixed, 130 * ImGuiHelpers.GlobalScale);

        foreach (var registration in pending)
        {
            using var id = ImRaii.PushId(registration.Id);
            var slotTaken = run.Slots.FirstOrDefault(s => s.Position == registration.Position)?.Accepted != null;
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(registration.Character.NameWithWorld);
            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip($"tenebris user: {registration.User.DisplayName}");
            }

            ImGui.TableNextColumn();
            ImGui.TextUnformatted($"{Reconciler.Label(registration.Position)} / {registration.Job}");
            ImGui.TableNextColumn();
            ImGui.TextDisabled(FormatAgo(registration.CreatedAt));
            ImGui.TableNextColumn();

            var busy = snapshot.BusyRegistrations.Contains(registration.Id);
            using (ImRaii.Disabled(busy || run.IsCancelled || slotTaken))
            {
                if (ImGui.SmallButton("Accept"))
                {
                    this.session.Accept(registration);
                }
            }

            if (slotTaken && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            {
                ImGui.SetTooltip("That slot already has an accepted member.");
            }

            ImGui.SameLine();
            using (ImRaii.Disabled(busy || run.IsCancelled))
            {
                if (ImGui.SmallButton("Decline"))
                {
                    this.session.Decline(registration);
                }
            }
        }
    }

    // ---- Party Finder ----------------------------------------------------------------------------------------------

    private void DrawPartyFinder(Run run)
    {
        ImGui.Spacing();
        if (!ImGui.CollapsingHeader("Pending Party Finder changes###pf", ImGuiTreeNodeFlags.DefaultOpen))
        {
            return;
        }

        using var indent = ImRaii.PushIndent();
        var view = this.tracker.Current;
        if (view == null || view.Run.Id != run.Id)
        {
            ImGui.TextDisabled("Log in to a character to compare the run with your party.");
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

        ImGui.Spacing();
        if (view.Changes.Count == 0)
        {
            ImGui.TextColored(ImGuiColors.HealerGreen, "The listing matches the run. Nothing to change.");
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

        var canApply = !this.applier.IsBusy && view.Party.IsLocalPlayerLeader && !run.IsCancelled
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
            this.tracker.MarkApplied(run, view.Result.Slots);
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
