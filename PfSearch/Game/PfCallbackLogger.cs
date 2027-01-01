using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace PfSearch.Game;

/// <summary>
/// Debug aid for discovering the Party Finder windows' real ids and callback values in-game. Off by default; turned
/// on from the main window's Debug section. Only observes: it never changes or blocks an event.
/// </summary>
/// <remarks>
/// Logs, for addons whose name starts with "LookingForGroup" and for SelectYesno:
/// <list type="bullet">
/// <item>setup/close and received events (event type + param: tells which button sends what), via IAddonLifecycle;</item>
/// <item>every AtkUnitBase.FireCallback call with its values, via a hook that exists only while logging is on.</item>
/// </list>
/// </remarks>
internal sealed unsafe class PfCallbackLogger : IDisposable
{
    private const int MaxEntries = 300;

    private readonly IAddonLifecycle addonLifecycle;
    private readonly IGameInteropProvider interop;
    private readonly IPluginLog log;
    private readonly object gate = new();
    private readonly LinkedList<string> entries = new();

    private Hook<FireCallbackDelegate>? fireCallbackHook;
    private bool enabled;

    public PfCallbackLogger(IAddonLifecycle addonLifecycle, IGameInteropProvider interop, IPluginLog log)
    {
        this.addonLifecycle = addonLifecycle;
        this.interop = interop;
        this.log = log;
    }

    // Native: bool AtkUnitBase::FireCallback(AtkUnitBase* this, uint valueCount, AtkValue* values, bool close).
    // C++ bools are one byte, hence byte rather than bool (which would marshal as a 4-byte BOOL).
    private delegate byte FireCallbackDelegate(AtkUnitBase* addon, uint valueCount, AtkValue* values, byte close);

    public bool Enabled
    {
        get => this.enabled;
        set
        {
            if (value == this.enabled)
            {
                return;
            }

            if (value)
            {
                this.Enable();
            }
            else
            {
                this.Disable();
            }
        }
    }

    public IReadOnlyList<string> GetEntries()
    {
        lock (this.gate)
        {
            return this.entries.ToList();
        }
    }

    public void Clear()
    {
        lock (this.gate)
        {
            this.entries.Clear();
        }
    }

    public void Add(string line)
    {
        this.log.Information("[PF debug] " + line);
        lock (this.gate)
        {
            this.entries.AddLast($"{DateTime.Now:HH:mm:ss.fff} {line}");
            while (this.entries.Count > MaxEntries)
            {
                this.entries.RemoveFirst();
            }
        }
    }

    public void Dispose() => this.Disable();

    private static bool IsWatched(string? addonName)
        => addonName != null
           && (addonName.StartsWith(PartyFinderUi.LoggedAddonPrefix, StringComparison.Ordinal) || addonName == PartyFinderUi.YesNoAddon);

    private void Enable()
    {
        // No addon-name filter: the job picker's sub-window name isn't known, so filter by prefix in the handler.
        this.addonLifecycle.RegisterListener(AddonEvent.PostSetup, this.OnLifecycle);
        this.addonLifecycle.RegisterListener(AddonEvent.PreFinalize, this.OnLifecycle);
        this.addonLifecycle.RegisterListener(AddonEvent.PreReceiveEvent, this.OnReceiveEvent);

        try
        {
            var address = AtkUnitBase.Addresses.FireCallback.Value;
            if (address != nint.Zero)
            {
                this.fireCallbackHook = this.interop.HookFromAddress<FireCallbackDelegate>(address, this.FireCallbackDetour);
                this.fireCallbackHook.Enable();
            }
            else
            {
                this.Add("FireCallback address not resolved; callback values won't be logged.");
            }
        }
        catch (Exception e)
        {
            this.log.Error(e, "Couldn't hook AtkUnitBase.FireCallback");
            this.Add($"Couldn't hook FireCallback: {e.Message}");
        }

        this.enabled = true;
        this.Add("Logging Party Finder window events and callbacks.");
    }

    private void Disable()
    {
        if (!this.enabled)
        {
            return;
        }

        this.addonLifecycle.UnregisterListener(this.OnLifecycle, this.OnReceiveEvent);
        this.fireCallbackHook?.Disable();
        this.fireCallbackHook?.Dispose();
        this.fireCallbackHook = null;
        this.enabled = false;
        this.Add("Stopped logging.");
    }

    private void OnLifecycle(AddonEvent type, AddonArgs args)
    {
        if (IsWatched(args.AddonName))
        {
            this.Add($"{type} {args.AddonName}");
        }
    }

    private void OnReceiveEvent(AddonEvent type, AddonArgs args)
    {
        if (args is not AddonReceiveEventArgs e || !IsWatched(args.AddonName))
        {
            return;
        }

        // Mouse movement floods the log and says nothing about buttons.
        var eventType = (int)e.AtkEventType;
        if (eventType is (int)AtkEventType.MouseMove or (int)AtkEventType.MouseOver or (int)AtkEventType.MouseOut)
        {
            return;
        }

        var nodeId = 0u;
        if (e.AtkEvent != nint.Zero)
        {
            var atkEvent = (AtkEvent*)e.AtkEvent;
            nodeId = atkEvent->Node != null ? atkEvent->Node->NodeId : 0;
        }

        this.Add($"ReceiveEvent {args.AddonName}: type={(AtkEventType)eventType} ({eventType}) param={e.EventParam} node={nodeId}");
    }

    private byte FireCallbackDetour(AtkUnitBase* addon, uint valueCount, AtkValue* values, byte close)
    {
        try
        {
            if (addon != null)
            {
                var name = addon->NameString;
                if (IsWatched(name))
                {
                    var formatted = new List<string>();
                    for (var i = 0; i < valueCount && i < 32; i++)
                    {
                        formatted.Add(Format(values + i));
                    }

                    this.Add($"FireCallback {name}: count={valueCount} close={close} [{string.Join(", ", formatted)}]");
                }
            }
        }
        catch (Exception e)
        {
            this.log.Error(e, "FireCallback logging failed");
        }

        return this.fireCallbackHook!.Original(addon, valueCount, values, close);
    }

    private static string Format(AtkValue* value)
    {
        var type = value->Type;
        return (type & AtkValueType.TypeMask) switch
        {
            AtkValueType.Int => $"int {value->Int}",
            AtkValueType.UInt => $"uint {value->UInt}",
            AtkValueType.Bool => $"bool {value->Byte != 0}",
            AtkValueType.Int64 => $"int64 {value->Int64}",
            AtkValueType.UInt64 => $"uint64 {value->UInt64}",
            AtkValueType.Float => $"float {value->Float}",
            AtkValueType.String or AtkValueType.ConstString =>
                value->String.HasValue ? $"string \"{Marshal.PtrToStringUTF8((nint)value->String.Value)}\"" : "string null",
            AtkValueType.Undefined => "undefined",
            AtkValueType.Null => "null",
            _ => $"type {type}",
        };
    }
}
