# Tenebris (Dalamud plugin)

A Dalamud plugin for party leaders who fill their **Party Finder** listing through a **tenebris** site.

On tenebris, a leader whose listing is up opens a *recruitment*: a title, an optional duty, notes and earliest start,
and a party composition. Members reserve a spot by registering for a specific slot, and the leader accepts or declines
them. A leader has at most one open recruitment at a time (like the game's one listing per character); it stays open
until the leader closes it, or closes by itself 12 hours after opening (or after its earliest start, if later).

This plugin runs on the leader's game client and:

- polls the leader's open recruitment from tenebris (HTTP only) and shows it, slot by slot;
- lists pending registrations with **Accept** / **Decline** buttons (tenebris API calls, nothing in-game);
- compares the recruitment with your current in-game party and works out what your listing should look like:
  - a slot with no accepted member: **open** for its accepted jobs;
  - a slot whose accepted member is already in your party: **seated** (the game seats them; nothing to recruit);
  - a slot whose accepted member is *not* in your party yet: **omitted**, i.e. reserved for them, so a random player
    can't take it;
- lists the resulting **Pending Party Finder changes**, and applies them to your listing when, and only when, you
  press **Apply to Party Finder**;
- notifies you locally (toast and/or a line in your own chat log) when a new registration comes in or the listing
  needs a change. Nothing is sent anywhere.

When a reserved member joins your party, the pending changes offer to reopen their slot; when someone leaves, they
offer to put the slot back.

## Policy note (read this before changing anything)

Dalamud's plugin rules forbid interacting with the game server automatically ("polling data or making requests
without direct interaction from the user") and submitting things "that would not be possible by normal means". A
version of this plugin that re-posted your listing by itself whenever tenebris changed would break both. So the
design is:

- **The background poll only ever talks to tenebris**, over HTTP. It never touches the game.
- **Every game-affecting action happens only because you pressed a button**: "Apply to Party Finder" drives the game's
  own Party Finder windows the way you would by hand (open your listing, Edit, set the slots, Recruit Members).
  Notifications tell you a change is *needed*; they never make it.
- **It only writes what the game's own Recruitment Criteria window can produce**: per-slot job selections and omitted
  slots. The plugin refuses to write any slot mask with bits the window can't set.

Even so, a plugin that clicks through game windows on your behalf is a judgement call for the Dalamud plugin
reviewers. Distribute it through a **custom plugin repository** unless the official repository accepts it.

## Setup

1. In tenebris, open **Settings** and create a **plugin token**. It's shown once; copy it.
2. In game, type `/tenebris` (or open the plugin's settings from `/xlplugins`).
3. Under **Settings**, enter the tenebris URL (e.g. `https://tenebris.example.com`) and paste the token. Press
   **Test connection**: it calls `/api/plugin/me` and shows who the token belongs to.
4. Open your recruitment on tenebris. There's nothing to pick in the plugin: it polls `/api/plugin/recruitment`, which
   is always your one open recruitment, every 30 s (configurable, never more often than every 15 s). It sends
   `If-None-Match`, so an unchanged recruitment costs an empty `304`, and no open one an empty `204`.

The token is stored in plain text in the plugin's config file (`~/.xlcore/pluginConfigs/Tenebris.json` on
XIVLauncher.Core). Revoke it in tenebris if that file leaks.

## Using it

- **Recruitment**: the open recruitment's title, duty, notes, earliest start (if any), when it closes by itself, and a
  **[Full]** badge when every slot has an accepted member (it stays open: a withdrawal or release reopens a slot).
  With none open, it says so and links to tenebris.
- **Pending registrations**: Accept / Decline call tenebris and update the view immediately. If tenebris answers
  `409` (the registration changed, a concurrent change, or the recruitment closed or expired), the plugin shows the
  message and fetches the current state.
- **Pending Party Finder changes**: what would change in the listing, slot by slot. Greyed entries are bookkeeping
  only (someone joined into an open slot; the game already seated them) and need no apply.
- **Apply to Party Finder**: brings the listing in line. Two modes:
  - *Edit the listing in place* (default): opens your listing, presses **Edit**, sets the slots, presses
    **Recruit Members**. No gap without a listing.
  - *End it, then post again*: presses **End Recruitment**, confirms the game's prompt, then posts again from the
    Party Finder window.
  - With no listing up, it opens the Party Finder and posts a new one from the criteria the game remembers (duty,
    comment, etc. are whatever you used last). If no duty is selected it stops and leaves the window to you.
  - Untick **Press Recruit Members for me** to have it stop with the Recruitment Criteria window open, so you check and
    submit yourself.
- **Mark as applied**: you set the listing up by hand; record the current state as what the listing looks like.
- The recorded listing state belongs to one recruitment. When you close it (or it expires) and tenebris answers `204`,
  or a different recruitment is open next time, the plugin forgets the recorded state instead of comparing the new
  recruitment against the old listing, and "change needed" notifications stop while none is open.
- Every step is logged under **Steps** and in `/xllog`. If a precondition fails (you're not the party leader, a window
  didn't open, a button was disabled, the game asked a yes/no question) it **stops and tells you** instead of carrying
  on. It never answers the game's party-composition warning for you.

### How tenebris slots map to in-game seats

A tenebris `position` identifies and orders a slot; it isn't the in-game seat number, because the game decides who
sits where: the party leader
is always seat 1, current party members are seated next (each seat locked to that member's job), and omitted seats
are always moved to the end. So the plugin leaves occupied seats alone, puts the open slots into the free seats in
tenebris order, and omits every remaining seat (reserved slots, and seats the composition doesn't use).

## Building

Requirements:

- .NET SDK 10 (`dotnet --version`).
- Dalamud's dev files. The `Dalamud.NET.Sdk` finds them on its own: `~/.xlcore/dalamud/Hooks/dev` on Linux
  (XIVLauncher.Core; launch the game once so it downloads Dalamud), `%AppData%\XIVLauncher\addon\Hooks\dev` on Windows.
  Set `DALAMUD_HOME` to use another folder. This repository targets **Dalamud API 15** (`Dalamud.NET.Sdk/15.0.0`).

```sh
dotnet build Tenebris.slnx              # Debug: Tenebris/bin/x64/Debug/Tenebris.dll
dotnet build Tenebris.slnx -c Release   # Release: also Tenebris/bin/x64/Release/Tenebris/latest.zip
dotnet test Tenebris.slnx               # unit tests (no game needed)
```

Projects:

| Project | What |
|---|---|
| `Tenebris` | The plugin: window, party reading, Party Finder applier, debug logger. |
| `Tenebris.Core` | No Dalamud dependency: API client and recruitment poll loop, job code ↔ slot mask mapping, reconciler, diff, seat planner. |
| `Tenebris.Core.Tests` | xUnit tests for `Tenebris.Core`. |

## Loading it as a dev plugin (XIVLauncher.Core on Linux)

1. Build (Debug is fine).
2. In game: `/xlsettings` → **Experimental** → **Dev Plugin Locations**, add the full path to the built
   `Tenebris.dll`. Dalamud runs under Wine there, so use the Wine path to your Linux file system, e.g.
   `Z:\home\<you>\PhpstormProjects\pfsearch-dalamud\Tenebris\bin\x64\Debug\Tenebris.dll`. Save.
3. `/xlplugins` → **Dev Tools** → **Installed Dev Plugins**, enable **Tenebris**. Rebuild and use the reload button
   to pick up changes.

## In-game checklist for the owner

None of the game-side behaviour could be tested while writing this (no game client available). Everything the
applier relies on that isn't confirmed lives in `Tenebris/Game/PartyFinderUi.cs`. Use the **Debug: Party Finder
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
   invite them → the plugin should offer to reopen their slot. Then close the recruitment on tenebris and check the
   window says none is open and the recorded state is gone.
10. **Data Center tab**: posting a new listing is refused unless the Party Finder is on the Data Center tab
    (`SearchAreaTab == 0`). Confirm that's both necessary and the right value.
11. **What the game does with an invited reserved member** while the listing is up (do they take the omitted seat,
    or an open seat that accepts their job?). The diff asks for a re-apply either way.

## Troubleshooting

- `/xllog` shows every apply step (`[Apply] ...`) and debug line (`[PF debug] ...`).
- "Token invalid or revoked": create a new token in tenebris.
- "Not allowed …": a `403`. Either the recruitment isn't the token owner's, or the owner is no longer a member of the
  Tenebris Discord server.
