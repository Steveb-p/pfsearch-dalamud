# In-game checklist

None of the game-side behaviour could be tested while writing this (no game client available). Everything the
applier relies on that isn't confirmed lives in `PfSearch/Game/PartyFinderUi.cs`. Use the **Debug: Party Finder
discovery** section: **Log Party Finder window events and callbacks** (logs button events and every `FireCallback`
from `LookingForGroup*` windows and `SelectYesno`), **Dump recruitment state** (the agent's stored recruitment: seat
count, each seat's mask decoded, who sits where) and **Dump buttons of open PF windows** (node ids and labels).

Check, roughly in this order:

1. **Recruiting detection**: with your listing up, "Your Party Finder listing is up." shows; after ending it, it
   doesn't. It uses the "Recruiting Party Members" online status (id 26). **Dump recruitment state** also prints
   `ConditionFlag.UsingPartyFinder`; check whether that flag means "listing up" or just "window open".
2. **Party reading**: the "Party:" line lists everyone with the right home world and job, in a local party *and* in a
   cross-world party.
3. **Omitted slot encoding**: set up a listing by hand with one slot omitted, open Recruitment Criteria, **Dump
   recruitment state**. Expect that seat's mask to be `0x0000000000000000`, at the end of the party.
4. **Job masks**: in the same dump, a slot set to WHM+AST by hand should read `WHM/AST` (`0x0000000000402000`).
5. **Seating**: with party members present, check that `member=` is non-zero for exactly the occupied seats, leader
   in seat 1, and that occupied seats show the member's job.
6. **Button ids**: **Dump buttons of open PF windows** with the Party Finder, your listing's details and Recruitment
   Criteria open. Expected: Party Finder `46` = Recruit Members / Your Recruitment; details `109` = Edit,
   `110` = End Recruitment; Recruitment Criteria `113` = Recruit Members.
7. **Submit path**: with logging on, post a listing by hand and note the `ReceiveEvent LookingForGroupCondition` line
   for the Recruit Members press and the `FireCallback LookingForGroupCondition` line after it. If replaying the
   button event ever stops working, those callback values go into `ConditionSubmitCallbackValues`.
8. **`PopulateRecruitmentCriteriaPopup(bool, bool)`**: the plugin calls it with (currently recruiting, false) after
   writing the slots, so the window redraws. Check the window shows the omitted/opened slots afterwards, and that the
   step log doesn't say it changed the masks. If it misbehaves, untick **Refresh criteria window after writing**.
9. **A full Apply** in each mode, first with **Press Recruit Members for me** off, checking the Recruitment Criteria
   window before submitting by hand. Then the reserved-member-joins case: accept someone not in the party → Apply →
   invite them → the plugin should offer to reopen their slot. Then close the recruitment on pfsear.ch and check the
   window says none is open.
10. **Data Center tab**: posting a new listing is refused unless the Party Finder is on the Data Center tab
    (`SearchAreaTab == 0`). Confirm that's both necessary and the right value.
11. **What the game does with an invited reserved member** while the listing is up (do they take the omitted seat,
    or an open seat that accepts their job?). The diff asks for a re-apply either way.
12. **StoredRecruitmentInfo reflects the live listing while recruiting**, also when the Recruitment Criteria window
    isn't open (e.g. after a zone change, or a relog with the listing still up). With your listing up, press **Dump
    listing as a recruitment draft** and compare with the listing in game.
13. **The duty type byte**: in that dump, a raid or trial listing should show `duty type 2` and its
    `ContentFinderCondition` id (Futures Rewritten (Ultimate) is 1006), and so should a field operation. Check a
    roulette (expected type 1) and a deep dungeon (expected type 0), which are sent without a duty. The type byte is
    read at `StoredRecruitmentInfo + 0x12` (`PartyFinderUi.DutyTypeOffset`), which ClientStructs doesn't map.
14. **Occupied seats**: with a party member in, their seat should show their job's mask and a non-zero `member=`, and be
    left out of the draft; the leader's seat should show your content id.
15. **The comment**: a comment with an auto-translate phrase should come through readable in the notes.
16. **The whole flow**: Open from my listing → check the preview (slots, duty, your character) → Open
    recruitment → the main window follows it and says the listing matches.
17. **Co-leading, with the leader away**: as a co-leader with no slot, the Party line should list you as "in the party
    without a pfsear.ch slot", the leader's slot as omitted, and an Apply should leave your seat 1 alone and put the
    omitted seat at the end. Then invite the leader: the plugin should offer to reopen their slot.
18. **Handing over party leadership**: what happens to the listing when the in-game party leader passes leadership on
    (expected: the listing ends, and whoever leads in game has to post again, so their plugin must be following the
    recruitment, as its leader or a co-leader).
19. **A sync against the listing**: with a party of a few people and some seats open and some omitted, press
    **Dump listing as a recruitment draft** (it also logs what a sync would send), then **Update pfsear.ch from the
    game**, and compare the recruitment on pfsear.ch with the listing: one slot per seated member (the job their seat records)
    in seat order, one open slot per open seat with the same jobs, omitted seats gone, plus any reserved slots. The
    Party Finder listing section should then say the listing matches. Try `/pfsearch sync` too, with and without the listing up.
20. **The party's listing arrives**: as a party member (not the leader), open the Party Finder, find your party's
    listing, then press **Dump the party's received listing**. Note which windows and pages deliver it (the list page
    it's on; whether opening its details counts; the Data Center vs World tabs), and that the age resets when you look.
21. **Omitted seats in a received listing**: with the leader's listing omitting some seats, the dump should show them
    beyond "slots available" (or with no job and no mask). The member sync assumes the first `TotalSlots` seats are
    the shown ones.
22. **`JobsPresent` lines up with the party**: the dump's "job present" per seat should match who sits there (seat 1
    the party leader's job), and the filled count the party size. Have someone change job and check the listing
    updates (the sync refuses until it does).
23. **Recruiter fields in a cross-world party**: the dump's recruiter name, home world and content id should be the
    party leader's, also when the party is cross-world (where the party comes from the cross-realm proxy). If the
    content id is 0, name + home world must match exactly.
24. **Recruitment Criteria as a member**: with someone else leading, open Recruitment Criteria for your party and press
    **Dump recruitment state** while it's open. Does opening it refresh `StoredRecruitmentInfo` with the current
    seating (the party leader in seat 1, everyone seated)? The 22:35 dump in the first test session had the local
    player in seat 1 and two members unseated, with the window not open: was that left over from an earlier open, or
    from the client's own old listing (`OwnListingId` was 2)? Then press **Dump the party's received listing and
    criteria**: it should say the criteria are usable.
25. **Does `PostRefresh` fire** for `LookingForGroupCondition` when the criteria update while it's open (someone joins
    or leaves, the leader edits the listing)? Turn on the event logger and watch for `PostRefresh` lines; the plugin
    also re-reads the data on every setup, refresh and close.
26. **The listing's details**: as a member, open your party's listing's details in the Party Finder and press **Dump
    the party's received listing and criteria**. It should say "Listing details", with the age reset, the jobs per seat
    and `member=` content ids for the people in it. Do the jobs and content ids line up with the party (the details
    struct's `Jobs` and `MemberContentIds` are assumed to be per seat, like the list's)?
27. **The panel beside your party's Party Finder windows**: it should appear with Recruitment Criteria (as leader and
    as a member) and with your party's listing's details, not with another party's details or the list alone. It
    should sit flush against that window's right edge (or left, near the screen's right edge), follow it when dragged,
    scale with the UI scale, switch to whichever of the two you opened last, and vanish when that window closes.
28. **Icons**: role icons for full roles (e.g. a PLD/WAR/DRK/GNB slot shows the tank icon), job icons otherwise, and
    the right names on hover.
29. **Which member source carries the duty and comment**: as a member, press **Dump listing as a recruitment draft**
    with each source in turn: Recruitment Criteria open; the party's listing's details open; only the list page
    seen. Note for each whether the title (duty) and notes (comment) come through, and whether the details' inferred
    duty type matches what the list said (a raid should be `ContentFinderCondition`, a roulette none).
30. **Without a listing**: with no recruitment open, the main window and the panel should show **Open from my listing**
    and **Plan for later**. Without a readable listing, the first should be greyed out, with why, and the second still work.
31. **Seat jobs**: as the party leader, post as SGE, then switch to WHM and press **Open from my listing**: your slot
    should be SGE at H2, with "registered SGE, now on WHM" in the preview. Same as a member via Recruitment Criteria.
    With only a received listing (no details) and someone who switched job, the draft and sync should refuse, naming
    the seat's job and pointing at Recruitment Criteria or the listing's details.
    The slots in the window and the panel should keep showing the job someone joined as while they're on another, with
    the other's icon and a **?** after their name. **Swap to** should record it, and the next sync shouldn't undo it.
    Right-clicking a job in the member's dropdown should add it after their name, and survive a sync too.
32. **Open in browser**: with a recruitment open, the button in the Recruitment section and in the panel beside the
    Party Finder should open `/recruitments/{id}` on the picked server (or at the Website URL override, when set), and the copy
    button beside it should put that link on the clipboard.
33. **The live comparison, as the party leader**: with your listing up and matching (e.g. right after Open from my
    listing), it should say "The listing matches" with Apply disabled. Change one seat's jobs by hand in Recruitment
    Criteria and submit: only that seat should be listed, with one notification. Also check what happens to
    StoredRecruitmentInfo when you edit Recruitment Criteria and close it **without** submitting: if the edited masks
    stay, the comparison would wrongly say the listing matches them.
34. **The live comparison, as a member**: no apply controls at all; the leader named; the source and its age; with
    Recruitment Criteria open, then the details, then only the list page. Then ask the leader to change a seat: one
    notification, worded to pass on.
    Once with a listing whose seats were picked by whole role, so they take base classes too: it should still match.
35. **Names**: "Led by", co-leaders, and "Connected as" show characters (or "a member"), never a Discord name.
36. **The password field** (`StoredRecruitmentInfo.Password`, see `PartyFinderUi`): post a public listing and press
    **Dump recruitment state** (expected `raw=10000 -> not private`). Then tick Private in Recruitment Criteria with no
    password (expected 0, "set in game") and with 4271 (expected 4271). With the window open, the dump also shows its Private checkbox and
    password field: they should agree with the raw value.
37. **A private listing's password**: with a password on pfsear.ch, post a private listing with another one: the
    comparison should flag it. Apply in each mode with **Press Recruit Members for me** off first: the window should
    show Private ticked with the recruitment's password (if it doesn't, the window isn't refreshed from the agent, but
    the submit should still set it; check from another character). Then it should say it matches. Untick Private by
    hand and resubmit: nothing should be flagged, and Apply for another change should leave it public.
38. **Call everyone in**: with an accepted member not in the party, the confirmation should list them; confirm, and
    check they got the message with the password. Press it again within 2 minutes: pfsear.ch's wait message. Also
    `/pfsearch callin`, with and without a recruitment open.
39. **pfsear.ch out of date**: as a member, with someone joining through the listing into an open seat and no sync,
    the section should say "Listing: matches" and, separately, "pfsear.ch is out of date" naming them, with the slots
    table showing "open on pfsear.ch · ... joined (sync)" and one notification. Update pfsear.ch from the game: both
    should then be up to date.
40. **Positions**: on a recruitment opened from an 8-player listing, only H1/H2/R1/R2 should be set. Pick MT for a tank
    slot in the main window, then MT for the other tank slot: it should move, leaving the first without.
41. **Full party**: as the party leader, fill every open seat of the listing: the game closes it. **Update pfsear.ch from
    the game** (in the detached panel or the main window, or `/pfsearch sync`) should then say it uses the party as it
    is, and send everyone on their current job, the party leader first. Same as a member.
42. **Detached panel**: press the title bar button with Recruitment Criteria open: the panel should stay where it is,
    move when dragged, and stay open after closing the Party Finder. Collapse it: the title should count pending
    registrations. Reload the plugin: it should come back where you left it, still collapsed. Close it: it should go,
    and come back beside Recruitment Criteria (expanded) the next time that opens. With no recruitment open, **Open from
    my listing** in it should open the preview.
43. **Open Recruitment Criteria**: in the detached panel, with no Party Finder window open, as the leader without a
    listing (Recruitment Criteria should open), as the leader with the listing up (**Open your listing**: your
    listing's details), and as a member (the party's Recruitment Criteria). The button should go once the window is
    open. Also with the party full and the listing closed: does Recruit Members still open anything?
44. **Record as another job**: register on pfsear.ch as SCH, then sit in the party as SGE with the listing up. "pfsear.ch
    is out of date" should list it with **Record as SGE**; Cancel in its confirmation changes nothing, and confirming
    should make the slot SGE only (on the website too) and the change go. Also for an accepted member, not just you.
45. **No background checks**: with **Auto-refresh** off, `/xllog` (or the server's access log)
    should show no `GET /api/plugin/recruitment` while no pfsear.ch window is open; opening the main window or the
    panel should check once ("… s ago", no "Next check in" on hover). Tick **Auto-refresh**: it should check straight away and
    then every interval, or every 5 minutes once it says "live"; untick it: "live" or "Next check in" should go and the
    checks stop.
46. **Close**: **Close recruitment…**, then Cancel: nothing changes; then **Close it**: the website should show it
    closed and the plugin "… is closed on pfsear.ch." Then **Open it again**: the same link should show it open. With a pfsear.ch server that doesn't have the endpoint yet, it should say
    to close it on the website.
47. **Full party closes it**: with a recruitment open and 7 in the party, have the 8th join: after about 10 s the
    plugin should notify "Recruitment closed" and show none open. Have someone leave and rejoin within 10 s first: the
    wait should start over.
48. **Another character's recruitment**: open a recruitment, then log in to another character: the main window and the
    panel should say who it's for, with no comparison, and without a listing why one can't be opened yet. With a listing
    up, **Open one for …** should show the draft. Cancel: the first should still be open. Again, and open it: the first
    should close and the new one open. With **Later** picked, the first should stay open; with **Not before**, it should close.

49. **Rows and listings**: open the Party Finder's list and press **Dump Party Finder rows** in the debug window: every
    row should say `match`, and its texts should be those on screen. Again scrolled halfway and to the end, on the
    second page, after **Refresh**, sorted the other way, in another category, and in the compact view. `NAME DIFFERS`
    on every row means the row shows the recruiter another way (send the dump); on some, that the ids aren't in the
    rows' order. If a plugin of yours shows more than 50 per page, dump with it on too: `Displayed` and how many ids are
    set say whether the rows past 50 can be marked. With more listings than fit, in both views, scrolled and not, no
    badge should be on a listing that isn't on pfsear.ch, and the dump says which rows are spare.
50. **Badges**: with a recruitment open for a listing you can find, its row should have a badge within a second or two,
    in both views and at another UI scale. It should follow the row as the list scrolls and the window moves, go when
    the row leaves the list, and not show over a game window covering it. With that
    window behind the Party Finder instead, it should show. The same goes for the Friend List's badges.
51. **Off means off**: untick **Party Finder: listings recruiting on pfsear.ch**: the badges should go, and browsing should send
    nothing (`by-listings` in the server's access log).
52. **Posting for another duty**: with no listing up, a recruitment for one duty and another duty last selected in
    Recruitment Criteria, press **Post to Party Finder**: it should set the slots, then stop with the window open and name
    both duties. With the right duty selected it should post. **End it, then post again** should still post by itself.
53. **Update that takes slots away**: narrow an open seat in game that someone asked for, then **Update pfsear.ch**, in both
    windows and with `/pfsearch sync`: it should name the slot and who asked for it, and send nothing on Cancel.
54. **Private with open slots**: make the listing private with the recruitment's password while slots are open on
    pfsear.ch. Nothing should be flagged, **Update pfsear.ch** should leave the slots open, and Apply should keep it private.
55. **Fixing the recruitment**: record yourself on a job of another role than you opened it with. The orange block should
    offer both ways, and **Update pfsear.ch instead** should ask, then make the recruitment match the listing.
56. **Visibility**: in the main window, make a recruitment private for one friend and one character found by name, and
    **Save**. The website should agree, and the Party Finder listing should be unchanged. Set it back to **Everyone**. Then open
    one that's private from the start, from the preview.
57. **A server without it**: against a pfsear.ch that doesn't have it yet, both buttons should be greyed out, with a tooltip
    saying so, and never say "everyone" for an open recruitment.
58. **Auto-refresh offered**: with **Auto-refresh** off, open a recruitment with **Check for new registrations automatically** ticked:
    Settings should show Auto-refresh on. Again with it unticked: it should stay off, and both windows should say so by
    the pending registrations, until **Turn on**.
59. **Old and failed checks**: with **Auto-refresh** off, leave the main window open for over 5 minutes: "… min ago" and
    the dot should turn orange, and "match the party" should go. Then go offline and press **Refresh**: both windows
    should say "couldn't check" in red, with the reason on hover.
60. **Buttons that stay put**: with two or more registrations, accept the first in each window without moving the pointer:
    its row should say "Accepting…", then "Accepted", and the next one shouldn't move up until a moment after the
    pointer leaves the list. Meanwhile change the listing: the orange block should appear below the registrations.
61. **Live**: with **Auto-refresh** on, both windows should say "live" within a few seconds of logging in. Register for a
    slot from the website: it should show, and notify, within a second or two, also with every pfsear.ch window closed.
    Open a recruitment on the website: it should show up as quickly. Leave it for over 15 minutes: "live" should stay, and
    never turn orange.
62. **Not live**: "live" should turn into "… s ago" when you untick **Auto-refresh**, log in to a character the recruitment
    isn't for, or, within about two minutes, lose the connection; and come back by itself once that's over.
    Against a pfsear.ch that doesn't have it yet, it should never say "live" and check every interval.
63. **Reloading**: while "live", disable the plugin and enable it again in `/xlplugins`: neither should hang the game or
    leave an error in `/xllog`, and it should be "live" again.
64. **Someone joins**: with your listing up and matching, have someone join through it. About 5 s later "Updated pfsear.ch"
    should name them and the recruitment show them in their slot, with no "out of date" notification before. Do it with
    every Party Finder window closed since before they joined. Repeat with someone who
    has a pending registration (accepted), with **Auto-refresh** off, and with the listing differing from the
    recruitment (no update; "out of date" about 35 s later).
    Then have someone without a registration leave, with every Party Finder window closed: the orange block should say it
    waits for the Party Finder, and "Updated pfsear.ch" should follow once you open it and your listing's details, with no
    "Your listing differs" before. The slot should be open for the jobs the listing's seat takes. Repeat with an accepted
    member (their slot stays reserved, and it updates after **Apply to Party Finder**), and from a full party, posting the
    listing again. Untick **Update pfsear.ch automatically**, have someone join, tick it: it updates about 5 s later.
65. **Adding and removing from the Friend List**: right-click a friend without a badge and pick **Add to pfsear.ch friends**: an
    hourglass, then the check and a notification naming them, and the website lists them. Add three more in quick succession, close the Friend List and
    open it again after about 15 s: all have the check. A friend with the check has **Remove from pfsear.ch friends**
    instead: the check goes, a notification says so, and they stay in the game's list. One on your pfsear.ch
    blacklist has it greyed out. Start an import of several in **Friends and parties** and add someone during it: they get
    the hourglass, and the check after it's done. Offline, a toast or the chat log says why, and the badge turns red.
    Other right-click menus (chat, party list, Player Search) shouldn't have the entry.
66. **Notes and groups**: on the website, write a note with several lines and a `%` on a friend, put them in two groups,
    and write one on somebody blacklisted. In game, the friend's badge is a page with both in its tooltip, also when they're in one
    of the game's friend groups (♣, ▲) and after scrolling, and
    **Friends and parties** has them under the names on both tabs, a long note cut with "…" and whole in its tooltip.
    Pick a group: its members, one who isn't on the game's friend list among them, and its note. Change something on
    the website, then press the reload button. Hold a slot and search for a group's name. Have the friend
    register: the icon by their name shows the note, in the main window and the compact panel.
67. **Changing notes and groups**: in **Friends and parties**, write a note with several lines, a `%` and an emoji on a friend, and one on
    somebody blacklisted; the website has both. A line too long for the field shows whole below it. Click into the game while
    writing: what you typed stays. Save one empty: it's gone. Make a group, and another from a friend's groups button, which puts them in it. A name you
    have already is refused before it's sent. In a group, tick several friends quickly in **Add friends**: all are in it. Take
    one out, rename the group (its note stays), delete it (its members stay on the list). Delete a group on the website and
    tick someone into it in the plugin: it says there's no such group, and the group goes. Offline, saving a note says why and keeps what you typed.
68. **Changing them from the Friend List**: click a friend's badge, with either button: a window opens beside it with their
    note and groups, and the game's menu doesn't. Save the note: the window closes and the badge is a page. The rest of the row still
    opens the game's menu, the list scrolls, and a badge under another plugin's window can't be clicked. Click another's badge with
    the window open: it moves there, and what you typed on the first is there when you click theirs again.
69. **Starting a planned one**: with only planned recruitments and a party up, the panel should list them. Press **Start
    with this party**: pfsear.ch should show it under Now, and the plugin should compare your party with it. With one on
    now, show a planned one in the main window: the button should be off, its tooltip naming the one that's on.
70. **Asking the party first**: plan one for **Later** with a saved party held for, and tick **Ask the party first**. pfsear.ch
    should show it as asking the party, and not list it for others. Answer as one of them on the website: their slot says so in
    the main window. Pick an answer for someone else with the arrow next to theirs, "can't make it" too: their slot opens. Press **Open
    to everyone**: the section goes, the pending registrations are back, and it's listed.
71. **Whether the listing is up**: with **Auto-refresh** on, a live recruitment and your listing up, change zones a few
    times and wait over 15 minutes: its page on pfsear.ch shouldn't warn. Take the listing down: the warning should come after
    about 2 minutes, and go within seconds of posting it again. Take it down and post it within 2 minutes: no warning. With
    **Close it once my party is full** off, fill every slot: the page should say that the party filled up, and warn about
    2 minutes after someone leaves. As a co-leader in someone else's party, nothing should change.
72. **Planning any duty**: with a listing up for one duty, press **Plan for later** in **Your recruitments**. The duty list
    should open under its button with the search focused: type "dmu", move with Up and Down, press Enter, and the title
    should follow. Escape should close the list and keep the duty. Pick a dungeon: four slots. Plan it: it's planned on
    pfsear.ch with that duty, and the one for your listing stays as it was. Try it without a listing, and on a crafter,
    where your job has to be picked.
