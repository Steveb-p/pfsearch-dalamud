namespace PfSearch.Core.Ui;

/// <summary>Which of the party's own Party Finder windows the PfSearch panel's open button brings up.</summary>
public enum PartyFinderShortcutKind
{
    /// <summary>Nothing to open: one of them is open already.</summary>
    None,

    /// <summary>Recruitment Criteria: yours to edit while you lead without a listing up, the party's to view as a member.</summary>
    RecruitmentCriteria,

    /// <summary>The details of your own listing, while you lead and it's up.</summary>
    OwnListing,
}

public static class PartyFinderShortcut
{
    /// <summary>
    /// What the Party Finder's Recruit Members button opens for this player: your own listing's details while you lead
    /// and it's up, else Recruitment Criteria (a member's shows the party's). Nothing while either is open already.
    /// </summary>
    /// <param name="partyDetailsOpen">The details window is open on the current party leader's listing.</param>
    /// <param name="leads">The party leader, or solo.</param>
    /// <param name="recruiting">Your own listing is up.</param>
    public static PartyFinderShortcutKind Choose(bool criteriaOpen, bool partyDetailsOpen, bool leads, bool recruiting)
    {
        if (criteriaOpen || partyDetailsOpen)
        {
            return PartyFinderShortcutKind.None;
        }

        return leads && recruiting ? PartyFinderShortcutKind.OwnListing : PartyFinderShortcutKind.RecruitmentCriteria;
    }

    public static string Label(PartyFinderShortcutKind kind) => kind switch
    {
        PartyFinderShortcutKind.OwnListing => "Open your listing",
        PartyFinderShortcutKind.RecruitmentCriteria => "Open Recruitment Criteria",
        _ => "",
    };
}
