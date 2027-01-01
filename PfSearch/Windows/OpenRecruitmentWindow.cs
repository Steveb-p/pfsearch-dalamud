using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.ManagedFontAtlas;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using Dalamud.Utility;
using PfSearch.Core.Api;
using PfSearch.Core.Drafting;
using PfSearch.Core.Jobs;
using PfSearch.Core.Model;
using PfSearch.Core.Ui;
using PfSearch.Services;

namespace PfSearch.Windows;

/// <summary>
/// Preview of a recruitment drafted from the party's listing as this client has it (your own, or for a member the
/// party's Recruitment Criteria or the party leader's listing). The leader checks the slots and edits the title,
/// notes, earliest start and positions; its "Open recruitment" button is the only thing that opens one. Above it, the
/// recruitments already open for the listing, which can be joined as a co-leader instead. Also plans one for later for any
/// duty, which takes no listing.
/// </summary>
internal sealed class OpenRecruitmentWindow : Window
{
    private readonly Configuration config;
    private readonly PfSearchSession session;
    private readonly JobIconRenderer icons;
    private readonly DraftFactory draftFactory;
    private readonly AudiencePicker audiencePicker;
    private readonly HoldForm holdForm;
    private readonly DutyPicker dutyPicker;
    private readonly IFontHandle titleFont;

    private readonly JobPicks picks = new();
    private RecruitmentDraft? draft;
    // Who the seat whose popup is open is about to be held for.
    private HoldDraft? holdDraft;
    private string? redraftError;
    private StartChoice startChoice;
    private string earliestStartText = "";
    private bool openAnother;
    // Opened to plan one for later, for any duty and without a listing.
    private bool planning;
    private PlannableDuty? duty;
    // For a member: who leads one for now, kept while it's one for later, which they lead themselves.
    private bool leadYourself;
    // Whether opening it turns auto-refresh on, asked while that's off.
    private bool keepChecking;

    public OpenRecruitmentWindow(Configuration config, PfSearchSession session, JobIconRenderer icons, DraftFactory draftFactory, ShareableCharacterSearch shareable, HoldForm holdForm, DutyPicker dutyPicker, IFontHandle titleFont)
        : base(Title("Open a pfsear.ch recruitment from your listing"))
    {
        this.config = config;
        this.session = session;
        this.icons = icons;
        this.draftFactory = draftFactory;
        this.audiencePicker = new AudiencePicker(shareable);
        this.holdForm = holdForm;
        this.dutyPicker = dutyPicker;
        this.titleFont = titleFont;
        this.SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(480, 380),
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
        };
    }

    public Action? OpenMainWindow { get; set; }

    public Action<bool>? SetBackgroundChecks { get; set; }

    /// <summary>Opens the Saved parties window, on the party when one is given.</summary>
    public Action<int?>? OpenSavedParties { get; set; }

    private static string Title(string text) => text + "###TenebrisOpenRecruitment";

    /// <summary>Plans one for later, starting with the duty to pick.</summary>
    public void ShowPlan()
    {
        this.duty = null;
        this.picks.Clear();
        this.Show(this.draftFactory.Plan(null, this.picks), planning: true);
        this.dutyPicker.Open();
    }

    public void Show(RecruitmentDraft newDraft) => this.Show(newDraft, planning: false);

    private void Show(RecruitmentDraft newDraft, bool planning)
    {
        this.WindowName = Title(planning ? "Plan a recruitment" : "Open a pfsear.ch recruitment from your listing");
        this.draft = newDraft;
        this.planning = planning;
        this.leadYourself = false;
        this.picks.Clear();
        this.redraftError = null;
        this.startChoice = planning ? StartChoice.Later : StartChoice.Now;
        this.earliestStartText = EarliestStartInput.Suggest(DateTimeOffset.Now, TimeZoneInfo.Local);
        this.openAnother = planning;
        this.keepChecking = true;
        this.session.ResetCreateStatus();
        this.session.ResetListingLookup();
        this.session.EnsureMe();
        this.session.RecheckSupport(ApiVersions.AskFirst);
        this.session.LoadParties();
        if (!planning)
        {
            this.LookUp(newDraft);
        }

        this.IsOpen = true;
    }

    private void LookUp(RecruitmentDraft d)
    {
        if (!string.IsNullOrWhiteSpace(d.ListingOwner.Name))
        {
            this.session.LookUpListing(ListingOwnerOf(d), d.ListingId);
        }
    }

    private static CharacterName ListingOwnerOf(RecruitmentDraft d) => new(d.ListingOwner.Name, d.ListingOwner.World);

    /// <summary>
    /// Once it's open on pfsear.ch, or joined as a co-leader, the main window shows it in this one's place. The checks asked
    /// for with it start also when this window was closed before the answer came.
    /// </summary>
    public override void PreOpenCheck()
    {
        var snapshot = this.session.GetSnapshot();
        if (this.IsOpen && (snapshot.Create.Succeeded || snapshot.Join.Succeeded))
        {
            this.IsOpen = false;
            this.OpenMainWindow?.Invoke();
        }

        if (!this.keepChecking || !snapshot.Create.Succeeded)
        {
            return;
        }

        this.keepChecking = false;
        if (!this.config.BackgroundChecks)
        {
            this.SetBackgroundChecks?.Invoke(true);
        }
    }

    public override void Draw()
    {
        if (this.draft is not { } d)
        {
            ImGui.TextDisabled("Nothing drafted. Use \"Open from my listing\" in the pfsear.ch window.");
            return;
        }

        var snapshot = this.session.GetSnapshot();
        var now = DateTimeOffset.Now;
        var characters = snapshot.Me?.Characters;
        var problems = d.Problems(now, characters).ToList();
        if (this.startChoice == StartChoice.NotBefore && !EarliestStartInput.TryParse(this.earliestStartText, TimeZoneInfo.Local, out _, out _))
        {
            problems.Add("Fix the time it won't start before, or pick another start.");
        }

        var inTheWay = this.InTheWay(snapshot);
        if (inTheWay != null && this.startChoice != StartChoice.Later)
        {
            problems.Add($"\"{inTheWay.Title}\" is on now: pick Later, or close it first.");
        }

        var lookup = snapshot.Lookup.Owner == ListingOwnerOf(d) ? snapshot.Lookup : ListingLookup.Idle;
        var checksListing = !this.planning;
        var existing = checksListing ? lookup.Found?.Recruitments ?? [] : [];
        var drafting = existing.Count == 0 || this.openAnother;
        var replaced = this.Replaced(d, snapshot);
        var openLabel = replaced is { } left ? $"Close {left.Owner.FirstName}'s and open this" : d.Planned ? "Plan recruitment" : "Open recruitment";
        var footer = drafting ? FooterMessages(d, problems, snapshot) : [];
        if (drafting && replaced is { } old)
        {
            footer.Insert(0, ($"Only a draft so far. Opening it closes {old.Owner.Name}'s \"{old.Recruitment.Title}\": you can have one recruitment on at a time.", UiKit.Orange));
        }

        var asksToKeepChecking = drafting && !this.config.BackgroundChecks;
        using (var body = ImRaii.Child("##body", new Vector2(0, -FooterHeight(footer) - (asksToKeepChecking ? ImGui.GetFrameHeightWithSpacing() : 0)), false))
        {
            if (body.Success)
            {
                if (checksListing)
                {
                    this.DrawExisting(d, lookup, snapshot);
                }

                if (existing.Count > 0)
                {
                    ImGui.Spacing();
                    ImGui.SetNextItemOpen(this.openAnother);
                    this.openAnother = ImGui.CollapsingHeader("Open another recruitment for this listing");
                }

                if (drafting)
                {
                    this.DrawForm(d, snapshot, openLabel, inTheWay);
                    this.DrawSlots(d);
                }
            }
        }

        ImGui.Separator();
        foreach (var (text, color) in footer)
        {
            UiText.Wrapped(color, text);
        }

        if (!drafting)
        {
            if (ImGui.Button("Cancel"))
            {
                this.IsOpen = false;
            }

            return;
        }

        if (asksToKeepChecking)
        {
            ImGui.Checkbox("Check for new registrations automatically", ref this.keepChecking);
            UiKit.Tooltip("Turns on Auto-refresh once it's open: you're told about new registrations, and the recruitment doesn't close early.\n"
                          + "Without it, you only see them when you open a pfsear.ch window or press Refresh. You can change it in Settings.");
        }

        using (ImRaii.Disabled(problems.Count > 0 || snapshot.Create.Busy || snapshot.Close.Busy || (characters == null && !d.LedByPartyLeader)))
        {
            if (UiKit.ColoredButton(snapshot.Create.Busy ? "Opening…" : openLabel, UiKit.PrimaryButton))
            {
                this.session.CreateRecruitment(d.ToRequest(now, characters), replaced?.Recruitment);
            }
        }

        ImGui.SameLine();
        if (ImGui.Button("Cancel"))
        {
            this.IsOpen = false;
        }
    }

    /// <summary>Whether it's for now or for later; one planned from scratch is always for later.</summary>
    private void DrawStartChoices(RecruitmentDraft d, LedRecruitment? inTheWay)
    {
        this.DrawStartChoice("Now", StartChoice.Now, "Your party is up in the game, and starts once it's full.", inTheWay);
        ImGui.SameLine();
        this.DrawStartChoice("Not before", StartChoice.NotBefore, "Your party is up in the game, but can't start right away: someone is only free later, say.", inTheWay);
        ImGui.SameLine();
        this.DrawStartChoice("Later", StartChoice.Later, "Plans it: members reserve their spots ahead, and you start it from the plugin once the party is up.");
        var later = this.startChoice == StartChoice.Later;
        if (later != d.Planned)
        {
            this.Redraft(d, later || this.leadYourself, later);
            if (this.draft == d)
            {
                this.startChoice = d.Planned ? StartChoice.Later : StartChoice.Now;
            }
        }

        if (this.startChoice != StartChoice.Now)
        {
            ImGui.SameLine();
        }
    }

    /// <param name="inTheWay">The live recruitment that leaves only Later to choose.</param>
    private void DrawStartChoice(string label, StartChoice choice, string tooltip, LedRecruitment? inTheWay = null)
    {
        using (ImRaii.Disabled(inTheWay != null))
        {
            if (ImGui.RadioButton(label, this.startChoice == choice))
            {
                this.startChoice = choice;
            }
        }

        UiKit.Tooltip(inTheWay != null
            ? $"\"{inTheWay.Title}\" is on now, and you can have one on at a time.\nPlan this one for later, or close that one first."
            : tooltip);
    }

    /// <summary>The live recruitment that keeps this one from opening live; not another character's, which opening this one closes.</summary>
    private LedRecruitment? InTheWay(SessionSnapshot snapshot)
        => snapshot.Recruitment is { Live: true } open && this.session.OtherCharacter(open) != null
            ? null
            : PartyRecruitment.InTheWayOf(null, snapshot.Recruitments);

    /// <summary>The recruitment left from another of the player's characters, which opening this one closes; not when this one is planned for later.</summary>
    private (Recruitment Recruitment, CharacterName Owner)? Replaced(RecruitmentDraft d, SessionSnapshot snapshot)
        => !d.Planned && snapshot.Recruitment is { Live: true } open && !open.IsClosedAt(DateTimeOffset.UtcNow) && this.session.OtherCharacter(open) is { } characters
            ? (open, characters.Owner)
            : null;

    /// <summary>The recruitments already open for the listing, or where looking them up stands.</summary>
    private void DrawExisting(RecruitmentDraft d, ListingLookup lookup, SessionSnapshot snapshot)
    {
        var owner = d.ListingOwner.NameWithWorld;
        if (lookup.Busy)
        {
            UiText.Wrapped(UiKit.Grey, $"Checking whether {owner}'s listing already recruits on pfsear.ch…");
            ImGui.Spacing();
            return;
        }

        if (lookup.Error != null)
        {
            UiText.Error($"Couldn't check whether {owner}'s listing already recruits on pfsear.ch: {lookup.Error}");
            this.DrawCheckAgain(d);
            ImGui.Spacing();
            return;
        }

        if (lookup.Found is not { } found)
        {
            return;
        }

        if (found.Recruitments.Count == 0)
        {
            UiText.Wrapped(UiKit.Grey, found.OthersHidden
                ? $"{owner}'s listing already recruits on pfsear.ch, in a recruitment you can't see. Ask its leaders to make you a co-leader, or open another below."
                : $"No pfsear.ch recruitment for {owner}'s listing yet.");
            this.DrawCheckAgain(d);
            ImGui.Spacing();
            return;
        }

        UiKit.Section("Already on pfsear.ch", $"for {owner}'s listing");
        foreach (var recruitment in found.Recruitments)
        {
            using var id = ImRaii.PushId(recruitment.Id.ToString());
            UiKit.Framed(() => this.DrawFound(recruitment, snapshot.Join));
            ImGui.Spacing();
        }

        if (found.OthersHidden)
        {
            UiText.Wrapped(UiKit.Grey, "There's another for it too, which you can't see.");
        }

        this.DrawCheckAgain(d);
    }

    private void DrawCheckAgain(RecruitmentDraft d)
    {
        if (ImGui.SmallButton("Check again"))
        {
            this.LookUp(d);
        }

        UiKit.Tooltip("Asks pfsear.ch again which recruitments are open for this listing.");
    }

    /// <summary>One recruitment open for the listing: who runs it, how full it is, and joining it as a co-leader.</summary>
    private void DrawFound(ListingRecruitment recruitment, JoinStatus join)
    {
        ImGui.TextUnformatted(recruitment.Title);
        ImGui.SameLine();
        if (recruitment.ExactListing)
        {
            UiKit.Chip("this listing", UiKit.Green, "pfsear.ch has this very listing's id for it.");
        }
        else
        {
            UiKit.Chip("same party leader", UiKit.Grey, "It's for a listing by the same party leader: most likely this one, posted again since.");
        }

        var leaders = "Led by " + recruitment.Leader.Character.NameWithWorld;
        if (recruitment.CoLeaders.Count > 0)
        {
            leaders += ", with " + string.Join(", ", recruitment.CoLeaders.Select(c => c.Describe()));
        }

        UiText.Wrapped(UiKit.Grey, leaders);
        var details = $"{recruitment.Taken} of {recruitment.Slots} slots taken · opened {UiText.Ago(recruitment.OpenedAt)}";
        if (recruitment.EarliestStart is { } earliest)
        {
            details += " · " + PlannedDuration.After(recruitment.Live ? $"not before {earliest.ToLocalTime():HH:mm}" : $"planned for {earliest.ToLocalTime():ddd d MMM HH:mm}", recruitment.Duration);
        }
        else if (PlannedDuration.About(recruitment.Duration) is { } about)
        {
            details += $" · {about}";
        }

        UiText.Wrapped(UiKit.Grey, recruitment.Duty is { } duty ? $"{duty.Name} · {details}" : details);

        var joining = join.Busy && join.RecruitmentId == recruitment.Id;
        if (recruitment.CanJoin)
        {
            using (ImRaii.Disabled(join.Busy))
            {
                if (UiKit.ColoredButton(joining ? "Joining…" : "Join as co-leader", UiKit.PrimaryButton))
                {
                    this.session.JoinAsCoLeader(recruitment.Id);
                }
            }

            UiKit.Tooltip("You run it with its leaders: accept and decline members, and keep the listing in line with it.\n"
                          + "The pfsear.ch window follows it from then on.");
            ImGui.SameLine();
        }

        UiText.RecruitmentLinkButtons(WebsiteLinks.Recruitment(this.config.GetWebsiteUrl(), recruitment.Id));
        if (!recruitment.CanJoin)
        {
            UiText.Wrapped(UiKit.Yellow, recruitment.WhyNot ?? "You can't join it.");
        }

        if (!join.Busy && join.RecruitmentId == recruitment.Id && join.Error != null)
        {
            UiText.Error(join.Error);
        }
    }

    /// <summary>The warnings, what stops it being opened, and how the last attempt went: the footer's lines.</summary>
    private static List<(string Text, Vector4 Color)> FooterMessages(RecruitmentDraft d, List<string> problems, SessionSnapshot snapshot)
    {
        var lines = d.Warnings.Select(w => (w, UiKit.Yellow)).Concat(problems.Select(p => (p, UiKit.Red))).ToList();
        if (snapshot.Create.Error != null)
        {
            lines.Add((snapshot.Create.Error, UiKit.Red));
            lines.AddRange(snapshot.Create.Violations.Select(v => ($"  {v.Path}: {v.Message}", UiKit.Red)));
        }

        return lines;
    }

    private static float FooterHeight(List<(string Text, Vector4 Color)> lines)
    {
        var width = ImGui.GetContentRegionAvail().X;
        var style = ImGui.GetStyle();
        return lines.Sum(l => ImGui.CalcTextSize(l.Text, false, width).Y + style.ItemSpacing.Y)
               + ImGui.GetFrameHeightWithSpacing() + (style.ItemSpacing.Y * 2) + 1;
    }

    private static float LabelWidth => 96 * UiKit.Scale;

    private static void Label(string text)
    {
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(text);
        ImGui.SameLine(LabelWidth);
    }

    /// <summary>How long the party plans to play, to click, on as many lines as it takes.</summary>
    private static void DrawDuration(RecruitmentDraft d)
    {
        using var id = ImRaii.PushId("duration");
        using var indent = ImRaii.PushIndent(LabelWidth, false);
        var right = ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X;
        var x = ImGui.GetCursorPosX();
        foreach (var minutes in PlannedDuration.Usual.Select(m => (int?)m).Prepend(null))
        {
            var label = minutes is { } m ? PlannedDuration.Label(m) : "Not set";
            var width = UiKit.ButtonWidth(label);
            if (minutes != null)
            {
                x += ImGui.GetStyle().ItemInnerSpacing.X;
                if (x + width <= right)
                {
                    ImGui.SameLine(0, ImGui.GetStyle().ItemInnerSpacing.X);
                }
                else
                {
                    x = ImGui.GetCursorPosX();
                }
            }

            if (d.Duration == minutes ? UiKit.ColoredButton(label, UiKit.PrimaryButton) : ImGui.Button(label))
            {
                d.Duration = minutes;
            }

            x += width;
        }
    }

    /// <summary>Title, duty, you, the earliest start, how long it goes on and the notes, each with where it came from.</summary>
    private void DrawForm(RecruitmentDraft d, SessionSnapshot snapshot, string openLabel, LedRecruitment? inTheWay)
    {
        UiText.Wrapped(UiKit.Grey, $"{(this.planning ? "" : $"{(d.Planned ? "Drafted" : "Read")} from {d.Source}. ")}Nothing is sent until you press {openLabel}.");
        ImGui.Spacing();

        if (this.planning)
        {
            Label("Duty");
            if (this.dutyPicker.Draw(this.duty) is (true, var picked))
            {
                this.duty = picked;
                this.Redraft(d, leadYourself: true);
                d = this.draft!;
            }
        }

        Label("Title");
        var title = d.Title;
        ImGui.SetNextItemWidth(-1);
        if (ImGui.InputText("##title", ref title, 400))
        {
            d.Title = title;
        }

        UiKit.Tooltip(this.planning ? "The duty's name, until you change it." : "Prefilled from the duty, or the comment's first line.");

        if (!this.planning)
        {
            Label("Duty");
            ImGui.TextUnformatted(d.Duty.Name ?? "none");
            if (d.Duty.Explanation.Length > 0)
            {
                using var indent = ImRaii.PushIndent(LabelWidth, false);
                UiText.Wrapped(UiKit.Grey, d.Duty.Explanation);
            }
        }

        // The job is the leader's seat's in the listing (what they joined as) unless it records none; both shown when they differ.
        Label("Leader");
        this.DrawJobPicker(d, d.Leader.Name, d.Leader.World, d.LeaderJob);
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(d.LedByPartyLeader ? d.Leader.NameWithWorld : $"You, {d.Leader.NameWithWorld}");
        ImGui.SameLine();
        ImGui.TextDisabled($"· {d.LeaderSeatJob?.Describe() ?? "?"}");
        using (ImRaii.PushIndent(LabelWidth, false))
        {
            if (d.LedByPartyLeader)
            {
                UiText.Wrapped(UiKit.Grey, "The party's leader. Whoever claimed that character on pfsear.ch leads it, or the character itself, "
                                           + "by name, if nobody did. You co-lead it either way.");
            }
            else
            {
                this.DrawOwnCharacter(d, snapshot);
            }

            if (d.PartyLeader != null)
            {
                var leadYourself = !d.LedByPartyLeader;
                if (ImGui.Checkbox("Lead it yourself instead", ref leadYourself))
                {
                    this.leadYourself = leadYourself;
                    this.Redraft(d, leadYourself);
                }

                UiKit.Tooltip($"You lead it on pfsear.ch, and {d.PartyLeader.NameWithWorld} is in it as a member of the party.\n"
                              + "For when they would rather not lead it.");
            }

            if (this.redraftError != null)
            {
                UiText.Error(this.redraftError);
            }
        }

        Label("Start");
        if (!this.planning)
        {
            this.DrawStartChoices(d, inTheWay);
        }

        if (this.startChoice != StartChoice.Now)
        {
            ImGui.SetNextItemWidth(150 * UiKit.Scale);
            ImGui.InputText("##earliest", ref this.earliestStartText, 32);
            ImGui.SameLine();
            if (EarliestStartInput.TryParse(this.earliestStartText, TimeZoneInfo.Local, out var earliest, out var parseError))
            {
                d.EarliestStart = earliest;
                ImGui.TextDisabled($"your time (UTC{earliest:zzz})");
            }
            else
            {
                d.EarliestStart = null;
                ImGui.TextColored(UiKit.Red, parseError);
            }
        }
        else
        {
            d.EarliestStart = null;
        }

        Label("How long");
        DrawDuration(d);

        Label("Visible by");
        var asking = d.Planned && d.AskFirst;
        var visibleBy = asking ? "those you ask" : d.Audience.Describe();
        var unsupported = asking ? "You ask the party first (see Slots): nobody else sees it listed until you open it to everyone."
            : snapshot.Me.Supports(ApiVersions.Audience) ? null
            : snapshot.MeBusy ? "Checking what pfsear.ch supports…"
            : snapshot.Me == null ? "Couldn't check whether pfsear.ch supports this. Test the connection in Settings."
            : "pfsear.ch doesn't support changing this from the plugin yet. Once it's open, change its visibility on the website.";
        if (this.audiencePicker.Draw(char.ToUpperInvariant(visibleBy[0]) + visibleBy[1..], d.Audience, unsupported, busy: false, "OK") is { } audience)
        {
            d.Audience = audience;
        }

        Label("Notes");
        var notes = d.Notes;
        if (ImGui.InputTextMultiline("##notes", ref notes, 8000, new Vector2(-1, 64 * UiKit.Scale)))
        {
            d.Notes = notes;
        }

        UiKit.Tooltip(this.planning ? null : "Prefilled from the listing's comment.");
    }

    /// <summary>The slots, then the occupants (each a slot of their own on pfsear.ch, taken by them), with positions.</summary>
    private void DrawSlots(RecruitmentDraft d)
    {
        UiKit.Section("Slots", "positions are optional");
        DrawHoldQuestion(d);
        var holding = d.Holds;
        if (holding)
        {
            this.DrawHoldFor(d);
        }

        if (d.Planned)
        {
            this.DrawAskFirst(d);
        }

        using var table = ImRaii.Table("##draftslots", holding ? 4 : 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.SizingStretchProp);
        if (!table.Success)
        {
            return;
        }

        ImGui.TableSetupColumn("Position", ImGuiTableColumnFlags.WidthFixed, 70 * UiKit.Scale);
        ImGui.TableSetupColumn("Takes", ImGuiTableColumnFlags.WidthStretch, 1.4f);
        ImGui.TableSetupColumn("Who", ImGuiTableColumnFlags.WidthStretch, holding ? 1.6f : 1f);
        if (holding)
        {
            ImGui.TableSetupColumn("##pick", ImGuiTableColumnFlags.WidthFixed, 80 * UiKit.Scale);
        }

        ImGui.TableHeadersRow();
        for (var i = 0; i < d.Slots.Count; i++)
        {
            var slot = d.Slots[i];
            using var id = ImRaii.PushId($"slot{i}");
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            this.DrawLabelCombo(d, d.SlotLabel(i), i, label => d.TrySetSlotLabel(i, label));
            ImGui.TableNextColumn();
            if (slot.Jobs.Count == 0)
            {
                ImGui.AlignTextToFramePadding();
                ImGui.TextColored(UiKit.Red, "no pfsear.ch job");
            }
            else
            {
                this.icons.DrawJobs(slot.Jobs, 22);
            }

            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            ImGui.TextDisabled(slot.IsLeader ? (d.LedByPartyLeader ? d.Leader.NameWithWorld : "you") : "open");
        }

        for (var i = 0; i < d.Occupants.Count; i++)
        {
            var occupant = d.Occupants[i];
            var labelIndex = d.Slots.Count + i;
            using var id = ImRaii.PushId($"occupant{i}");
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            this.DrawLabelCombo(d, d.OccupantLabel(i), labelIndex, label => d.TrySetOccupantLabel(i, label));
            ImGui.TableNextColumn();
            this.DrawJobPicker(d, occupant.Name!, occupant.World!, occupant.Job);
            if (i < d.OccupantSeatJobs.Count)
            {
                ImGui.SameLine();
                ImGui.AlignTextToFramePadding();
                ImGui.TextDisabled("sits as " + d.OccupantSeatJobs[i].Describe());
            }

            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(occupant.NameWithWorld);
            UiKit.Tooltip("Already in the party: a slot of their own, taken by them.");
        }

        foreach (var member in d.NeedJob)
        {
            using var id = ImRaii.PushId($"needjob{member.NameWithWorld}");
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TableNextColumn();
            this.DrawJobPicker(d, member.Name, member.World, null);
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(UiKit.Orange, "pick their job");
            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(member.NameWithWorld);
        }

        if (!holding)
        {
            return;
        }

        for (var i = 0; i < d.HeldSlots.Count; i++)
        {
            var held = d.HeldSlots[i];
            var labelIndex = d.HeldLabelIndex(i);
            using var id = ImRaii.PushId($"held{i}");
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            this.DrawLabelCombo(d, d.HeldLabel(i), labelIndex, label => d.TrySetHeldLabel(i, label));
            ImGui.TableNextColumn();
            var holder = d.HolderOf(i);
            this.icons.DrawJobs(holder?.Jobs ?? held.Jobs, 22);
            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            if (holder?.Name != null)
            {
                ImGui.TextColored(UiKit.Yellow, "held for " + holder.NameWithWorld);
                UiKit.Tooltip($"Held for {holder.NameWithWorld}, on {string.Join("/", holder.Jobs)}: {(d.Planned ? "nobody else can register for it" : "omitted in your listing until they join, then theirs")}.");
            }
            else if (holder == null)
            {
                ImGui.TextDisabled("open");
                UiKit.Tooltip(d.Planned
                    ? "Anyone can register for it."
                    : $"{d.SeatOf(i)?.Member.Describe()} isn't coming, so anyone can ask for it. Your listing leaves it out until you apply the recruitment to it.");
            }
            else
            {
                ImGui.TextColored(UiKit.Yellow, "held");
                UiKit.Tooltip($"Held for {held.Describe()} of your party, whoever plays these jobs: {(d.Planned ? "nobody can register for it" : "omitted in your listing until they join, then theirs")}.");
            }

            ImGui.TableNextColumn();
            if (ImGui.Button(holder?.Name != null ? "Change…" : "Pick who…"))
            {
                this.holdDraft = new HoldDraft(held.Jobs, holder);
                this.holdForm.Open();
                ImGui.OpenPopup("##holder");
            }

            this.DrawHolderPopup(d, i);
        }
    }

    /// <summary>Picking who a seat is held for. Only the draft changes: it's sent when the recruitment opens.</summary>
    private void DrawHolderPopup(RecruitmentDraft d, int index)
    {
        using var padding = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, new Vector2(12, 10) * UiKit.Scale);
        using var popup = ImRaii.Popup("##holder");
        padding.Dispose();
        if (!popup.Success || this.holdDraft is not { } picking)
        {
            return;
        }

        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + (HoldForm.Width * UiKit.Scale));
        try
        {
            using (this.titleFont.Push())
            {
                ImGui.TextUnformatted($"Hold {d.HeldLabel(index) ?? d.HeldSlots[index].Describe()} for");
            }

            this.holdForm.Draw(picking, friend => d.SpotOf(friend, index));
            var jobs = picking.Jobs;
            using (ImRaii.Disabled(jobs.Count == 0 || !picking.Changes))
            {
                if (UiKit.ColoredButton("OK", UiKit.AcceptButton))
                {
                    d.PickHolder(index, picking.Name, picking.World, jobs);
                    ImGui.CloseCurrentPopup();
                }
            }

            UiKit.Tooltip(jobs.Count == 0 ? "Pick at least one job." : !picking.Changes ? "Nothing changed yet." : null);
            ImGui.SameLine();
            if (d.Planned && d.HolderOf(index) != null)
            {
                if (ImGui.Button("Open to anyone"))
                {
                    d.OpenSeat(index);
                    ImGui.CloseCurrentPopup();
                }

                UiKit.Tooltip("Stops holding it: anyone can register for it.");
                ImGui.SameLine();
            }

            if (ImGui.Button("Cancel"))
            {
                ImGui.CloseCurrentPopup();
            }
        }
        finally
        {
            ImGui.PopTextWrapPos();
        }
    }

    /// <summary>For a listing that leaves standard seats out: whether to hold them for the rest of the party, asked before opening.</summary>
    private static void DrawHoldQuestion(RecruitmentDraft d)
    {
        if (d.Planned || d.HeldSlots.Count == 0)
        {
            return;
        }

        UiText.Wrapped(d.HoldRest == null ? UiKit.Orange : ImGui.GetStyle().Colors[(int)ImGuiCol.Text],
            $"Your listing leaves {d.HeldSlots.Count} seat(s) out: {StandardHolds.Describe(d.HeldSlots)}. Hold them on pfsear.ch for the rest of your party?");
        if (ImGui.RadioButton("Yes, hold them", d.HoldRest == true))
        {
            d.HoldRest = true;
        }

        UiKit.Tooltip("Each is held for whoever plays its jobs, or for who you pick below: nobody can register for it, "
                      + "your listing keeps it omitted, and once only they are left to join, the plugin makes the listing private with the password.");
        ImGui.SameLine();
        if (ImGui.RadioButton("No, open it as it is", d.HoldRest == false))
        {
            d.HoldRest = false;
        }

        UiKit.Tooltip("Opens only the slots your listing has.");
    }

    /// <summary>Who the seats are held for: whoever plays their jobs, or members of a saved party, ticking who's coming.</summary>
    private void DrawHoldFor(RecruitmentDraft d)
    {
        var status = this.session.GetSnapshot().Parties;
        var nobody = d.Planned ? "nobody yet" : "whoever plays their jobs";
        Label("Hold for");
        ImGui.SetNextItemWidth(260 * UiKit.Scale);
        using (var combo = ImRaii.Combo("##holdfor", d.SavedParty?.Name ?? nobody))
        {
            if (combo.Success)
            {
                if (ImGui.Selectable(nobody, d.SavedParty == null))
                {
                    d.HoldFor(null);
                }

                foreach (var party in status.Usable ?? [])
                {
                    using var id = ImRaii.PushId($"party{party.Id}");
                    if (ImGui.Selectable(party.Name, d.SavedParty?.Id == party.Id))
                    {
                        d.HoldFor(party);
                    }

                    if (party.Role != "owner" && ImGui.IsItemHovered())
                    {
                        ImGui.SetTooltip($"{party.Owner?.Describe() ?? "A member"}'s, shared with you.");
                    }
                }
            }
        }

        ImGui.SameLine();
        if (status.Busy)
        {
            ImGui.TextDisabled("Loading your saved parties…");
        }
        else
        {
            if (ImGui.SmallButton("Manage…"))
            {
                this.OpenSavedParties?.Invoke(d.SavedParty?.Id);
            }

            UiKit.Tooltip("Opens Saved parties, to change who's in them and on which jobs.");
        }

        using var indent = ImRaii.PushIndent(LabelWidth, false);
        if (status.Error != null)
        {
            UiText.Error($"Couldn't load your saved parties: {status.Error}");
        }
        else if (status.Usable is { Count: 0 })
        {
            UiText.Wrapped(UiKit.Grey, "You have no saved party with someone in it yet. Save the players you often play with under Manage…, or join a friend's with their link.");
        }

        if (d.SavedParty is not { } saved)
        {
            if (d.Planned)
            {
                UiText.Wrapped(UiKit.Grey, "Anyone can register for a seat you don't hold. Pick a saved party, or who each seat is for below.");
            }

            return;
        }

        if (!d.Planned && d.SavedPartyInParty.Count > 0)
        {
            UiText.Wrapped(UiKit.Grey, "In the party already: " + string.Join(", ", d.SavedPartyInParty.Select(m => m.Describe())) + ".");
        }

        if (d.SavedPartyToHold.Count == 0)
        {
            UiText.Wrapped(UiKit.Grey, d.Planned ? $"{saved.Name} has nobody but you in it." : $"Everyone in {saved.Name} is in the party already: the seats are held for whoever plays their jobs.");
            return;
        }

        ImGui.TextUnformatted("Coming:");
        foreach (var member in d.SavedPartyToHold)
        {
            using var id = ImRaii.PushId($"member{member.Id}");
            ImGui.SameLine();
            var coming = d.Coming.Contains(member.Id);
            if (ImGui.Checkbox(member.Name ?? string.Join("/", member.Jobs), ref coming))
            {
                d.HoldFor(saved, coming ? d.Coming.Append(member.Id) : d.Coming.Where(c => c != member.Id), d.Guests);
            }

            UiKit.Tooltip($"{member.Describe()}, on {string.Join(", then ", member.Jobs)}{(member.Position != null ? $", rather as {member.Position}" : "")}.\n"
                          + "Untick who isn't coming.");
        }

        foreach (var member in d.SavedPartyToHold.Where(m => !d.Coming.Contains(m.Id)).ToList())
        {
            using var id = ImRaii.PushId($"away{member.Id}");
            ImGui.AlignTextToFramePadding();
            ImGui.TextDisabled($"{member.Name ?? string.Join("/", member.Jobs)}'s seat:");
            ImGui.SameLine();
            if (UiText.AwaySeat(d.Guests.Contains(member.Id), indented: false) is { } guest)
            {
                d.HoldFor(saved, d.Coming, guest ? d.Guests.Append(member.Id) : d.Guests.Where(g => g != member.Id));
            }
        }

        foreach (var member in d.Placement.Unplaced)
        {
            UiText.Wrapped(UiKit.Orange, $"No seat left to hold takes {member.Describe()}'s jobs ({string.Join("/", member.Jobs)}): nothing is held for them.");
        }
    }

    /// <summary>For a planned one: whether to ask those seats are held for before anyone else sees it.</summary>
    private void DrawAskFirst(RecruitmentDraft d)
    {
        var snapshot = this.session.GetSnapshot();
        var whyNot = !snapshot.Me.Supports(ApiVersions.AskFirst)
            ? snapshot.MeBusy ? "Checking what pfsear.ch supports…"
            : snapshot.Me == null ? "Couldn't check whether pfsear.ch supports this. Test the connection in Settings."
            : "pfsear.ch doesn't support this from the plugin yet."
            : d.HasAnyoneToAsk ? null : "Hold a seat for someone first: they're who you'd ask.";
        var askFirst = d.AskFirst;
        // Ticked already, it can always be unticked.
        using (ImRaii.Disabled(whyNot != null && !askFirst))
        {
            if (ImGui.Checkbox("Ask the party first", ref askFirst))
            {
                d.AskFirst = askFirst;
            }
        }

        UiKit.Tooltip(whyNot ?? "Each says whether they can make it, and you open it to everyone when you're ready.\n"
                                + "Until then it isn't listed for others, but anyone with its link can see it.");
    }

    /// <summary>Whether the character you'd lead it with is one of yours on pfsear.ch.</summary>
    private void DrawOwnCharacter(RecruitmentDraft d, SessionSnapshot snapshot)
    {
        var characters = snapshot.Me?.Characters;
        if (characters == null)
        {
            ImGui.TextDisabled(snapshot.MeBusy ? "Checking your pfsear.ch characters…" : snapshot.MeError ?? "Your pfsear.ch characters aren't loaded.");
        }
        else if (d.FindLeaderCharacter(characters) == null)
        {
            UiText.Wrapped(UiKit.Orange, $"{d.Leader.NameWithWorld} isn't claimed on your pfsear.ch account. Claim it there, then press \"Check again\".");
            if (ImGui.SmallButton("Open pfsear.ch"))
            {
                Util.OpenLink(this.config.GetWebsiteUrl());
            }

            ImGui.SameLine();
            if (ImGui.SmallButton("Check again"))
            {
                this.session.TestConnection();
            }
        }
    }

    /// <summary>Drafts it again with the other leader or duty, keeping the title, notes, earliest start and duration given.</summary>
    /// <param name="later">Whether it's for later now; as it was when null.</param>
    private void Redraft(RecruitmentDraft current, bool leadYourself, bool? later = null)
    {
        RecruitmentDraft? redrafted;
        string? error = null;
        if (this.planning)
        {
            redrafted = this.draftFactory.Plan(this.duty, this.picks);
        }
        else
        {
            redrafted = this.draftFactory.Build(out error, leadYourself, this.picks);
            if (later ?? current.Planned)
            {
                redrafted = redrafted?.ForLater();
            }
        }

        if (redrafted == null)
        {
            this.redraftError = error;
            return;
        }

        redrafted.KeepDetails(current);
        this.draft = redrafted;
        this.redraftError = null;
        this.session.ResetCreateStatus();
    }

    /// <summary>A member's job, to change before opening: the draft is read again with it.</summary>
    private void DrawJobPicker(RecruitmentDraft d, string name, string world, string? job)
    {
        using var id = ImRaii.PushId("pickJob");
        if (this.icons.Dropdown(job, 22))
        {
            ImGui.OpenPopup("jobs");
        }

        UiKit.Tooltip($"{job ?? "On no job a slot takes"}. Click to change it.");
        using var popup = ImRaii.Popup("jobs");
        if (!popup.Success)
        {
            return;
        }

        ImGui.TextUnformatted($"{name}'s job");
        if (this.icons.Choose(job, null, code => code == job ? "Their job now." : $"Opens the recruitment with them on {code}.").Picked is not { } picked)
        {
            return;
        }

        ImGui.CloseCurrentPopup();
        if (picked != job)
        {
            this.picks.Pick(name, world, picked);
            this.Redraft(d, !d.LedByPartyLeader);
        }
    }

    /// <summary>A position combo: none, or one of the eight not given to another slot.</summary>
    private void DrawLabelCombo(RecruitmentDraft d, string? current, int labelIndex, Func<string?, bool> set)
    {
        ImGui.SetNextItemWidth(64 * ImGuiHelpers.GlobalScale);
        using var combo = ImRaii.Combo("##label", current ?? "-");
        if (!combo.Success)
        {
            return;
        }

        if (ImGui.Selectable("-", current == null))
        {
            set(null);
        }

        foreach (var position in Positions.All)
        {
            var free = d.IsLabelFree(position, labelIndex);
            using (ImRaii.Disabled(!free))
            {
                if (ImGui.Selectable(position + (free ? "" : " (taken)"), position == current) && free)
                {
                    set(position);
                }
            }

            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            {
                ImGui.SetTooltip(string.Join("/", Positions.JobsOf(position)));
            }
        }
    }

    private enum StartChoice
    {
        Now,
        NotBefore,
        Later,
    }
}
