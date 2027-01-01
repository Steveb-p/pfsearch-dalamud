using PfSearch.Core.Reconciliation;

namespace PfSearch.Game;

/// <summary>
/// Every game-UI fact the Party Finder applier relies on that this plugin's author could not check in-game.
/// Each value says where it comes from. Use the Debug section of the main window (callback logger, button dump,
/// recruitment dump) to confirm or correct them; nothing else in the plugin hardcodes UI ids.
/// </summary>
internal static class PartyFinderUi
{
    // ---------------------------------------------------------------------------------------------------------------
    // Addon names. Source: FFXIVClientStructs [Addon("...")] attributes (AddonLookingForGroup,
    // AddonLookingForGroupCondition, AddonLookingForGroupDetail, AddonSelectYesno) at Dalamud 15.0.3.9's ClientStructs
    // (dd57986b). These are stable across patches and confirmed by every plugin below.
    // ---------------------------------------------------------------------------------------------------------------

    /// <summary>The Party Finder list window.</summary>
    public const string LookingForGroupAddon = "LookingForGroup";

    /// <summary>A listing's details (your own listing shows Edit / End / Back).</summary>
    public const string DetailAddon = "LookingForGroupDetail";

    /// <summary>The Recruitment Criteria window.</summary>
    public const string ConditionAddon = "LookingForGroupCondition";

    public const string YesNoAddon = "SelectYesno";

    /// <summary>Addon name prefix the debug callback logger watches (also catches the job-picker sub-window).</summary>
    public const string LoggedAddonPrefix = "LookingForGroup";

    // ---------------------------------------------------------------------------------------------------------------
    // Button component node ids. Source: ECommons AddonMaster.LookingForGroup / LookingForGroupDetail /
    // LookingForGroupCondition, also used by RecruitmentRefresher and PfPresets (which says the 109/110/111 numbering
    // "has been stable"). TODO(in-game): confirm with "Dump buttons of open PF windows".
    // ---------------------------------------------------------------------------------------------------------------

    /// <summary>LookingForGroup: "Recruit Members" (opens Recruitment Criteria; "Your Recruitment" while listing).</summary>
    public const uint RecruitMembersButtonId = 46;

    /// <summary>LookingForGroupDetail on your own listing: "Edit".</summary>
    public const uint DetailEditButtonId = 109;

    /// <summary>LookingForGroupDetail on your own listing: "End Recruitment".</summary>
    public const uint DetailEndButtonId = 110;

    /// <summary>LookingForGroupCondition: "Recruit Members" / submit. ClientStructs' RecruitMembersButton (0x288).</summary>
    public const uint ConditionRecruitButtonId = 113;

    /// <summary>LookingForGroupCondition: "Cancel" (unused by the applier; for reference).</summary>
    public const uint ConditionCancelButtonId = 114;

    // ---------------------------------------------------------------------------------------------------------------
    // How "submit" is fired.
    //
    // The applier clicks the button by replaying the button's own registered ButtonClick AtkEvent into the addon's
    // ReceiveEvent (the ECommons ClickAddonButton technique RecruitmentRefresher and PfPresets use). The addon then
    // runs its own handler, validation included, exactly as for a mouse click.
    //
    // Alternatively an addon callback can be fired directly with AtkUnitBase.FireCallback. Nobody has published the
    // values the Recruit button sends. TODO(in-game): enable the callback logger, post a listing by hand, read the
    // "FireCallback LookingForGroupCondition" line, and if button clicks ever stop working put the values here.
    // While this is null the callback path is never used.
    // ---------------------------------------------------------------------------------------------------------------

    /// <summary>Integer callback values for the Recruitment Criteria submit, or null to click the button instead.</summary>
    public static readonly int[]? ConditionSubmitCallbackValues = null;

    // ---------------------------------------------------------------------------------------------------------------
    // Recruiting detection.
    // ---------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// OnlineStatus row "Recruiting Party Members", checked with InfoModule.IsOnlineStatusSet (every set status, not
    /// just the displayed one, which AFK/Busy outrank). Source: PfPresets, which calls it "the authority": set exactly
    /// while a listing is up, possibly a moment after posting.
    /// ConditionFlag.UsingPartyFinder (66) is deliberately not used: Dalamud documents it only as "Unable to execute
    /// command while using the Party Finder", which might just mean the window is open; RecruitmentRefresher does use
    /// it as "currently recruiting". The recruitment dump prints both.
    /// TODO(in-game): confirm status 26 is set exactly while your listing is up.
    /// </summary>
    public const byte RecruitingOnlineStatusId = 26;

    /// <summary>AgentLookingForGroup.SearchAreaTab: 0 Data Center, 1 World, 2 Private (ClientStructs comment).</summary>
    public const byte DataCenterSearchTab = 0;

    // ---------------------------------------------------------------------------------------------------------------
    // PopulateRecruitmentCriteriaPopup(bool a2, bool a3). ClientStructs names neither argument. PartyFinderPresets
    // hooks what looks like the same function and documents the first as "Current Recruitment Status => 0 = Currently
    // Not Recruiting, 1 = Currently Recruiting" and the second as unknown. TODO(in-game): confirm.
    // ---------------------------------------------------------------------------------------------------------------

    public const bool PopulateSecondArgument = false;

    // ---------------------------------------------------------------------------------------------------------------
    // Reading the listing's duty (for "Open from my listing").
    // ---------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Byte offset in <c>StoredRecruitmentInfo</c> of the duty type beside <c>SelectedDutyId</c> (0x10). ClientStructs
    /// doesn't map it. Source: PfPresets (OffsetSpecificDutyFlag = 0x12: "2 for a ContentFinderCondition row ... 0 both
    /// for 'any duty in the category' and for a category that numbers its own content"; a roulette is 1), which lines
    /// up with Dalamud's listing DutyType (Other 0, Roulette 1, Normal 2).
    /// TODO(in-game): "Dump recruitment state" with a raid, a roulette and a deep dungeon listing up.
    /// </summary>
    public const int DutyTypeOffset = 0x12;

    // ---------------------------------------------------------------------------------------------------------------
    // The private listing's password: StoredRecruitmentInfo.Password (ushort at 0x22). The Recruit button submits what
    // the agent holds (PfPresets: "the checkbox is what the player sees and this is what the Recruit button actually
    // reads"); the window's "Private" checkbox and password field only show it.
    //
    // - ClientStructs (dd57986b): "Not enabled is 10000, no password set is 0". No separate "private" flag in
    //   RecruitmentSub; a received listing's JoinConditionFlags has a Private bit (1 << 1), the server's view of it.
    // - PfPresets writes 10000 for a public listing and otherwise the password as a number, clamped to 0-9999 (0 when
    //   its text doesn't parse), and also ticks FormPrivatePartyCheckbox and sets PasswordNumericInput.
    // - PartyFinderPresets reads 10000 as "Password: None" and resets anything above 10000 to it.
    // - dad (McVaxius) only ever writes 1000-9999 ("must be exactly four digits").
    // - BlameSerena shows a set password with ToString("D4"): "0042" and 42 are the same password.
    //
    // So the value is the password's number. pfsear.ch passwords are 1000-9999 (the contract), so the plugin only ever
    // writes those, and reads any other raw value while private (0, "nothing entered" per ClientStructs; 1-999, a
    // password typed with leading zeros; above 10000) as set in game rather than by pfsear.ch.
    // TODO(in-game): set a private listing by hand with no password, then 4271, and "Dump recruitment state" each time.
    // ---------------------------------------------------------------------------------------------------------------

    /// <summary>StoredRecruitmentInfo.Password for a listing that isn't private.</summary>
    public const ushort PasswordNotPrivate = 10000;

    /// <summary>The listing's privacy from the raw value: <see cref="PasswordNotPrivate"/>, or private with that value.</summary>
    public static ListingPrivacy DecodePassword(ushort raw)
        => raw == PasswordNotPrivate ? ListingPrivacy.NotPrivate : new ListingPrivacy(true, raw);

    /// <summary>The raw value for a private listing with this password (1000-9999 only), or null with why.</summary>
    public static ushort? EncodePassword(string password, out string error)
    {
        if (ListingPassword.ToNumber(password) is not { } number)
        {
            error = $"The recruitment's password \"{password}\" can't be used: it must be a number from 1000 to 9999. Set another on pfsear.ch.";
            return null;
        }

        error = "";
        return (ushort)number;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Timing.
    // ---------------------------------------------------------------------------------------------------------------

    /// <summary>How long to wait for a window to open or a button to become enabled before giving up.</summary>
    public const int WindowTimeoutMs = 5000;

    /// <summary>Settle time after the Recruitment Criteria window opens before writing (the window fills itself in).</summary>
    public const int SettleMs = 400;

    /// <summary>How long to watch for the result of pressing Recruit Members.</summary>
    public const int SubmitOutcomeTimeoutMs = 5000;

    public const int PollStepMs = 50;
}
