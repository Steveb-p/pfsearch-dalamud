using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using PfSearch.Core.Importing;
using PfSearch.Core.Model;

namespace PfSearch.Windows;

/// <summary>Who you play with, and who you don't: the saved parties, and the friend list and blacklist on pfsear.ch, a tab for each.</summary>
internal sealed class PeopleWindow : Window
{
    private readonly Configuration config;
    private readonly ConnectPanel connect;
    private readonly SavedPartiesPanel parties;
    private readonly CharacterListsPanel lists;

    // Whether both were loaded since it opened: only once there's a token.
    private bool loaded;

    // A tab to switch to on the next draw.
    private Tab? select;

    public PeopleWindow(Configuration config, ConnectPanel connect, SavedPartiesPanel parties, CharacterListsPanel lists)
        : base("Friends and parties###TenebrisPeople")
    {
        this.config = config;
        this.connect = connect;
        this.parties = parties;
        this.lists = lists;
        this.SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(680, 460),
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
        };
    }

    private enum Tab
    {
        Parties,
        Friends,
        Blacklist,
    }

    public void Show()
    {
        this.IsOpen = true;
        this.BringToFront();
    }

    /// <summary>Opens it on the saved parties, on the party when one is given.</summary>
    public void ShowParties(int? partyId = null)
    {
        if (partyId != null)
        {
            this.parties.Select(partyId);
        }

        this.select = Tab.Parties;
        this.Show();
    }

    public void ShowList(CharacterList list)
    {
        this.select = list == CharacterList.Friends ? Tab.Friends : Tab.Blacklist;
        this.Show();
    }

    public override void OnOpen() => this.loaded = false;

    public override void Draw()
    {
        if (!this.config.GetConnection().IsComplete)
        {
            this.connect.DrawInstead("use your saved parties, friend list and blacklist");
            return;
        }

        if (!this.loaded)
        {
            this.loaded = true;
            this.parties.Load();
            this.lists.Load();
        }

        using var tabs = ImRaii.TabBar("##people");
        if (!tabs.Success)
        {
            return;
        }

        var switchTo = this.select;
        this.select = null;
        DrawTab("Saved parties", Tab.Parties, switchTo, this.parties.Draw);
        DrawTab("Friend list", Tab.Friends, switchTo, () => this.lists.Draw(CharacterList.Friends));
        DrawTab("Blacklist", Tab.Blacklist, switchTo, () => this.lists.Draw(CharacterList.Blacklist));
    }

    private static void DrawTab(string label, Tab tab, Tab? select, Action body)
    {
        using var item = ImRaii.TabItem(label, select == tab ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None);
        if (item.Success)
        {
            body();
        }
    }
}
