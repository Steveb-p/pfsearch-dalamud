using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Info;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Tenebris.Core.Importing;
using Tenebris.Core.Model;

namespace Tenebris.Game;

/// <summary>A row of the game's Friend List as it's on screen: its left edge, halfway down. Game coordinates.</summary>
internal sealed record FriendListRow(GameCharacter Friend, Vector2 Left, float Scale);

/// <summary>
/// Reads which friend each visible row of the game's Friend List shows. Only reads, never writes to the game's nodes,
/// and leaves out a row unless its place in the list and the name in it agree. Draw thread.
/// </summary>
/// <remarks>
/// Rows are a pool the list recycles as it scrolls, so a row's own <c>ListItemIndex</c> says which friend it shows: the
/// index for <c>InfoProxyFriendList.GetEntry</c>, which follows the window's order and group filter.
/// <c>ItemRendererList</c> has an entry for every friend, and they share the few rows in the pool; a spare row stays visible on top of another.
/// TODO(in-game): confirm with "Dump Friend List rows": sorted, with a group filter, and with abbreviated names.
/// </remarks>
internal sealed unsafe class FriendListRows(IGameGui gameGui, GameLookups gameData)
{
    private const string FriendListAddon = "FriendList";
    private const int DeepestText = 3;

    public bool IsOpen => GameUi.IsAddonOpen(gameGui, FriendListAddon);

    public List<FriendListRow> Visible() => this.Read(null);

    /// <summary>For the debug section: every row, the friend at its place, and its texts.</summary>
    public List<string> Dump()
    {
        var lines = new List<string>();
        if (!this.IsOpen)
        {
            lines.Add("Open the Friend List first.");
            return lines;
        }

        var rows = this.Read(lines);
        lines.Add($"{rows.Count} rows would get a badge if they're on the pfsear.ch friend list.");
        return lines;
    }

    private List<FriendListRow> Read(List<string>? dump)
    {
        var rows = new List<FriendListRow>();
        var addon = (AddonFriendList*)GameUi.GetReadyAddon(gameGui, FriendListAddon);
        var proxy = InfoProxyFriendList.Instance();
        if (addon == null || proxy == null || !IsShown(addon->FriendList) || addon->FriendList->ItemRendererList == null)
        {
            return rows;
        }

        var unit = (AtkUnitBase*)addon;
        var list = addon->FriendList;
        var scale = unit->Scale;
        var (listMin, listMax) = Bounds(&list->OwnerNode->AtkResNode, scale);
        dump?.Add($"length={list->ListLength} renderers={list->AllocatedItemRendererListLength} friends={proxy->GetEntryCount()} filter={proxy->FilterGroup} scale={scale} at {listMin.X:0},{listMin.Y:0}-{listMax.X:0},{listMax.Y:0}");
        var found = new List<(FriendListRow Row, RowPlace Place)>();
        var places = new List<RowPlace>();
        var rowHeight = 0f;
        var seen = new HashSet<nint>();
        for (var i = 0; i < Math.Min(list->ListLength, list->AllocatedItemRendererListLength); i++)
        {
            var renderer = list->ItemRendererList[i].AtkComponentListItemRenderer;
            if (renderer == null || !seen.Add((nint)renderer) || renderer->OwnerNode == null || !IsShown(&renderer->OwnerNode->AtkResNode) || renderer->ListItemIndex < 0)
            {
                continue;
            }

            var entry = (uint)renderer->ListItemIndex < proxy->GetEntryCount() ? proxy->GetEntry((uint)renderer->ListItemIndex) : null;
            var name = entry == null ? "" : entry->NameString.Trim();
            var texts = new List<string>();
            AddTexts(&renderer->OwnerNode->Component->UldManager, texts, 0);
            var (min, max) = Bounds(&renderer->OwnerNode->AtkResNode, scale);
            var left = new Vector2(min.X, (min.Y + max.Y) / 2);
            var covered = left.Y < listMin.Y || left.Y > listMax.Y || IsCovered(unit, left);
            var matches = RowName.IsIn(texts, name);
            dump?.Add($"  [{i}] row {renderer->ListItemIndex} -> '{name}': {(matches ? "match" : "NAME DIFFERS")}{(covered ? ", covered" : "")} at {min.X:0},{min.Y:0}-{max.X:0},{max.Y:0} texts: {string.Join(" | ", texts)}");
            var place = new RowPlace(renderer->ListItemIndex, min.Y);
            places.Add(place);
            rowHeight = max.Y - min.Y;
            if (matches && !covered)
            {
                found.Add((new FriendListRow(new GameCharacter(name, gameData.WorldName(entry->HomeWorld)), left, scale), place));
            }
        }

        if (RowPlaces.FirstTop(places, rowHeight) is not { } firstTop)
        {
            return rows;
        }

        foreach (var (row, place) in found)
        {
            if (RowPlaces.IsInPlace(place, rowHeight, firstTop))
            {
                rows.Add(row);
            }
            else
            {
                dump?.Add($"  row {place.Item} -> '{row.Friend.Name}' is a spare one, out of its place.");
            }
        }

        return rows;
    }

    private static bool IsShown(AtkComponentList* list) => list != null && list->OwnerNode != null && IsShown(&list->OwnerNode->AtkResNode);

    private static bool IsShown(AtkResNode* node)
    {
        for (var depth = 0; node != null && depth < 32; node = node->ParentNode, depth++)
        {
            if (!node->IsVisible())
            {
                return false;
            }
        }

        return true;
    }

    private static (Vector2 Min, Vector2 Max) Bounds(AtkResNode* node, float scale)
    {
        var min = new Vector2(node->ScreenX, node->ScreenY);
        return (min, min + (new Vector2(node->Width, node->Height) * scale));
    }

    private static void AddTexts(AtkUldManager* uld, List<string> texts, int depth)
    {
        for (var i = 0; i < uld->NodeListCount; i++)
        {
            var node = uld->NodeList[i];
            if (node == null || !node->IsVisible())
            {
                continue;
            }

            if (node->Type == NodeType.Text)
            {
                var text = SeString.Parse(((AtkTextNode*)node)->NodeText.AsSpan()).TextValue;
                if (!string.IsNullOrWhiteSpace(text))
                {
                    texts.Add(text);
                }
            }
            else if ((ushort)node->Type >= 1000 && depth < DeepestText && ((AtkComponentNode*)node)->Component != null)
            {
                AddTexts(&((AtkComponentNode*)node)->Component->UldManager, texts, depth + 1);
            }
        }
    }

    /// <summary>
    /// Whether another game window is drawn over that point, the Social window around the list aside.
    /// TODO(in-game): confirm a higher DrawOrderIndex within a layer is in front.
    /// </summary>
    private static bool IsCovered(AtkUnitBase* unit, Vector2 point)
    {
        var manager = RaptureAtkUnitManager.Instance();
        if (manager == null)
        {
            return false;
        }

        ref var loaded = ref manager->AtkUnitManager.AllLoadedUnitsList;
        for (var i = 0; i < Math.Min(loaded.Count, loaded.Entries.Length); i++)
        {
            var other = loaded.Entries[i].Value;
            if (other == null || other == unit || !other->IsVisible || other->WindowNode == null || other->Id == unit->ParentId || other->Id == unit->HostId
                || other->DepthLayer < unit->DepthLayer || (other->DepthLayer == unit->DepthLayer && other->DrawOrderIndex <= unit->DrawOrderIndex))
            {
                continue;
            }

            if (point.X >= other->X && point.X <= other->X + other->GetScaledWidth(true) && point.Y >= other->Y && point.Y <= other->Y + other->GetScaledHeight(true))
            {
                return true;
            }
        }

        return false;
    }
}
