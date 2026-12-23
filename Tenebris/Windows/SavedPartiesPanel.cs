using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Utility;
using Tenebris.Core.Jobs;
using Tenebris.Core.Model;
using Tenebris.Core.Parties;
using Tenebris.Core.Ui;
using Tenebris.Game;
using Tenebris.Services;

namespace Tenebris.Windows;

/// <summary>
/// The saved parties, as on the website's My parties: making them, who's in them and on which jobs, and who they're
/// shared with through invite links. Making one, joining one, sharing it and renaming it are in popups. Every change goes to tenebris on a click, one at a time.
/// </summary>
internal sealed class SavedPartiesPanel
{
    private static readonly (string Value, string Label)[] Expiries =
    [
        ("1 hour", "An hour"),
        ("1 day", "A day"),
        ("7 days", "A week"),
        ("30 days", "30 days"),
    ];

    private static readonly (int? Value, string Label)[] UseLimits =
    [
        (1, "1 person"),
        (5, "5 people"),
        (10, "10 people"),
        (25, "25 people"),
        (null, "Anyone until it expires"),
    ];

    private static readonly string[][] JobRows =
    [
        ["PLD", "WAR", "DRK", "GNB"],
        ["WHM", "SCH", "AST", "SGE"],
        ["MNK", "DRG", "NIN", "SAM", "RPR", "VPR"],
        ["BRD", "MCH", "DNC"],
        ["BLM", "SMN", "RDM", "PCT"],
    ];

    private readonly Configuration config;
    private readonly TenebrisSession session;
    private readonly JobIconRenderer icons;
    private readonly PartySnapshotProvider partyProvider;

    private int? selectedId;
    private HashSet<int>? selectNewAmong;
    private string newName = "";
    private string joinLink = "";
    private string rename = "";
    private int? renameFor;
    private PartyMemberDraft? editing;
    private string? confirm;
    private string inviteRole = SavedPartyRoles.Member;
    private int expiry = 2;
    private int uses;
    private DateTimeOffset? copiedAt;

    public SavedPartiesPanel(Configuration config, TenebrisSession session, JobIconRenderer icons, PartySnapshotProvider partyProvider)
    {
        this.config = config;
        this.session = session;
        this.icons = icons;
        this.partyProvider = partyProvider;
    }

    public void Load()
    {
        this.session.LoadParties();
        this.session.EnsureMe();
    }

    public void Draw()
    {
        var snapshot = this.session.GetSnapshot();
        var status = snapshot.Parties;
        var parties = status.Parties ?? [];
        this.SelectNew(parties);
        var selected = parties.FirstOrDefault(p => p.Id == this.selectedId);

        var footer = ImGui.GetFrameHeightWithSpacing() + ImGui.GetStyle().ItemSpacing.Y;
        using (var list = ImRaii.Child("##parties", new Vector2(210 * UiKit.Scale, -footer), true))
        {
            if (list.Success)
            {
                this.DrawList(status, parties, snapshot.PartyManagement);
            }
        }

        ImGui.SameLine();
        using (var detail = ImRaii.Child("##party", new Vector2(0, -footer), true))
        {
            if (detail.Success)
            {
                if (selected == null)
                {
                    ImGui.TextDisabled(parties.Count == 0 ? "Make a party, or join one with a link." : "Pick a party on the left.");
                }
                else
                {
                    this.DrawParty(selected, snapshot);
                }
            }
        }

        this.DrawFooter(snapshot.PartyManagement);
    }

    private void DrawList(PartiesStatus status, IReadOnlyList<SavedParty> parties, PartyManagementStatus manage)
    {
        var actions = (ImGui.GetFrameHeightWithSpacing() * 2) + ImGui.GetStyle().ItemSpacing.Y;
        using (var rows = ImRaii.Child("##list", new Vector2(0, -actions)))
        {
            if (rows.Success)
            {
                this.DrawPartyRows(status, parties);
            }
        }

        if (ImGui.Button("New party…", new Vector2(-1, 0)))
        {
            this.session.ForgetPartyOutcome();
            ImGui.OpenPopup("##newPartyPopup");
        }

        if (ImGui.Button("Join with a link…", new Vector2(-1, 0)))
        {
            this.session.ForgetPartyOutcome();
            ImGui.OpenPopup("##joinPopup");
        }

        this.DrawNewPartyPopup(parties, manage.Busy != null);
        this.DrawJoinPopup(parties, manage.Busy != null);
    }

    private void DrawPartyRows(PartiesStatus status, IReadOnlyList<SavedParty> parties)
    {
        if (status.Parties == null && status.Busy)
        {
            ImGui.TextDisabled("Loading your saved parties…");
        }
        else if (status.Error != null)
        {
            UiText.Error($"Couldn't load your saved parties: {status.Error}");
            if (ImGui.SmallButton("Try again"))
            {
                this.session.LoadParties();
            }
        }
        else if (parties.Count == 0)
        {
            UiText.Wrapped(UiKit.Grey, "No saved parties yet. Make one, or join one with a link someone sent you.");
        }

        foreach (var party in parties)
        {
            using var id = ImRaii.PushId(party.Id);
            if (ImGui.Selectable($"{party.Name}##p", party.Id == this.selectedId))
            {
                this.Select(party.Id);
            }

            UiKit.Tooltip(party.IsOwner ? null : $"{party.Owner?.Describe() ?? "A member"}'s, shared with you as a {SavedPartyRoles.Label(party.Role).ToLowerInvariant()}.");
            ImGui.SameLine();
            ImGui.TextDisabled(party.Members.Count == 0 ? "empty" : $"{party.Members.Count}/{SavedParty.MaxMembers}");
            if (!party.IsOwner)
            {
                ImGui.SameLine();
                ImGui.TextDisabled("shared");
            }
        }

    }

    private void DrawNewPartyPopup(IReadOnlyList<SavedParty> parties, bool busy)
    {
        using var popup = ImRaii.Popup("##newPartyPopup");
        if (!popup.Success)
        {
            return;
        }

        FocusOnOpen();
        ImGui.SetNextItemWidth(220 * UiKit.Scale);
        var enter = ImGui.InputTextWithHint("##newparty", "The party's name", ref this.newName, 100, ImGuiInputTextFlags.EnterReturnsTrue);
        ImGui.SameLine();
        var name = this.newName.Trim();
        using (ImRaii.Disabled(busy || name.Length == 0))
        {
            if ((UiKit.ColoredButton("Make it ↵", UiKit.PrimaryButton) || enter) && !busy && name.Length > 0)
            {
                this.selectNewAmong = parties.Select(p => p.Id).ToHashSet();
                this.session.CreateParty(name);
                this.newName = "";
                ImGui.CloseCurrentPopup();
            }
        }
    }

    private void DrawJoinPopup(IReadOnlyList<SavedParty> parties, bool busy)
    {
        using var popup = ImRaii.Popup("##joinPopup");
        if (!popup.Success)
        {
            return;
        }

        FocusOnOpen();
        ImGui.SetNextItemWidth(320 * UiKit.Scale);
        var enter = ImGui.InputTextWithHint("##joinlink", "Paste the invite link", ref this.joinLink, 400, ImGuiInputTextFlags.EnterReturnsTrue);
        var token = InviteLinks.TokenOf(this.joinLink);
        ImGui.SameLine();
        using (ImRaii.Disabled(busy || token == null))
        {
            if ((UiKit.ColoredButton("Join ↵", UiKit.PrimaryButton) || enter) && !busy && token != null)
            {
                this.selectNewAmong = parties.Select(p => p.Id).ToHashSet();
                this.session.JoinParty(token);
                this.joinLink = "";
                ImGui.CloseCurrentPopup();
            }
        }

        UiKit.Tooltip("Joins the party the link is for, as a co-owner or a member: the link says which.");
        if (this.joinLink.Trim().Length > 0 && token == null)
        {
            ImGui.TextColored(UiKit.Orange, "That isn't an invite link: they end in /me/parties/join/ and 48 letters and digits.");
        }
    }

    private static void FocusOnOpen()
    {
        if (ImGui.IsWindowAppearing())
        {
            ImGui.SetKeyboardFocusHere();
        }
    }

    private void DrawParty(SavedParty party, SessionSnapshot snapshot)
    {
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(party.Name);
        ImGui.SameLine();
        UiKit.Chip(SavedPartyRoles.Label(party.Role), RoleColor(party.Role), party.IsOwner ? "It's yours." : null);
        var share = false;
        var menu = false;
        UiKit.RightAligned("##partyActions", () =>
        {
            var others = party.Access.Count;
            share = ImGui.Button(others > 0 ? $"Shared with {others}…" : party.CanEdit ? "Share…" : "Who has it…");
            UiKit.Tooltip(party.CanEdit ? "Who has the party besides you, and links to invite others." : "Who has the party besides you.");
            ImGui.SameLine();
            menu = ImGui.Button("Party ▾");
        });
        if (share || menu)
        {
            this.confirm = null;
            this.renameFor = null;
            ImGui.OpenPopup(share ? "##sharingPopup" : "##partyPopup");
        }

        ImGui.SetNextWindowSizeConstraints(new Vector2(560, 0) * UiKit.Scale, new Vector2(560, 520) * UiKit.Scale);
        using (var popup = ImRaii.Popup("##sharingPopup"))
        {
            if (popup.Success)
            {
                this.DrawSharing(party, snapshot.PartyManagement);
                DrawOutcome(snapshot.PartyManagement);
            }
        }

        ImGui.SetNextWindowSizeConstraints(new Vector2(380, 0) * UiKit.Scale, new Vector2(380, 400) * UiKit.Scale);
        using (var popup = ImRaii.Popup("##partyPopup"))
        {
            if (popup.Success)
            {
                this.DrawSettings(party, snapshot.PartyManagement);
                DrawOutcome(snapshot.PartyManagement);
            }
        }

        if (!party.IsOwner)
        {
            UiText.Wrapped(UiKit.Grey, $"Shared with you by {party.Owner?.Describe() ?? "a member"}." + (party.CanEdit ? "" : " Only its owner and co-owners change it."));
        }

        ImGui.Spacing();
        this.DrawMembers(party, snapshot);
    }

    /// <summary>How the last change went, for a popup that hides the window's own line.</summary>
    private static void DrawOutcome(PartyManagementStatus manage)
    {
        if (manage.Busy != null)
        {
            ImGui.TextDisabled(manage.Busy);
        }
        else if (manage.Error != null)
        {
            UiText.Error(manage.Error);
        }
    }

    private void DrawMembers(SavedParty party, SessionSnapshot snapshot)
    {
        var busy = snapshot.PartyManagement.Busy != null;
        if (party.Members.Count == 0)
        {
            UiText.Wrapped(UiKit.Grey, party.CanEdit ? "Nobody in it yet. Add them, yourself included." : "Nobody in it yet.");
        }

        foreach (var member in party.Members)
        {
            using var id = ImRaii.PushId($"m{member.Id}");
            ImGui.BeginGroup();
            var first = true;
            foreach (var job in member.Jobs)
            {
                if (!first)
                {
                    ImGui.SameLine(0, 2 * UiKit.Scale);
                }

                this.icons.DrawJob(job, first ? 24 : 18);
                first = false;
            }

            ImGui.EndGroup();
            UiKit.Tooltip(member.Jobs.Count > 1 ? $"They'd rather play {member.Jobs[0]}, then {string.Join(", then ", member.Jobs.Skip(1))}." : null);
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            if (member.Name == null)
            {
                ImGui.TextDisabled("Someone");
            }
            else
            {
                ImGui.TextUnformatted(member.Describe());
            }

            if (member.You)
            {
                ImGui.SameLine();
                ImGui.TextDisabled("(you)");
            }

            if (member.Position != null)
            {
                ImGui.SameLine();
                UiKit.Chip(member.Position, UiKit.Violet, "Where they'd rather stand.");
            }

            if (!party.CanEdit)
            {
                continue;
            }

            if (this.confirm == $"remove{member.Id}")
            {
                ImGui.SameLine();
                ImGui.TextColored(UiKit.Orange, "Remove them?");
                ImGui.SameLine();
                using (ImRaii.Disabled(busy))
                {
                    if (UiKit.ColoredButton("Remove", UiKit.DeclineButton, small: true))
                    {
                        this.session.RemovePartyMember(party.Id, member);
                        this.confirm = null;
                    }
                }

                ImGui.SameLine();
                if (ImGui.SmallButton("Keep"))
                {
                    this.confirm = null;
                }

                continue;
            }

            UiKit.RightAligned($"##actions{member.Id}", () =>
            {
                using (ImRaii.Disabled(busy))
                {
                    if (UiKit.IconButton("##change", FontAwesomeIcon.UserEdit, "Change who they are, their jobs or their position."))
                    {
                        this.editing = PartyMemberDraft.Of(member);
                        this.session.ForgetPartyOutcome();
                    }

                    ImGui.SameLine();
                    if (UiKit.IconButton("##remove", FontAwesomeIcon.UserMinus, "Take them out of the party."))
                    {
                        this.confirm = $"remove{member.Id}";
                    }
                }
            });
        }

        if (!party.CanEdit)
        {
            return;
        }

        ImGui.Spacing();
        if (this.editing == null)
        {
            if (party.IsFull)
            {
                UiText.Wrapped(UiKit.Grey, $"The party is full: a party has {SavedParty.MaxMembers} at most.");
            }
            else if (ImGui.Button("Add someone"))
            {
                this.editing = PartyMemberDraft.New();
                this.session.ForgetPartyOutcome();
            }

            return;
        }

        this.DrawEditor(party, this.editing, snapshot);
    }

    private void DrawEditor(SavedParty party, PartyMemberDraft draft, SessionSnapshot snapshot)
    {
        var busy = snapshot.PartyManagement.Busy != null;
        var changing = draft.MemberId is { } changedId ? party.Members.FirstOrDefault(m => m.Id == changedId) : null;
        UiKit.Framed(() =>
        {
            ImGui.TextUnformatted(changing == null ? "Add someone" : $"Change {changing.Describe()}");

            // Who: one of your characters, unless you're in it already as someone else; the character they are; or by name.
            var yours = snapshot.Me?.Characters ?? [];
            var youAre = party.Members.FirstOrDefault(m => m.You);
            var offerYours = youAre == null || youAre.Id == draft.MemberId;
            var kept = changing is { Character: { } keptId, You: false } ? (keptId, changing.Describe()) : ((int, string)?)null;
            var who = draft.Character is { } chosen
                ? yours.FirstOrDefault(c => c.Id == chosen) is { } mine ? $"You: {mine.NameWithWorld}" : kept?.Item2 ?? "A character"
                : "Someone else, by name";
            Label("Who");
            ImGui.SetNextItemWidth(260 * UiKit.Scale);
            using (var combo = ImRaii.Combo("##who", who))
            {
                if (combo.Success)
                {
                    if (ImGui.Selectable("Someone else, by name", draft.Character == null))
                    {
                        draft.Character = null;
                    }

                    if (kept is { } k && ImGui.Selectable($"{k.Item2}##kept", draft.Character == k.Item1))
                    {
                        draft.Character = k.Item1;
                    }

                    if (offerYours)
                    {
                        foreach (var character in yours)
                        {
                            if (ImGui.Selectable($"You: {character.NameWithWorld}##c{character.Id}", draft.Character == character.Id))
                            {
                                draft.Character = character.Id;
                            }
                        }
                    }
                }
            }

            if (!offerYours)
            {
                ImGui.SameLine();
                ImGui.TextDisabled("(you're in it already)");
            }

            if (draft.Character == null)
            {
                this.DrawByName(draft);
            }

            Label("Jobs");
            ImGui.BeginGroup();
            foreach (var row in JobRows)
            {
                var firstInRow = true;
                foreach (var job in row)
                {
                    if (!firstInRow)
                    {
                        ImGui.SameLine(0, 4 * UiKit.Scale);
                    }

                    firstInRow = false;
                    var order = draft.OrderOf(job);
                    if (this.icons.Toggle(job, order != null, order: draft.Jobs.Count > 1 ? order : null))
                    {
                        draft.Toggle(job);
                    }
                }
            }

            if (draft.Jobs.Count > 1)
            {
                ImGui.TextColored(UiKit.Grey, "Numbered in the order they'd rather play them.");
                UiKit.Tooltip("When the first one's seat is taken, the next one is tried. To move a job to the end, click it off and on again.");
            }

            ImGui.EndGroup();

            Label("Position");
            ImGui.SetNextItemWidth(120 * UiKit.Scale);
            using (var combo = ImRaii.Combo("##position", draft.Position ?? "Anywhere"))
            {
                if (combo.Success)
                {
                    if (ImGui.Selectable("Anywhere", draft.Position == null))
                    {
                        draft.Position = null;
                    }

                    foreach (var position in draft.PositionsTaken)
                    {
                        if (ImGui.Selectable(position, draft.Position == position))
                        {
                            draft.Position = position;
                        }
                    }
                }
            }

            UiKit.Tooltip(draft.Jobs.Count == 0 ? "Pick their jobs first: the positions are the ones their jobs play." : "Where they'd rather stand, when it's free.");

            var problem = draft.Problem;
            if (problem != null)
            {
                UiText.Wrapped(UiKit.Orange, problem);
            }

            using (ImRaii.Disabled(busy || problem != null))
            {
                if (UiKit.ColoredButton(changing == null ? "Add to the party" : "Save", UiKit.PrimaryButton) && problem == null && !busy)
                {
                    this.session.SavePartyMember(party.Id, draft.MemberId, draft.ToRequest());
                    this.editing = null;
                }
            }

            ImGui.SameLine();
            if (ImGui.Button("Cancel"))
            {
                this.editing = null;
            }
        });
    }

    /// <summary>Their name and world, typed or taken from someone in your game party.</summary>
    private void DrawByName(PartyMemberDraft draft)
    {
        var name = draft.Name;
        Label("Name");
        ImGui.SetNextItemWidth(200 * UiKit.Scale);
        if (ImGui.InputTextWithHint("##name", "Optional", ref name, PartyMemberDraft.NameLength))
        {
            draft.Name = name;
        }

        ImGui.SameLine();
        var world = draft.World;
        ImGui.SetNextItemWidth(120 * UiKit.Scale);
        if (ImGui.InputTextWithHint("##world", "World, optional", ref world, PartyMemberDraft.WorldLength))
        {
            draft.World = world;
        }

        var others = this.partyProvider.Capture().Members.Where(m => !m.IsLocalPlayer).ToList();
        if (others.Count == 0)
        {
            return;
        }

        using var indent = ImRaii.PushIndent(LabelWidth, false);
        ImGui.SetNextItemWidth(200 * UiKit.Scale);
        using var combo = ImRaii.Combo("##fromparty", "Fill in from your party");
        UiKit.Tooltip("Fills in someone from your party in game: their name, world and the job they're on.");
        if (!combo.Success)
        {
            return;
        }

        foreach (var member in others)
        {
            if (ImGui.Selectable($"{member.Name}@{member.World}{(member.JobCode != null ? $" ({member.JobCode})" : "")}"))
            {
                draft.Name = member.Name;
                draft.World = member.World;
                if (member.JobCode != null && !draft.Plays(member.JobCode))
                {
                    draft.Toggle(member.JobCode);
                }
            }
        }
    }

    private void DrawSharing(SavedParty party, PartyManagementStatus manage)
    {
        var busy = manage.Busy != null;
        UiText.Wrapped(UiKit.Grey, "Co-owners change it as its owner does, and invite members. Members only use it, to look for a party or recruit.");
        ImGui.Spacing();

        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(party.Owner?.Describe() ?? "Someone without a character");
        ImGui.SameLine();
        UiKit.Chip("Owner", RoleColor(SavedPartyRoles.Owner));
        if (party.IsOwner)
        {
            ImGui.SameLine();
            ImGui.TextDisabled("(you)");
        }

        foreach (var access in party.Access)
        {
            using var id = ImRaii.PushId($"a{access.User.Id}");
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(access.User.Character != null ? access.User.Describe() : "Someone without a character");
            ImGui.SameLine();
            UiKit.Chip(SavedPartyRoles.Label(access.Role), RoleColor(access.Role));
            if (access.You)
            {
                ImGui.SameLine();
                ImGui.TextDisabled("(you)");
            }

            var key = $"access{access.User.Id}";
            if (this.confirm == key)
            {
                ImGui.SameLine();
                ImGui.TextColored(UiKit.Orange, access.You ? "Leave the party?" : "Take it away from them?");
                ImGui.SameLine();
                using (ImRaii.Disabled(busy))
                {
                    if (UiKit.ColoredButton(access.You ? "Leave" : "Take it away", UiKit.DeclineButton, small: true))
                    {
                        if (access.You)
                        {
                            this.session.LeaveParty(party);
                        }
                        else
                        {
                            this.session.RemovePartyAccess(party.Id, access);
                        }

                        this.confirm = null;
                    }
                }

                ImGui.SameLine();
                if (ImGui.SmallButton("Cancel"))
                {
                    this.confirm = null;
                }

                continue;
            }

            var canTake = SavedPartyRoles.CanGrant(party.Role, access.Role);
            if (!party.IsOwner && !canTake && !access.You)
            {
                continue;
            }

            UiKit.RightAligned($"##access{access.User.Id}", () =>
            {
                using var disabled = ImRaii.Disabled(busy);
                if (party.IsOwner)
                {
                    var other = access.Role == SavedPartyRoles.Member ? SavedPartyRoles.CoOwner : SavedPartyRoles.Member;
                    if (ImGui.SmallButton(other == SavedPartyRoles.CoOwner ? "Make co-owner" : "Make member"))
                    {
                        this.session.ChangePartyRole(party.Id, access, other);
                    }

                    ImGui.SameLine();
                }

                if (canTake && ImGui.SmallButton("Take it away"))
                {
                    this.confirm = key;
                }

                if (access.You && ImGui.SmallButton("Leave the party"))
                {
                    this.confirm = key;
                }
            });
        }

        if (!party.CanEdit)
        {
            return;
        }

        ImGui.Spacing();
        UiKit.SectionStart("Invite links");
        UiKit.SectionEnd();
        if (manage.InvitesFor != party.Id)
        {
            this.session.LoadPartyInvites(party.Id);
        }

        if (manage.NewInvite is { } made && made.PartyId == party.Id)
        {
            UiKit.Framed(() =>
            {
                ImGui.TextColored(UiKit.Green, $"Your invite link, for a {SavedPartyRoles.Label(made.Role).ToLowerInvariant()}. Copy it now and send it to them yourself: it isn't shown again.");
                var url = made.Url;
                ImGui.SetNextItemWidth(-UiKit.ButtonWidth("Copied ✓") - UiKit.ButtonWidth("Done") - (ImGui.GetStyle().ItemSpacing.X * 2));
                ImGui.InputText("##link", ref url, 400, ImGuiInputTextFlags.ReadOnly | ImGuiInputTextFlags.AutoSelectAll);
                ImGui.SameLine();
                var copied = this.copiedAt is { } at && DateTimeOffset.UtcNow - at < TimeSpan.FromSeconds(3);
                if (ImGui.Button(copied ? "Copied ✓" : "Copy"))
                {
                    ImGui.SetClipboardText(made.Url);
                    this.copiedAt = DateTimeOffset.UtcNow;
                }

                ImGui.SameLine();
                if (ImGui.Button("Done"))
                {
                    this.session.ForgetNewInvite();
                }
            }, UiKit.Green);
        }

        // Who it lets in: its owner invites co-owners too, a co-owner only members.
        if (party.IsOwner)
        {
            Label("Invite as");
            ImGui.SetNextItemWidth(130 * UiKit.Scale);
            using (var combo = ImRaii.Combo("##inviterole", SavedPartyRoles.Label(this.inviteRole)))
            {
                if (combo.Success)
                {
                    foreach (var role in new[] { SavedPartyRoles.Member, SavedPartyRoles.CoOwner })
                    {
                        if (ImGui.Selectable(SavedPartyRoles.Label(role), this.inviteRole == role))
                        {
                            this.inviteRole = role;
                        }
                    }
                }
            }

            UiKit.Tooltip("A member only uses the party. A co-owner changes it and invites members, as you do.");
        }

        Label("Works for");
        ImGui.SetNextItemWidth(130 * UiKit.Scale);
        using (var combo = ImRaii.Combo("##expiry", Expiries[this.expiry].Label))
        {
            if (combo.Success)
            {
                for (var i = 0; i < Expiries.Length; i++)
                {
                    if (ImGui.Selectable(Expiries[i].Label, i == this.expiry))
                    {
                        this.expiry = i;
                    }
                }
            }
        }

        ImGui.SameLine();
        ImGui.TextUnformatted("and lets in");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(190 * UiKit.Scale);
        using (var combo = ImRaii.Combo("##uses", UseLimits[this.uses].Label))
        {
            if (combo.Success)
            {
                for (var i = 0; i < UseLimits.Length; i++)
                {
                    if (ImGui.Selectable(UseLimits[i].Label, i == this.uses))
                    {
                        this.uses = i;
                    }
                }
            }
        }

        using (ImRaii.PushIndent(LabelWidth, false))
        {
            using (ImRaii.Disabled(busy))
            {
                if (UiKit.ColoredButton("Make a link", UiKit.PrimaryButton))
                {
                    var role = party.IsOwner ? this.inviteRole : SavedPartyRoles.Member;
                    this.session.CreatePartyInvite(party.Id, new PartyInviteRequest(role, Expiries[this.expiry].Value, UseLimits[this.uses].Value));
                }
            }

            UiKit.Tooltip("Nobody is looked up: you send the link yourself, and whoever opens it joins, on the website or in the plugin.");
        }

        ImGui.Spacing();
        ImGui.TextUnformatted("Links waiting");
        if (manage.InvitesFor == party.Id && manage.InvitesBusy && manage.Invites == null)
        {
            ImGui.TextDisabled("Loading the links…");
        }
        else if (manage.InvitesFor == party.Id && manage.InvitesError != null)
        {
            UiText.Error($"Couldn't load the links: {manage.InvitesError}");
            if (ImGui.SmallButton("Try again"))
            {
                this.session.LoadPartyInvites(party.Id);
            }
        }
        else if (manage.InvitesFor == party.Id && manage.Invites is { Count: 0 })
        {
            ImGui.TextDisabled("None: every link expired, let in as many as it allows, or was revoked.");
        }

        foreach (var invite in manage.InvitesFor == party.Id ? manage.Invites ?? [] : [])
        {
            using var id = ImRaii.PushId($"i{invite.Id}");
            ImGui.AlignTextToFramePadding();
            UiKit.Chip(SavedPartyRoles.Label(invite.Role), RoleColor(invite.Role));
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            var joined = invite.MaxUses is { } max ? $"{invite.Uses} of {max} joined" : $"{invite.Uses} joined";
            ImGui.TextUnformatted($"{joined}, works {Until(invite.ExpiresAt)}");
            UiKit.Tooltip(invite.CreatedBy != null ? $"Made by {invite.CreatedBy.Describe()}." : null);
            UiKit.RightAligned($"##revoke{invite.Id}", () =>
            {
                using var disabled = ImRaii.Disabled(busy);
                if (ImGui.SmallButton("Revoke"))
                {
                    this.session.RevokePartyInvite(party.Id, invite.Id);
                }
            });
        }
    }

    private void DrawSettings(SavedParty party, PartyManagementStatus manage)
    {
        var busy = manage.Busy != null;
        if (party.CanEdit)
        {
            if (this.renameFor != party.Id)
            {
                this.renameFor = party.Id;
                this.rename = party.Name;
            }

            Label("Name");
            ImGui.SetNextItemWidth(260 * UiKit.Scale);
            var enter = ImGui.InputText("##rename", ref this.rename, 100, ImGuiInputTextFlags.EnterReturnsTrue);
            ImGui.SameLine();
            var changed = this.rename.Trim().Length > 0 && this.rename.Trim() != party.Name;
            using (ImRaii.Disabled(busy || !changed))
            {
                if ((ImGui.Button("Rename ↵") || enter) && changed && !busy)
                {
                    this.session.RenameParty(party.Id, this.rename.Trim());
                }
            }
        }

        ImGui.Spacing();
        if (party.IsOwner)
        {
            this.DrawDangerous(party, "delete", "Delete the party", $"Delete {party.Name} for everyone who has it? This can't be undone.", "Delete it", busy, () => this.session.DeleteParty(party));
        }
        else
        {
            this.DrawDangerous(party, "leave", "Leave the party", $"Leave {party.Name}? You'd need a new link to get it back.", "Leave", busy, () => this.session.LeaveParty(party));
        }

        ImGui.Spacing();
        if (ImGui.SmallButton("Open My parties on the website"))
        {
            Util.OpenLink(WebsiteLinks.Parties(this.config.GetWebsiteUrl()));
        }
    }

    private void DrawDangerous(SavedParty party, string what, string button, string question, string yes, bool busy, Action act)
    {
        var key = $"{what}{party.Id}";
        if (this.confirm != key)
        {
            using var disabled = ImRaii.Disabled(busy);
            if (ImGui.Button(button))
            {
                this.confirm = key;
            }

            return;
        }

        UiText.Wrapped(UiKit.Orange, question);
        using (ImRaii.Disabled(busy))
        {
            if (UiKit.ColoredButton(yes, UiKit.DeclineButton))
            {
                act();
                this.confirm = null;
            }
        }

        ImGui.SameLine();
        if (ImGui.Button("Cancel"))
        {
            this.confirm = null;
        }
    }

    private void DrawFooter(PartyManagementStatus manage)
    {
        ImGui.AlignTextToFramePadding();
        if (manage.Busy != null)
        {
            ImGui.TextDisabled(manage.Busy);
        }
        else if (manage.Error != null)
        {
            ImGui.TextColored(UiKit.Red, manage.Error);
        }
        else if (manage.Done != null)
        {
            ImGui.TextColored(UiKit.Green, manage.Done);
        }
        else
        {
            ImGui.TextDisabled("Changes go to pfsear.ch as you make them.");
        }

        UiKit.RightAligned("##reload", () =>
        {
            using var disabled = ImRaii.Disabled(this.session.GetSnapshot().Parties.Busy);
            if (UiKit.IconButton("##reloadparties", FontAwesomeIcon.Redo, "Loads your saved parties from pfsear.ch again, after a change on the website or by someone else."))
            {
                this.session.LoadParties();
            }
        });
    }

    /// <summary>Selects the party a make or join just added, once it's in the list.</summary>
    private void SelectNew(IReadOnlyList<SavedParty> parties)
    {
        if (this.selectNewAmong is not { } known)
        {
            return;
        }

        var manage = this.session.GetSnapshot().PartyManagement;
        if (parties.FirstOrDefault(p => !known.Contains(p.Id)) is { } added)
        {
            this.Select(added.Id);
            this.selectNewAmong = null;
        }
        else if (manage.Busy == null)
        {
            this.selectNewAmong = null;
        }
    }

    public void Select(int? partyId)
    {
        if (partyId == this.selectedId)
        {
            return;
        }

        this.selectedId = partyId;
        this.editing = null;
        this.confirm = null;
        this.session.ForgetPartyOutcome();
    }

    private static Vector4 RoleColor(string role) => role switch
    {
        SavedPartyRoles.Owner => UiKit.Yellow,
        SavedPartyRoles.CoOwner => new Vector4(0.45f, 0.65f, 1f, 1),
        _ => UiKit.Grey,
    };

    private static string Until(DateTimeOffset at)
    {
        var left = at - DateTimeOffset.UtcNow;
        if (left < TimeSpan.FromHours(1))
        {
            return $"{Math.Max(1, (int)left.TotalMinutes)} more min";
        }

        return left < TimeSpan.FromDays(1) ? $"{(int)left.TotalHours} more h" : $"until {at.ToLocalTime():d MMM HH:mm}";
    }

    private static float LabelWidth => 90 * UiKit.Scale;

    private static void Label(string text)
    {
        var x = ImGui.GetCursorPosX();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(text);
        ImGui.SameLine();
        ImGui.SetCursorPosX(MathF.Max(ImGui.GetCursorPosX(), x + LabelWidth));
    }
}
