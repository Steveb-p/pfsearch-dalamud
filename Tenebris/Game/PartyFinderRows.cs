using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Tenebris.Core.Browsing;

namespace Tenebris.Game;

/// <summary>A listing in the Party Finder's list as it's on screen, clipped to the list. Game coordinates: from the game window's top left.</summary>
internal sealed record ListedRow(MarkedListing Marked, Vector2 Min, Vector2 Max);

/// <summary>
/// Reads which listing each visible row of the Party Finder's list shows. Only reads, never writes to the game's nodes,
/// and leaves out a row unless its place in the list and the recruiter's name in it agree. Framework or draw thread.
/// </summary>
/// <remarks>
/// Rows are a pool the list recycles as it scrolls, so a row's own <c>ListItemIndex</c> says which listing it shows:
/// the index into <c>AgentLookingForGroup.Listings.ListingIds</c>, as PfPresets (LockedDutyReveal) relies on too.
/// TODO(in-game): confirm with "Dump Party Finder rows", in both views, scrolled, on the second page and after a refresh.
/// </remarks>
internal static unsafe class PartyFinderRows
{
    private const int DeepestText = 3;

    /// <param name="find">The marked listing with that id, or null.</param>
    /// <param name="windowLeft">The list window's left edge.</param>
    public static List<ListedRow> Marked(IGameGui gameGui, Func<ulong, MarkedListing?> find, out float windowLeft, out float scale)
    {
        var rows = new List<ListedRow>();
        windowLeft = 0;
        scale = 1;
        var addon = (AddonLookingForGroup*)GameUi.GetReadyAddon(gameGui, PartyFinderUi.LookingForGroupAddon);
        var agent = AgentLookingForGroup.Instance();
        if (addon == null || agent == null)
        {
            return rows;
        }

        var unit = (AtkUnitBase*)addon;
        windowLeft = unit->X;
        scale = unit->Scale;
        foreach (var list in new[] { (nint)addon->StandardViewList, (nint)addon->CompactViewList })
        {
            var component = (AtkComponentList*)list;
            if (!IsShown(component))
            {
                continue;
            }

            var (listMin, listMax) = Bounds(&component->OwnerNode->AtkResNode, scale);
            for (var i = 0; i < RendererCount(component); i++)
            {
                var row = component->ItemRendererList[i].AtkComponentListItemRenderer;
                if (!IsShown(row)
                    || RowMatch.ListingAt(row->ListItemIndex, agent->Listings.ListingIds, agent->NumberOfListingsDisplayed) is not { } listingId
                    || find(listingId) is not { } marked)
                {
                    continue;
                }

                var (min, max) = Bounds(&row->OwnerNode->AtkResNode, scale);
                var middle = (min.Y + max.Y) / 2;
                if (middle < listMin.Y || middle > listMax.Y || !RowMatch.Names(Texts(row), marked.Listing.Recruiter))
                {
                    continue;
                }

                min = Vector2.Max(min, listMin);
                max = Vector2.Min(max, listMax);
                if (!IsCovered(unit, new Vector2(windowLeft, middle)))
                {
                    rows.Add(new ListedRow(marked, min, max));
                }
            }
        }

        return rows;
    }

    /// <summary>For the debug section: every row, the id at its place, what was received with that id, and its texts.</summary>
    public static List<string> Dump(IGameGui gameGui, ListingLookups lookups)
    {
        var lines = new List<string>();
        var addon = (AddonLookingForGroup*)GameUi.GetReadyAddon(gameGui, PartyFinderUi.LookingForGroupAddon);
        var agent = AgentLookingForGroup.Instance();
        if (addon == null || agent == null)
        {
            lines.Add("Open the Party Finder's list first.");
            return lines;
        }

        var unit = (AtkUnitBase*)addon;
        var page = addon->CurrentPageTextNode == null ? "?" : addon->CurrentPageTextNode->NodeText.ToString();
        var results = addon->ResultsCountTextNode == null ? "?" : addon->ResultsCountTextNode->NodeText.ToString();
        lines.Add($"Displayed={agent->NumberOfListingsDisplayed} page='{page}' results='{results}' category={agent->CategoryTab} area={agent->SearchAreaTab} "
                  + $"scale={unit->Scale} layer={unit->DepthLayer} order={unit->DrawOrderIndex}");

        // ClientStructs maps 50 ids, but the struct has room for 100, which other plugins may have the game fill.
        var slots = new ReadOnlySpan<ulong>(&agent->Listings, sizeof(AgentLookingForGroup.ListingsSub) / sizeof(ulong));
        var filled = new List<string>();
        for (var i = 0; i < slots.Length; i++)
        {
            if (slots[i] != 0)
            {
                filled.Add($"{i}:{slots[i]}");
            }
        }

        lines.Add($"Listing ids ({filled.Count} of {slots.Length} set): {string.Join(" ", filled)}");
        DumpList("Standard", addon->StandardViewList, agent, lookups, unit->Scale, lines);
        DumpList("Compact", addon->CompactViewList, agent, lookups, unit->Scale, lines);
        lines.Add("Windows over its left edge: " + string.Join(", ", WindowsOver(unit, new Vector2(unit->X, unit->Y + (unit->GetScaledHeight(true) / 2)))));
        return lines;
    }

    private static void DumpList(string name, AtkComponentList* list, AgentLookingForGroup* agent, ListingLookups lookups, float scale, List<string> lines)
    {
        if (list == null)
        {
            lines.Add($"{name} list: none");
            return;
        }

        lines.Add($"{name} list: shown={IsShown(list)} length={list->ListLength} renderers={list->AllocatedItemRendererListLength} first={list->FirstVisibleItemIndex} pending={list->PendingFirstVisibleItemIndex}");
        if (!IsShown(list))
        {
            return;
        }

        for (var i = 0; i < RendererCount(list); i++)
        {
            var row = list->ItemRendererList[i].AtkComponentListItemRenderer;
            if (!IsShown(row))
            {
                continue;
            }

            var texts = Texts(row);
            var id = RowMatch.ListingAt(row->ListItemIndex, agent->Listings.ListingIds, agent->NumberOfListingsDisplayed);
            var (received, answered) = id is { } known ? lookups.Known(known) : (null, false);
            var verdict = id == null ? "NO ID"
                : received == null ? "NOT RECEIVED"
                : RowMatch.Names(texts, received.Recruiter) ? "match" : "NAME DIFFERS";
            var (min, max) = Bounds(&row->OwnerNode->AtkResNode, scale);
            lines.Add($"  [{i}] row {row->ListItemIndex} -> {id?.ToString() ?? "-"}: {verdict}, received '{received?.Recruiter}@{received?.World}' looked up={answered} "
                      + $"at {min.X:0},{min.Y:0}-{max.X:0},{max.Y:0} texts: {string.Join(" | ", texts)}");
        }
    }

    private static int RendererCount(AtkComponentList* list)
        => list->ItemRendererList == null ? 0 : Math.Max(0, Math.Min(list->ListLength, list->AllocatedItemRendererListLength));

    private static bool IsShown(AtkComponentList* list) => list != null && list->OwnerNode != null && IsShown(&list->OwnerNode->AtkResNode);

    private static bool IsShown(AtkComponentListItemRenderer* row) => row != null && row->OwnerNode != null && IsShown(&row->OwnerNode->AtkResNode);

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

    private static List<string> Texts(AtkComponentListItemRenderer* row)
    {
        var texts = new List<string>();
        AddTexts(&row->OwnerNode->Component->UldManager, texts, 0);
        return texts;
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

    private static bool IsCovered(AtkUnitBase* unit, Vector2 point) => WindowsOver(unit, point).Count > 0;

    /// <summary>
    /// The game windows drawn over that point of the window. TODO(in-game): confirm a higher DrawOrderIndex within a layer is in front.
    /// </summary>
    private static List<string> WindowsOver(AtkUnitBase* unit, Vector2 point)
    {
        var over = new List<string>();
        var manager = RaptureAtkUnitManager.Instance();
        if (manager == null)
        {
            return over;
        }

        ref var loaded = ref manager->AtkUnitManager.AllLoadedUnitsList;
        for (var i = 0; i < Math.Min(loaded.Count, loaded.Entries.Length); i++)
        {
            var other = loaded.Entries[i].Value;
            if (other == null || other == unit || !other->IsVisible || other->WindowNode == null
                || other->DepthLayer < unit->DepthLayer || (other->DepthLayer == unit->DepthLayer && other->DrawOrderIndex <= unit->DrawOrderIndex))
            {
                continue;
            }

            if (point.X >= other->X && point.X <= other->X + other->GetScaledWidth(true) && point.Y >= other->Y && point.Y <= other->Y + other->GetScaledHeight(true))
            {
                over.Add($"{other->NameString} (layer {other->DepthLayer}, order {other->DrawOrderIndex})");
            }
        }

        return over;
    }
}
