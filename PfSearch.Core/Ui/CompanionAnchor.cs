using System;

namespace PfSearch.Core.Ui;

/// <summary>Which of the party's own Party Finder windows the PfSearch panel sits beside.</summary>
public enum CompanionAnchorKind
{
    None,

    /// <summary>Recruitment Criteria (<c>LookingForGroupCondition</c>): the leader editing, or a member viewing the party's.</summary>
    Criteria,

    /// <summary>A listing's details (<c>LookingForGroupDetail</c>) showing the current party leader's listing.</summary>
    Details,
}

public static class CompanionAnchor
{
    /// <summary>
    /// The panel goes with the party's own Party Finder windows only: Recruitment Criteria, or the details of the
    /// current party leader's listing (another party's details don't count, and neither does the list on its own).
    /// With both open, the one opened last wins; Recruitment Criteria on a tie, since it opens on top.
    /// </summary>
    /// <param name="criteriaOpenedAt">When Recruitment Criteria last opened, if known.</param>
    /// <param name="detailsOpenedAt">When the details window last opened, if known.</param>
    public static CompanionAnchorKind Choose(
        bool criteriaOpen,
        bool detailsOpen,
        bool detailsArePartyLeadersListing,
        DateTimeOffset? criteriaOpenedAt,
        DateTimeOffset? detailsOpenedAt)
    {
        var details = detailsOpen && detailsArePartyLeadersListing;
        if (criteriaOpen && details)
        {
            return (detailsOpenedAt ?? DateTimeOffset.MinValue) > (criteriaOpenedAt ?? DateTimeOffset.MinValue)
                ? CompanionAnchorKind.Details
                : CompanionAnchorKind.Criteria;
        }

        return criteriaOpen ? CompanionAnchorKind.Criteria : details ? CompanionAnchorKind.Details : CompanionAnchorKind.None;
    }

    /// <summary>
    /// Whether the panel shows: detached, always (until closed, which docks it again); docked, only beside one of the
    /// party's own Party Finder windows, and only while that setting is on.
    /// </summary>
    public static bool Shows(bool detached, bool showNextToPartyFinder, CompanionAnchorKind anchor)
        => detached || (showNextToPartyFinder && anchor != CompanionAnchorKind.None);

    /// <summary>The panel's title, with the pending registrations, so a collapsed panel still shows them.</summary>
    public static string Title(int pendingRegistrations)
        => pendingRegistrations > 0 ? $"pfsear.ch · {pendingRegistrations} pending" : "pfsear.ch";
}
