using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using PfSearch.Core.Drafting;
using PfSearch.Game;

namespace PfSearch.Windows;

/// <summary>A button with the duty picked, and a popup to search the game's duties and pick another. Framework (draw) thread.</summary>
internal sealed class DutyPicker(GameLookups gameData)
{
    private const string Popup = "##duties";
    private const int RowsShown = 12;
    private const float Width = 460;

    private string search = "";
    private string? searched;
    private IReadOnlyList<PlannableDuty> found = [];
    private int highlighted;
    private bool opening;
    private bool scroll;

    /// <summary>Opens the popup the next time it's drawn.</summary>
    public void Open() => this.opening = true;

    /// <param name="duty">The one picked, or null for none in particular.</param>
    /// <returns>Whether another was picked, and which.</returns>
    public (bool Changed, PlannableDuty? Duty) Draw(PlannableDuty? duty)
    {
        if (ImGui.Button($"{duty?.Name ?? "Pick a duty…"}###duty") || this.opening)
        {
            this.opening = false;
            this.search = "";
            this.searched = null;
            ImGui.OpenPopup(Popup);
        }

        var below = new Vector2(ImGui.GetItemRectMin().X, ImGui.GetItemRectMax().Y + ImGui.GetStyle().ItemInnerSpacing.Y);
        UiKit.Tooltip(duty != null ? "Click to pick another." : "Or leave it, for no duty in particular.");
        ImGui.SetNextWindowPos(below, ImGuiCond.Appearing);
        // The arrow keys move the highlight, never the focus away from the search.
        using var popup = ImRaii.Popup(Popup, ImGuiWindowFlags.NoNavInputs);
        if (!popup.Success)
        {
            return (false, null);
        }

        if (ImGui.IsKeyPressed(ImGuiKey.Escape))
        {
            ImGui.CloseCurrentPopup();
            return (false, null);
        }

        if (ImGui.IsWindowAppearing())
        {
            ImGui.SetKeyboardFocusHere();
        }

        ImGui.SetNextItemWidth(Width * UiKit.Scale);
        var enter = ImGui.InputTextWithHint("##search", "Search, like \"DMU\" or \"m4 savage\"", ref this.search, 100, ImGuiInputTextFlags.EnterReturnsTrue);
        if (this.searched != this.search)
        {
            this.searched = this.search;
            this.found = PlannableDuty.Search(gameData.Duties(), this.search);
            this.highlighted = 0;
            this.scroll = true;
        }

        this.MoveHighlight();
        var picked = this.DrawList(duty);
        if (enter && picked == null && this.found.Count > 0)
        {
            picked = this.found[this.highlighted];
        }

        ImGui.TextDisabled("Up and Down to move, Enter to pick");
        var none = false;
        if (duty != null)
        {
            UiKit.RightAligned("##none", () => none = ImGui.SmallButton("No duty in particular"));
        }

        if (picked == null && !none)
        {
            return (false, null);
        }

        ImGui.CloseCurrentPopup();
        return (none || picked != duty, picked);
    }

    private void MoveHighlight()
    {
        var by = (ImGui.IsKeyPressed(ImGuiKey.DownArrow) ? 1 : 0) - (ImGui.IsKeyPressed(ImGuiKey.UpArrow) ? 1 : 0);
        if (by != 0 && this.found.Count > 0)
        {
            this.highlighted = Math.Clamp(this.highlighted + by, 0, this.found.Count - 1);
            this.scroll = true;
        }
    }

    private PlannableDuty? DrawList(PlannableDuty? duty)
    {
        var row = ImGui.GetTextLineHeightWithSpacing();
        using var list = ImRaii.Child("##list", new Vector2(Width * UiKit.Scale, row * RowsShown), true, ImGuiWindowFlags.NoNav);
        if (!list.Success)
        {
            return null;
        }

        if (this.found.Count == 0)
        {
            UiText.Wrapped(UiKit.Grey, $"No duty matches \"{this.search}\".");
            if (ImGui.Button("Clear search"))
            {
                this.search = "";
            }

            return null;
        }

        if (this.scroll)
        {
            this.scroll = false;
            var top = this.highlighted * row;
            var height = ImGui.GetWindowHeight() - (ImGui.GetStyle().WindowPadding.Y * 2);
            if (top < ImGui.GetScrollY())
            {
                ImGui.SetScrollY(top);
            }
            else if (top + row > ImGui.GetScrollY() + height)
            {
                ImGui.SetScrollY(top + row - height);
            }
        }

        // Only the rows in view are drawn, of the hundreds there are.
        var first = Math.Clamp((int)(ImGui.GetScrollY() / row), 0, this.found.Count - 1);
        var last = Math.Min(this.found.Count, first + RowsShown + 2);
        var start = ImGui.GetCursorPosY();
        PlannableDuty? picked = null;
        for (var i = first; i < last; i++)
        {
            ImGui.SetCursorPosY(start + (i * row));
            var option = this.found[i];
            using var id = ImRaii.PushId(option.Id);
            if (ImGui.Selectable(option.Name, i == this.highlighted, ImGuiSelectableFlags.DontClosePopups | ImGuiSelectableFlags.AllowItemOverlap))
            {
                picked = option;
            }

            var category = option == duty ? "picked" : option.Category;
            ImGui.SameLine(ImGui.GetContentRegionMax().X - ImGui.CalcTextSize(category).X);
            ImGui.TextDisabled(category);
        }

        ImGui.SetCursorPosY(start + (this.found.Count * row));
        ImGui.Dummy(Vector2.Zero);
        return picked;
    }
}
