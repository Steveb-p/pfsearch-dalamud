using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace Tenebris.Game;

/// <summary>Which game windows are in front of another. Only reads. Framework or draw thread.</summary>
/// <remarks>
/// Within a layer the game numbers its windows from front to back, so the lowest <c>DrawOrderIndex</c> is in front: clicking a
/// window lowers its own.
/// </remarks>
internal static unsafe class GameWindows
{
    /// <summary>Whether another window is drawn over that point of the window, the one it's a tab of aside.</summary>
    public static bool Cover(AtkUnitBase* window, Vector2 point) => At(window, point).Exists(w => w.InFront);

    /// <summary>For the debug section: the window's own place in the order, and the others at that point.</summary>
    public static string Describe(AtkUnitBase* window, Vector2 point)
        => $"{Name(window)}, with {string.Join(", ", At(window, point).Select(w => $"{w.Name} {(w.InFront ? "in front" : "behind")}").DefaultIfEmpty("no other window"))} at its left edge";

    private static List<(string Name, bool InFront)> At(AtkUnitBase* window, Vector2 point)
    {
        var windows = new List<(string Name, bool InFront)>();
        var manager = RaptureAtkUnitManager.Instance();
        if (manager == null)
        {
            return windows;
        }

        ref var loaded = ref manager->AtkUnitManager.AllLoadedUnitsList;
        for (var i = 0; i < Math.Min(loaded.Count, loaded.Entries.Length); i++)
        {
            var other = loaded.Entries[i].Value;
            if (other == null || other == window || !other->IsVisible || other->WindowNode == null || other->Id == window->ParentId || other->Id == window->HostId)
            {
                continue;
            }

            if (point.X >= other->X && point.X <= other->X + other->GetScaledWidth(true) && point.Y >= other->Y && point.Y <= other->Y + other->GetScaledHeight(true))
            {
                windows.Add((Name(other), other->DepthLayer > window->DepthLayer || (other->DepthLayer == window->DepthLayer && other->DrawOrderIndex < window->DrawOrderIndex)));
            }
        }

        return windows;
    }

    private static string Name(AtkUnitBase* window) => $"{window->NameString} (layer {window->DepthLayer}, order {window->DrawOrderIndex})";
}
