using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using PfSearch.Core.Model;
using PfSearch.Services;

namespace PfSearch.Windows;

/// <summary>The button saying who sees a recruitment on pfsear.ch, and its popup to change that.</summary>
internal sealed class AudiencePicker(ShareableCharacterSearch characters)
{
    private const float Width = 330;

    private AudienceDraft? draft;
    private string search = "";

    /// <param name="audience">Null when the server doesn't say.</param>
    /// <param name="unsupported">Why it can't be changed, or null when it can.</param>
    /// <param name="apply">What the button that takes the change says.</param>
    /// <returns>The audience picked, when it was just changed.</returns>
    public Audience? Draw(string label, Audience? audience, string? unsupported, bool busy, string apply)
    {
        using var id = ImRaii.PushId("audience");
        using (ImRaii.Disabled(busy || unsupported != null))
        {
            if (busy ? ImGui.Button("Saving…") : UiKit.MenuButton(label))
            {
                this.draft = new AudienceDraft(audience ?? Audience.Everyone);
                this.search = "";
                characters.Reset();
                ImGui.OpenPopup("##who");
            }
        }

        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip(unsupported ?? Explain(audience ?? Audience.Everyone));
        }

        using var popup = ImRaii.Popup("##who");
        return popup.Success && this.draft is { } d ? this.DrawPopup(d, apply) : null;
    }

    private static string Explain(Audience audience)
    {
        var text = "The recruitment's visibility on pfsear.ch. Click to change it.\nYour Party Finder listing stays as it is.";
        if (!audience.Private)
        {
            return text;
        }

        text += "\n\nIts leaders and those registered always see it.";
        foreach (var character in audience.SharedWith)
        {
            text += "\n" + character.NameWithWorld;
        }

        return text;
    }

    private Audience? DrawPopup(AudienceDraft d, string apply)
    {
        ImGui.TextUnformatted("Visibility on pfsear.ch");
        if (ImGui.RadioButton("Everyone", !d.Private))
        {
            d.Private = false;
        }

        if (ImGui.RadioButton("Only the characters I pick", d.Private))
        {
            d.Private = true;
        }

        UiKit.Tooltip("Members see it through any of their characters picked here.\nIts leaders and those registered always see it.");
        if (d.Private)
        {
            this.DrawCharacters(d);
            var openToLink = d.OpenToLink;
            if (ImGui.Checkbox("Anyone with the link can open it too", ref openToLink))
            {
                d.OpenToLink = openToLink;
            }

            UiKit.Tooltip("It stays out of the list for them, but anyone you give the link to can see it,\nand members can reserve a spot.");
        }

        ImGui.Spacing();
        Audience? picked = null;
        using (ImRaii.Disabled(!d.Changed))
        {
            if (UiKit.ColoredButton(apply, UiKit.PrimaryButton))
            {
                picked = d.ToAudience();
                ImGui.CloseCurrentPopup();
            }
        }

        ImGui.SameLine();
        if (ImGui.Button("Cancel"))
        {
            ImGui.CloseCurrentPopup();
        }

        return picked;
    }

    private void DrawCharacters(AudienceDraft d)
    {
        ImGui.SetNextItemWidth(Width * UiKit.Scale);
        ImGui.InputTextWithHint("##search", "Find a character by name", ref this.search, 60);

        var query = this.search.Trim();
        var found = characters.For(query);
        using var background = ImRaii.PushColor(ImGuiCol.ChildBg, UiKit.FrameBackground);
        using var list = ImRaii.Child("##characters", new Vector2(Width * UiKit.Scale, ImGui.GetFrameHeightWithSpacing() * 6), true);
        if (!list.Success)
        {
            return;
        }

        var rows = d.Rows(query.Length > 0, found.Characters ?? []);
        foreach (var character in rows)
        {
            using var id = ImRaii.PushId(character.LodestoneId);
            var picked = d.IsPicked(character);
            if (ImGui.Checkbox(character.Name, ref picked))
            {
                d.Toggle(character);
            }

            ImGui.SameLine();
            ImGui.TextDisabled(character.World);
        }

        if (found.Error != null)
        {
            UiText.Error(found.Error);
        }
        else if (found.Characters == null)
        {
            ImGui.TextDisabled(query.Length > 0 ? "Searching…" : "Loading your friends…");
        }
        else if (rows.Count == 0)
        {
            UiText.Wrapped(UiKit.Grey, query.Length > 0
                ? $"Nobody who can use recruitments on pfsear.ch has \"{query}\" in their name."
                : "None of your friends on pfsear.ch can use recruitments. Find others by name.");
        }
    }
}
