using System;
using System.Linq;
using Dalamud.Interface.ImGuiNotification;
using Tenebris.Core.Drafting;
using Tenebris.Core.Reconciliation;
using Tenebris.Game;

namespace Tenebris.Services;

/// <summary>
/// "Update tenebris from the game": reads the live listing and the party (locally) and sends them to tenebris, which
/// reshapes the recruitment to match. Only ever on the leader's click or <c>/tenebris sync</c>; never automatic.
/// Framework thread.
/// </summary>
internal sealed class GameSync(
    TenebrisSession session,
    ListingTracker tracker,
    PartySnapshotProvider partyProvider,
    ListingReader listingReader,
    NotificationService notifications)
{
    /// <summary>Why a sync can't be started right now, or null when it can.</summary>
    public string? Unavailable()
    {
        var (state, recruitment) = session.GetRecruitment();
        if (state != RecruitmentState.Open || recruitment == null)
        {
            return state == RecruitmentState.NoneOpen ? "You have no open recruitment on tenebris." : "tenebris hasn't answered yet.";
        }

        if (recruitment.IsClosedAt(DateTimeOffset.UtcNow))
        {
            return "The recruitment is closed.";
        }

        var party = partyProvider.Capture();
        if (!party.IsLoggedIn)
        {
            return "Log in to a character first.";
        }

        if (!party.IsLocalPlayerLeader)
        {
            return "Only the party leader, who owns the listing, can update tenebris from it.";
        }

        return GameUi.IsRecruiting() ? null : "Put your Party Finder listing up first.";
    }

    /// <summary>Starts a sync, or says why it can't (blockers included).</summary>
    /// <param name="fromCommand">Report the outcome as a notification too (the window shows it otherwise).</param>
    /// <returns>Why nothing was sent, or null when the request went out.</returns>
    public string? Start(bool fromCommand)
    {
        if (this.Unavailable() is { } why)
        {
            return why;
        }

        if (listingReader.Read(out var error) is not { } read)
        {
            return error;
        }

        var party = partyProvider.Capture();
        tracker.Update(force: true);
        var reserved = tracker.Current?.Result.Slots.Count(s => s.Kind == SlotKind.Reserved) ?? 0;
        var draft = SyncDraftBuilder.Build(read.Listing, party.ToSeatedMembers(), reserved);
        if (!draft.CanSend)
        {
            return string.Join(" ", draft.Blockers);
        }

        session.Sync(draft.ToRequest(), fromCommand
            ? (outcome, ok) => notifications.Enqueue("Update tenebris from the game", outcome, ok ? NotificationType.Success : NotificationType.Warning)
            : null);
        return null;
    }
}
