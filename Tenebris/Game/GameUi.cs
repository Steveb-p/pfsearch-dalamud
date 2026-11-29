using System.Collections.Generic;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Info;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace Tenebris.Game;

/// <summary>
/// Small, framework-thread-only helpers over the game's UI. Every pointer here is only valid for the current frame.
/// </summary>
internal static unsafe class GameUi
{
    /// <summary>The addon if it exists, is visible and has finished loading; otherwise null.</summary>
    public static AtkUnitBase* GetReadyAddon(IGameGui gameGui, string name)
    {
        var ptr = gameGui.GetAddonByName(name);
        if (ptr.IsNull || !ptr.IsVisible || !ptr.IsReady)
        {
            return null;
        }

        return (AtkUnitBase*)ptr.Address;
    }

    public static bool IsAddonOpen(IGameGui gameGui, string name) => GetReadyAddon(gameGui, name) != null;

    /// <summary>
    /// True while the local player's listing is up: the "Recruiting Party Members" online status is set.
    /// See <see cref="PartyFinderUi.RecruitingOnlineStatusId"/> for why ConditionFlag.UsingPartyFinder isn't used.
    /// </summary>
    public static bool IsRecruiting()
    {
        var info = InfoModule.Instance();
        return info != null && info->IsOnlineStatusSet(PartyFinderUi.RecruitingOnlineStatusId);
    }

    /// <summary>Opens the Party Finder window, as its button does, unless it's open already. False without its agent.</summary>
    public static bool ShowPartyFinder(IGameGui gameGui)
    {
        if (IsAddonOpen(gameGui, PartyFinderUi.LookingForGroupAddon))
        {
            return true;
        }

        var agent = AgentLookingForGroup.Instance();
        if (agent == null)
        {
            return false;
        }

        agent->Show();
        return true;
    }

    /// <summary>Closes the Party Finder window, as its close button does. False without its agent.</summary>
    public static bool HidePartyFinder()
    {
        var agent = AgentLookingForGroup.Instance();
        if (agent == null)
        {
            return false;
        }

        agent->Hide();
        return true;
    }

    /// <summary>Clicks the button if its window is open and it's visible and enabled; otherwise says why not.</summary>
    public static (bool Clicked, string Error) TryClick(IGameGui gameGui, string addonName, uint buttonId)
    {
        var addon = GetReadyAddon(gameGui, addonName);
        if (addon == null)
        {
            return (false, "window not open");
        }

        if (!IsButtonClickable(addon, buttonId))
        {
            return (false, $"button {buttonId} not visible/enabled");
        }

        return ClickButton(addon, buttonId, out var clickError) ? (true, "") : (false, clickError);
    }

    /// <summary>Whether the button with this component node id exists, is visible and enabled.</summary>
    public static bool IsButtonClickable(AtkUnitBase* addon, uint nodeId)
    {
        if (addon == null)
        {
            return false;
        }

        var button = addon->GetComponentButtonById(nodeId);
        return button != null && button->IsEnabled && button->OwnerNode != null && button->OwnerNode->AtkResNode.IsVisible();
    }

    /// <summary>
    /// Clicks a button the way the game does: replays the button node's own registered ButtonClick event into the
    /// addon's ReceiveEvent, so the addon's handler (and its validation) runs as for a mouse click.
    /// </summary>
    public static bool ClickButton(AtkUnitBase* addon, uint nodeId, out string error)
    {
        if (addon == null)
        {
            error = "window not open";
            return false;
        }

        return ClickButton(addon, addon->GetComponentButtonById(nodeId), $"button {nodeId}", out error);
    }

    public static bool ClickButton(AtkUnitBase* addon, AtkComponentButton* button, string label, out string error)
    {
        error = "";
        if (addon == null)
        {
            error = "window not open";
            return false;
        }

        if (button == null)
        {
            error = $"{label} not found";
            return false;
        }

        if (!button->IsEnabled)
        {
            error = $"{label} is disabled";
            return false;
        }

        var owner = button->OwnerNode;
        if (owner == null)
        {
            error = $"{label} has no owner node";
            return false;
        }

        AtkEvent* click = null;
        var guard = 0;
        for (var evt = owner->AtkResNode.AtkEventManager.Event; evt != null && guard++ < 32; evt = evt->NextEvent)
        {
            if (evt->State.EventType == AtkEventType.ButtonClick)
            {
                click = evt;
                break;
            }
        }

        if (click == null)
        {
            error = $"{label} has no ButtonClick event registered";
            return false;
        }

        addon->ReceiveEvent(click->State.EventType, (int)click->Param, click);
        return true;
    }

    /// <summary>Fires an addon callback with integer values (AtkUnitBase.FireCallback).</summary>
    public static bool FireIntCallback(AtkUnitBase* addon, IReadOnlyList<int> values)
    {
        if (addon == null || values.Count == 0)
        {
            return false;
        }

        var atkValues = stackalloc AtkValue[values.Count];
        for (var i = 0; i < values.Count; i++)
        {
            atkValues[i] = default;
            atkValues[i].SetInt(values[i]);
        }

        return addon->FireCallback((uint)values.Count, atkValues);
    }

    public static string ReadYesNoPrompt(AtkUnitBase* addon)
    {
        if (addon == null)
        {
            return "";
        }

        var yesNo = (AddonSelectYesno*)addon;
        return yesNo->PromptText != null ? yesNo->PromptText->NodeText.ToString() : "";
    }

    public static bool ClickYes(AtkUnitBase* addon, out string error)
    {
        if (addon == null)
        {
            error = "window not open";
            return false;
        }

        return ClickButton(addon, ((AddonSelectYesno*)addon)->YesButton, "Yes button", out error);
    }

    /// <summary>Lists the addon's button components (node id, enabled, label) for the debug dump.</summary>
    public static List<string> DescribeButtons(AtkUnitBase* addon)
    {
        var lines = new List<string>();
        if (addon == null)
        {
            return lines;
        }

        var uld = &addon->UldManager;
        for (var i = 0; i < uld->NodeListCount; i++)
        {
            var node = uld->NodeList[i];
            if (node == null || (ushort)node->Type < 1000)
            {
                continue;
            }

            var component = ((AtkComponentNode*)node)->Component;
            if (component == null)
            {
                continue;
            }

            var type = component->GetComponentType();
            if (type != ComponentType.Button && type != ComponentType.HoldButton && type != ComponentType.CheckBox && type != ComponentType.RadioButton)
            {
                continue;
            }

            var label = "";
            if (type == ComponentType.Button)
            {
                var button = (AtkComponentButton*)component;
                label = button->ButtonTextNode != null ? button->ButtonTextNode->NodeText.ToString() : "";
            }

            var enabled = type == ComponentType.Button ? (((AtkComponentButton*)component)->IsEnabled ? "enabled" : "disabled") : "";
            lines.Add($"  node {node->NodeId,4} {type,-11} {enabled,-8} visible={node->IsVisible()} '{label}'");
        }

        return lines;
    }
}
