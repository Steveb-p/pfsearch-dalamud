using System;
using System.Collections.Generic;

namespace PfSearch.Core.Model;

/// <summary>What to point out about a history entry.</summary>
public enum HistoryMark
{
    None,

    /// <summary>Someone else answered for whoever was asked.</summary>
    AnsweredForThem,

    /// <summary>A personal link was used by an account without the character that was asked.</summary>
    DifferentAccount,

    /// <summary>Done in the plugin.</summary>
    Plugin,
}

/// <summary>Something done in a recruitment, as pfsear.ch says it.</summary>
public sealed record HistoryEntry
{
    public const string FromPlugin = "plugin";

    public DateTimeOffset At { get; init; }

    /// <summary>A whole sentence, shown as it is.</summary>
    public string Text { get; init; } = "";

    /// <summary>"website", "plugin" or "link".</summary>
    public string Source { get; init; } = "";

    public bool AnsweredForThem { get; init; }

    public bool DifferentAccount { get; init; }

    public HistoryMark Mark
        => this.AnsweredForThem ? HistoryMark.AnsweredForThem
            : this.DifferentAccount ? HistoryMark.DifferentAccount
            : this.Source == FromPlugin ? HistoryMark.Plugin
            : HistoryMark.None;
}

/// <summary>The body of <c>GET /api/plugin/recruitments/{id}/history</c>: the latest entries, last first.</summary>
public sealed record RecruitmentHistory
{
    public IReadOnlyList<HistoryEntry> Entries { get; init; } = [];
}
