# Using the plugin

Everything the plugin does, in detail. The [README](../README.md) has the short version.

## How it works

On pfsear.ch, a leader whose listing is up opens a *recruitment*: a title, an optional duty, notes, earliest start and duration,
and a party composition. Members reserve a spot by registering for a specific slot, and the leader accepts or declines
them. A member leads or co-leads at most one open recruitment that's on now (like the game's one listing per character), and any
number planned for later. One is on now once the plugin says its party is up in the game, and planned until then, past its start too. Each stays open until a leader closes it, or closes by itself an hour
after its start (when it was opened, or its earliest start if later). Each sign of life from its leaders, such as this
plugin checking it, keeps it open for another hour, up to 12 hours after the start.

This plugin runs on the leader's game client and:

- fetches the leader's open recruitment from pfsear.ch (HTTP only) and shows it, slot by slot: when one of its windows
  opens or you press **Refresh**, and in the background, as changes happen, only if you turn that on;
- lists pending registrations with **Accept** / **Decline** buttons (pfsear.ch API calls, nothing in-game);
- compares the recruitment with your current in-game party and works out what your listing should look like:
  - a slot with no accepted member: **open** for its accepted jobs;
  - a slot whose accepted member is already in your party: **seated** (the game seats them; nothing to recruit);
  - a slot whose accepted member is *not* in your party yet: **omitted**, i.e. reserved for them, so a random player
    can't take it; likewise a slot you held on pfsear.ch for someone who isn't on it, until they join;
  - once no slot is open but some are still reserved, the reserved seats **open for their members' jobs** in a listing
    made **private with the recruitment's password**: members on other worlds can only join through the listing, and
    the password (sent when you call them in) keeps everyone else out. The plugin never makes a private listing public:
    that's yours to do in game;
- compares that with your party's **live** listing (read from the game, locally) and lists what differs, under
  **Party Finder listing**; as the party leader it applies the changes when, and only when, you press **Apply to
  Party Finder**; as a member it tells you what to ask the party leader to change;
- shows the recruitment's password for a private listing (and can make your listing private with it on Apply), and
  calls in the accepted members who aren't in the party yet, through pfsear.ch, when you press **Call everyone in**;
- notifies you locally (toast and/or a line in your own chat log) when a new registration comes in (seen while checking
  in the background) or the listing needs a change. Nothing is sent anywhere;
- marks the listings recruiting on pfsear.ch in the game's own Party Finder list, with their open spots on hover (see
  **Listings recruiting on pfsear.ch**);
- closes the recruitment on pfsear.ch when you press **Close recruitment…**, or by itself once your party fills up to 8.

When a reserved member joins your party, the comparison asks to reopen their slot; when someone leaves, it asks to
put the slot back.

## Setup

Only the badges on [listings recruiting on pfsear.ch](#listings-recruiting-on-pfsearch) work without this; everything
else needs the plugin connected to your pfsear.ch account.

1. In game, type `/pfsearch` and press **Connect to pfsear.ch**. The same button is under **Connection** in the settings
   (`/pfsearch settings`, the cog in the window's title bar, or the plugin's settings in `/xlplugins`).
2. Your browser opens pfsear.ch. Sign in with Discord if it asks, check that it's you, and press **Allow**. The page then
   says **Connected**, and the plugin shows who it's connected as, by their first-claimed character ("a member" with none).

   The plugin waits 5 minutes for your answer, on a port of your own computer that the browser comes back to, so it has to be
   a browser on the same computer. If it can't get back to the game, open **Connect with a token instead** in the
   settings, press **Create one**, make a token on the page that opens, and paste it there. It's shown only once.

   **Disconnect** revokes the plugin's access. So does **Revoke** in your pfsear.ch Settings.

   For debugging, **Override URLs** in the debug window (**Open the debug window**, under Connection) replaces
   pfsear.ch with another server, which has its own tokens: **API URL** is where the game reaches it (say
   `http://localhost:8124` under Wine), and **Website URL** where your browser is signed in (say
   `https://tenebris-server.wip`), for every link the plugin opens; empty means the API URL. While either is set,
   Settings says so.
3. Open your recruitment on pfsear.ch, or straight from the game with **Open from my listing** (below). The
   plugin shows the open recruitment you lead or co-lead that starts first (`/api/plugin/recruitment`), or the one you
   pick in **Your recruitments** (`?recruitment=<id>`; `/api/plugin/recruitments` lists them). It checks by default only when the pfsear.ch window or panel opens (at most every 15 s), when you press
   **Refresh**, and after your own actions in the plugin. Tick **Auto-refresh** under
   **Behaviour** in the settings to have it check by itself for as long as you're logged in. It then stays connected to
   pfsear.ch, which tells it at once when a recruitment you lead or co-lead changes ("live" in place of how long ago it
   checked), and checks every 5 minutes besides; while it can't connect, it checks every 30 s (configurable, never
   more often than every 15 s). New registrations then notify you, and each check is a sign of life that keeps the
   recruitment open (pfsear.ch closes one by itself an hour after its start without one). While it's off, the pending
   registrations say so, with **Turn on**, and the preview offers it with **Check for new registrations
   automatically** (ticked), which turns it on once the recruitment is open. It doesn't check by itself
   while you're logged out, or on another of your characters than the recruitment is for, so one left behind closes.
   While the recruitment's listing is yours, each check also says whether it's up (see
   [below](#whether-your-listing-is-up)).
   It sends `If-None-Match`, so an unchanged recruitment costs an empty `304`, and no open one an empty `204`.

The token is stored in plain text in the plugin's config file (`~/.xlcore/pluginConfigs/PfSearchCompanion.json` on
XIVLauncher.Core). Press **Disconnect**, or revoke it in pfsear.ch, if that file leaks.

The plugin was called Tenebris before (`/tenebris`, InternalName `Tenebris`). Dalamud sees pfsear.ch as a new
plugin: install it from the repository and remove Tenebris. On its first start it takes over Tenebris's settings
(`pluginConfigs/Tenebris.json`), token included, so there's nothing to set up again.

## Using it

The main window (`/pfsearch`) shows one thing after another, with no tabs: the recruitment, **what needs attention**,
the pending registrations, and the party's slots. What needs attention is an orange block that's only there while
something is: your listing differs from the recruitment (with **Apply to Party Finder** to change the listing, and
**Update pfsear.ch instead** to change the recruitment, as only you know which one is right), or pfsear.ch is behind the
game (with **Update pfsear.ch**). While neither is, the line at the bottom says they match, and **…** beside it still
offers both. The rest has its own windows: **Friends and parties** (the button at the top), **Settings** (the cog in the
title bar), and a debug window opened from there or with `/pfsearch debug`.

- **Recruitment**: the open recruitment's title, duty, earliest start and how long it goes on (if set), when it closes by itself (hover those for
  its notes), and a
  **[Full]** badge when every slot is taken, by an accepted member or an occupant (it stays open: a withdrawal, a
  release or a sync can reopen a slot). **Open in browser**, next to the title, opens the recruitment's page on the
  website (`/recruitments/{id}` on the picked server; the tooltip shows the link), and the copy button beside it copies
  that link. People are always shown by character, never by a Discord name: "Led by" the leader's character (shown once there's a co-leader, or you're one), co-leaders by their first-claimed character (or "a
  member"), registrations by the character they registered with.
  The clock button to the left of those two opens **History**: who did what in the recruitment, the latest first
  (`GET /api/plugin/recruitments/{id}/history`), loaded again whenever the recruitment changes. **Answered for them** marks an
  answer to "Can you make it?" that someone other than the person asked gave, **Different account** a personal link used
  by an account without the character asked, and **Plugin** what was done from the plugin.
  **Recruitments (3)** at the top opens **Your recruitments**: all your open ones, on now and planned, with their duty,
  start, how long they go on (if set), how full they are and how many registrations are pending, and a search by title or duty. Click one and this
  window shows it, and everything you do here is about that one. Once it closes, the window is back to your party's.
  The compact panel, the notifications, `/pfsearch sync` and closing when the party fills up don't follow what you pick:
  they're always about the recruitment **your party is for**. That's the one your party's listing fills, else the one
  that's on now. When yours are all planned for later, the panel lists the next three, each with **Start with this party**,
  which the main window has for a planned one too (`POST /api/plugin/recruitment/live`): it's on now from then on, before
  its planned start as well. While another of yours is on, the button is off and says which. The plugin never starts one
  by itself. One whose start has passed says **Waiting to start**.
  While you **ask the party first**, **Asking the party** takes the place of the pending registrations (nobody else can
  register yet): how many confirmed, are tentative, haven't answered or can't make it, and **Open to everyone**
  (`POST /api/plugin/recruitment/open-to-everyone`), which lists it for the rest. The slots say each one's answer. The arrow
  next to it answers for someone who told you themself (`POST /api/plugin/invitations/{id}/answer`), also after it's open to
  everyone. Those who took their slot on pfsear.ch change it there.
  **Plan for later**, under **Your recruitments**, plans one for any duty, whatever you're doing now (see
  [below](#planning-one-for-later)).
  With none open, it says so and offers **Open from my listing** (a preview here, filled in from the game; see below) and
  **Plan for later**. While your party's listing can't be read, it says why.
- **Visibility**: the button by the password says who sees the recruitment on pfsear.ch, and changes it
  (`POST /api/plugin/recruitment/audience`), for the leader and co-leaders: everyone, or only the characters you pick from
  your pfsear.ch friends or find by name, and optionally anyone with the link. Its leaders and those registered always see
  it. The preview has the same before opening one. It has nothing to do with the Party Finder listing being private: that's
  the password.
- **Plugin and pfsear.ch of different ages**: pfsear.ch says which version of its plugin API it has (`apiVersion` in
  `/api/plugin/me`, see `ApiVersions`). What it doesn't support yet is greyed out and says so in its tooltip, and when it
  no longer supports this plugin, the main window asks you to update it.
- **Pending registrations**: Accept / Decline call pfsear.ch and update the view immediately. **Decline** opens a small
  menu: Decline, Decline + block 30 min, Decline + block 2 h, or Decline + ban for this recruitment (asks first). A block
  keeps them from registering again for that long; a ban, for as long as the recruitment is open, and out of its
  public chat. Blocks can be lifted on pfsear.ch. The leader's own registration only gets a plain Decline. If pfsear.ch answers
  `409` (the registration changed, a concurrent change, or the recruitment closed or expired), the plugin shows the
  message and fetches the current state. Registrations **waiting without a slot** (a sync removed the slot they asked
  for) are listed separately: Accept offers the open slots that take their job and accepts into the one you pick.
- **Update pfsear.ch from the game** (or `/pfsearch sync`): see below. `/pfsearch panel` detaches the compact panel (see
  below).
- **Close recruitment…** (main window and compact panel) asks first, then closes it on pfsear.ch
  (`POST /api/plugin/recruitment/close`): nobody can register any more, and the plugin shows your next one, or none open.
- **Open it again**, with none open: opens the last one closed again, by hand or by itself, for 3 hours after
  (`POST /api/plugin/recruitments/{id}/reopen`). It keeps its link, slots and registrations. If your listing changed
  meanwhile, the usual comparison says so. pfsear.ch refuses it while a leader of it has another one on now.
- **Close it once my party is full** (Settings, **Behaviour**, on by default): once your party fills up to 8 while the
  recruitment is open, and stays full for 10 s, the plugin closes it on pfsear.ch and notifies you. Only a party with
  an accepted member (the leader included) or an occupant in it counts, so a co-leader's own unrelated party doesn't;
  a party that was already full when the recruitment was opened doesn't either, and it happens once each time it's opened.
- **Update pfsear.ch automatically** (by the party's slots here and in the compact panel, and as **Update pfsear.ch when
  someone joins or leaves my party** in Settings, **Behaviour**; on by default): once someone joined or left and the party
  stayed the same for 5 s, the plugin updates pfsear.ch from the game by itself (see
  [below](#when-someone-joins-or-leaves)) and notifies you. Ticking it takes over what changed before, too.
- **On another of your characters**: a recruitment for one of them isn't compared with the party of the one you're on.
  With your listing up, **Open one for …** drafts one for this character; opening that draft closes the other, and
  nothing happens until then. One planned for **Later** leaves the other open. A recruitment where the character you're
  on has a slot is compared as usual.
- **Password**: the recruitment's password for a private listing (a number from 1000 to 9999), which you and your
  co-leaders always see, with **Copy** (to paste into Recruitment Criteria). **Generate** has pfsear.ch pick one; or
  type your own and **Set** (anything outside 1000-9999, leading zeros included, is refused right there, in
  pfsear.ch's words); **Clear** removes it. If someone else changed the recruitment at the same moment (`409`), it's
  fetched again and says so. Each is a pfsear.ch call on your click (`POST /api/plugin/recruitment/password`).
  The companion panel shows it with Copy.
- **Call everyone in** (or `/pfsearch callin`): when your private listing is ready, pfsear.ch messages each accepted
  member who isn't in the party yet (a Discord DM, if they allow it) that they can join now, with the password. It
  first lists who'd be called and waits for you to confirm; nothing is sent before. "In the party" is what pfsear.ch
  knows from the last sync, so the list points out anyone who's in your party now but would still be called (sync
  first to leave them out), and warns when your listing isn't up or isn't private with the password yet. It then
  shows "Called in 2", or pfsear.ch's message when it's within 2 minutes of the last call-in; the time of the last
  call-in shows next to the button. Disabled while nobody is to be called.
- **Accepted members** show whether they're **in the party** or **not joined yet** (pfsear.ch's `inParty`, from the last
  sync), and when the game's party says otherwise, both ("in the party now; pfsear.ch says not joined yet (sync)").
  Someone who joined into a slot pfsear.ch still shows open shows as "open on pfsear.ch · Name@World joined (sync)", in
  orange, not as if pfsear.ch knew.
- **Slots** come in two tables: the taken ones (whoever holds each, with their job's icon), then the open ones (the
  jobs each takes), each row ending with the slot's position (H1, R2, …). They aren't numbered: the plugin names a
  slot by its position, or its jobs. Open slots show the game's own icons: a role icon when a slot takes every
  level-capped job of a role (all four healers is the healer icon; every job is all three role icons), job icons for
  the rest. Hover an icon for its name.
- **Hold for**, beside each open slot in the main window: the members of your saved parties who play its jobs, as
  buttons. One click holds the slot for them, by name and on those of their jobs it takes (the **Holding slots** calls
  below). Whoever would rather stand on its position comes first, then those with its jobs highest on their list, and
  those with a slot, a registration waiting or a seat in your party already are left out. What doesn't fit opens with
  **+2**. A slot held by job alone ("someone on WAR") has the same buttons, to say who's coming.
- **Beside your party's Party Finder windows**: while **Recruitment Criteria** is open (you editing yours, or a member
  viewing the party's), or the details of **your party's own listing** (the current party leader's; another party's
  listing doesn't count), a compact pfsear.ch panel sits next to that window (on its right, or its left when there's
  no room) with the recruitment, its slots, pending registrations with Accept/Decline, and the sync button with its
  source, the password with Copy, plus **Open pfsear.ch** (this plugin's window) and **Open in browser** (the recruitment's page on the
  website), with a button to copy its link. The list on its own gets no panel. With both open it goes with the one opened
  last. It follows the window
  and goes when it closes; it only reads where the windows are and which listing the details show. Turn it off with
  **Show it next to my party's Party Finder windows** in the settings, under **In game**. Whether the listing and
  pfsear.ch are out of date, and the button that updates pfsear.ch, only show while they are.
- **Detached panel**: the button in the panel's title bar (or **Detach it** under In game in the settings, or
  `/pfsearch panel`) keeps it open on its own, wherever you drag it, with or without the Party Finder (say, once a full
  party has closed the listing). It remembers where you left it, and stays detached across sessions. Collapse it to its
  title bar (the arrow, or double-click the title), which says how many registrations are pending ("pfsear.ch · 2
  pending"). With no recruitment open, it offers **Open from my listing** and **Open on the website**, as the main
  window does. Closing it (or its title bar button again) puts it back beside the Party Finder windows, never
  collapsed.
- **Open Recruitment Criteria** (in the detached panel and the Party Finder listing section, while neither of your
  party's windows is open): opens the Party Finder and presses its **Recruit Members** button, as you would by hand.
  That's Recruitment Criteria (yours to edit without a listing up, the party's to view as a member) or, while you lead
  and your listing is up, **Open your listing** (its details). The plugin then reads it as when you open it yourself,
  for the comparison and the sync. It only opens windows, on your click; it never edits or submits anything. If the
  Party Finder was open already and pressing its button there brings nothing up, it closes the Party Finder, opens it
  again and presses the button once more.
- **Party Finder listing**: how the party's listing compares with the recruitment, read live, never from a record of
  what was applied. Seats the game has given to party members are theirs and aren't compared. The free seats are
  compared as a set of masks (the game reorders open seats and moves omitted ones last), and omitted seats are
  counted. Base classes and limited jobs in a seat are ignored: picking a whole role in the game adds them. It says
  "The listing matches", or lists only the seats that differ (a seat open for other jobs, a seat to open, a seat to
  omit, with whom it's reserved for).
  - **As the party leader** (you own the listing), it reads your listing (`StoredRecruitmentInfo`) every second while
    it's up. With none up, it lists what posting one sets. While Recruitment Criteria is open it compares what's in
    that window, which isn't posted until you press Recruit Members, so it says so and doesn't notify. A "Your
    listing differs from the recruitment" notification goes out once per new difference while your listing is up.
  - **As a member**, it says who leads the party and owns the listing, and compares the party's listing as your
    client last saw it, from the freshest usable source in the sync's order (the party's Recruitment Criteria, then
    the listing's details, then the list page), naming the source and its age. Differences are worded as what to ask
    the party leader to change ("Ask the party leader to omit a tank seat (reserved for ...)"). Without a fresh
    source it tells you to open the party's Recruitment Criteria or listing details. One notification when it starts
    differing (again only after it has matched), worded to pass on. None of the apply controls show for a member.
  - Separately, **whether pfsear.ch is up to date with the party**, since a listing that needs no change can still
    mean pfsear.ch is behind: "pfsear.ch: up to date with the party", or "pfsear.ch is out of date (N changes)" with what
    a sync would change (someone joined into a slot pfsear.ch shows open; an accepted member in the party whom pfsear.ch
    has as not joined yet, or the reverse; an occupant who left; an accepted member whose seat in the listing records
    a job their slot doesn't take; someone pfsear.ch has no slot for) and an **Update pfsear.ch from the game** button
    right there. The companion panel shows both too, in short. It never says only "matches" while pfsear.ch is behind.
  - A sync keeps an accepted member's slot as it is, so it can't fix one sitting on a job their slot doesn't take
    (they came on another job, or picked the wrong one when registering, the leader included). That change comes with
    **Record as SGE** (their seat's job), which asks first: confirm, and pfsear.ch records them as SGE, with their slot
    taking SGE alone from then on (it opens for SGE if they leave). That's `POST /api/plugin/registrations/{id}/job`,
    which needs a pfsear.ch recent enough to have it; an older one says it didn't find it.
  - A slot held on the website for someone by name is theirs once that name is in the party: with a world, that
    character exactly; without one ("Solan Ambry"), whoever has that name, on any world and any job. One held by job
    alone is for whoever else plays that job, or one they'd swap to ("WAR or GNB", as the website shows it). Part of a
    name ("Avis", "Corinna") matches nobody, and isn't taken for whoever plays the held job either. Instead, under
    someone pfsear.ch has no slot for (or shows in an open one), the plugin asks: **Is this Avis, held for M1
    (VPR)?**, for each held slot whose name their name starts with word by word ("Avis" or "A. Nim" for Avis Nim), on
    its world if it has one (or by the whole name). **Yes, it's them** records on pfsear.ch that the slot is held for
    Avis Nim@Shiva (`POST /api/plugin/recruitment/held`, refused if the slot is held for someone else by then); the
    next sync then seats them there, and the reservation stops counting against the 8 slots. **No** stops asking
    (until the plugin restarts). The other held slots, for a name that doesn't fit at all or for a job alone, are in a
    **Held a slot for them?** picker, which asks first.
    One notification ("Mina Vari joined; update pfsear.ch from the game.", or "Avis Nim joined: is this Avis?")
    per new difference, behind the usual toggles, and the call-in confirmation says to sync first.
- **Apply to Party Finder** (party leader only): brings the listing in line. Two modes, under **Behaviour** in the settings:
  - *Edit the listing in place* (default): opens your listing, presses **Edit**, sets the slots, presses
    **Recruit Members**. No gap without a listing.
  - *End it, then post again*: presses **End Recruitment**, waits for the listing to end (the game doesn't ask
    first; a prompt, should one appear, is confirmed), then posts again from the Party Finder window.
  - With no listing up, it's **Post to Party Finder**: it opens the Party Finder and posts a new one from the criteria
    the game remembers (comment, etc. are whatever you used last). If no duty is selected, or another one than the
    recruitment's, it sets the slots, then stops before posting and leaves the window for you to pick the duty.
  - The compact panel has the same button while the listing differs. It's disabled while Recruitment Criteria is open.
  - Untick **Press Recruit Members for me** to have it stop with the Recruitment Criteria window open, so you check and
    submit yourself.
  - Whether the listing is private is yours to choose in Recruitment Criteria: Apply leaves a public one public. A
    private one is compared with the recruitment's password, if it has one, and flagged when it takes another; Apply
    then sets the recruitment's (it writes `StoredRecruitmentInfo.Password`). A password outside 1000-9999 (including
    "private, nothing entered", which the game stores as 0) is reported as set in game, not by pfsear.ch. The plugin
    only ever writes 1000-9999. While only reserved members are left to join, Apply makes the listing private itself.
- There's no recorded "applied" state any more (no **Mark as applied** or **Forget**): the live listing is the truth.
  Those notifications stop while no recruitment is open.
- Every step is logged under **Steps** and in `/xllog`. If a precondition fails (you're not the party leader, a window
  didn't open, a button was disabled, the game asked a yes/no question) it **stops and tells you** instead of carrying
  on. It never answers the game's party-composition warning for you.

### Co-leading

Only the owner of a Party Finder listing can change it in game, and that's whoever is party leader there. When the
recruitment's organiser on pfsear.ch isn't the one with the listing up (say a static's raid lead organises, but another
member owns the listing tonight), the organiser adds that member as a **co-leader** on pfsear.ch.

- The co-leader's plugin follows the recruitment they co-lead, just as the leader's follows theirs. The window says **You co-lead this**, and shows who leads it and the
  co-leaders.
- A co-leader can do what the leader can, here and on pfsear.ch: accept, decline and release registrations, and keep the
  listing in line with **Apply to Party Finder**. Only the leader adds or removes co-leaders (its co-leaders do, for one
  led by a character nobody claimed on pfsear.ch); a co-leader can step down on pfsear.ch.
- At the controls, the co-leader is seat 1 in game. Without a registration of their own they hold that seat outside
  the composition and never count as a random who took a slot (a sync records them as that seat's occupant). The pfsear.ch leader's slot is treated like any accepted
  member's: kept omitted until they join, then reopened. So a co-leader without a slot only fits when the recruitment
  leaves room for them (7 slots or fewer for an 8-player duty); otherwise the plugin refuses to apply and says why.
  Registering for a slot themselves, or a sync, avoids that.
- If the co-leader is removed or steps down, pfsear.ch answers that it isn't open for them on the next poll and the plugin stops
  following it; an Accept or Decline in the meantime gets a `403`, which the plugin explains before refetching.
- **Open from my listing** as a member makes the party's leader in the game the recruitment's leader, with you as a
  co-leader (below). If you already lead or co-lead one that's on now, pfsear.ch says so (`409`) and the plugin shows
  that one.

### Opening a recruitment from your listing

With no recruitment open and a Party Finder listing up for your party, **Open from my listing** drafts one out of
it, whether you're the party leader or a member. It reads, locally only, from the same sources a sync uses, in the
same order: your own listing (`AgentLookingForGroup.StoredRecruitmentInfo`) when you're the party leader with it up;
as a member, the party's Recruitment Criteria when they're fresh and consistent, else the party leader's listing as
your client last received it (its details, or a page of the list). With none usable it says why, as the sync does.
Nothing is sent to the game server, and nothing to pfsear.ch until you confirm.

- **Who leads it**: as the party leader, you. As a member, the party's leader in the game: the plugin sends their
  character by name and home world, and whoever claimed it on pfsear.ch leads the recruitment, with you co-leading it
  from the start (the leader can remove you as a co-leader on its page, and you can step down). When nobody claimed
  it, that character leads it by name, sitting in its slot as an occupant, and you co-lead it: with no leader on
  pfsear.ch, its co-leaders add and remove co-leaders, and the last one can't step down (close it instead). The main
  window then says the leader is **not on pfsear.ch**. Tick **Lead it yourself instead** in the preview to lead it, with
  the party leader as an occupant: for when they lead or co-lead another recruitment that's on now, or would rather not lead
  it.
- **Slots**: the leader's seat first, then every open seat in order. Every other member already in the party (you
  included, when the party leader leads it) is sent as an **occupant**: pfsear.ch gives each a slot of its own, taken by
  them. Omitted seats are left out. Each seat's jobs are mapped to pfsear.ch job codes; base classes, Blue Mage and
  anything else not level-capped are dropped, and a seat left with no job blocks the draft.
- **Seated members' jobs** (your slot, and every occupant) are the job the listing records for their seat, i.e. what
  they joined as, not what they're on now: registered as SGE and on WHM at the moment, you get a SGE slot (and H2).
  The recorded job is the occupied seat's mask when it names exactly one job (criteria, your own listing) or the
  seat's "job present" (a received listing or its details). Only when the seat records none, or more than one job,
  is the member's current job used. The preview says which: "SGE (listing)", "SGE (current job)", or "registered SGE,
  now on WHM" when the two differ. That job must be one a pfsear.ch slot takes.
- **Positions**: only the conventional ones are guessed, and only for an 8-seat party: each slot (yours, the open
  ones, then the occupants) gets the first of H1 (WHM/AST), H2 (SCH/SGE), R1 (BRD/MCH/DNC) and R2 (casters) not used
  yet whose jobs include all of the slot's. MT/OT and M1/M2 are never guessed: which tank or melee is which is the
  party's call, so tanks and melee start without a position, as does a slot taking every healer. Change any of them
  in the preview; a position can only be used once. Syncs send guessed positions for the seats the same way (and
  pfsear.ch never overwrites a position already set).
- **Someone on another job**: people switch job for a while after joining, so a slot keeps the job pfsear.ch has for
  its member, on screen and in every sync. While they're on another, that job's icon with a **?** follows their name in
  the slots tables. Click it to **Keep** their job (nothing changes) or **Swap to** the new one, which pfsear.ch then
  records right away. A swapped member keeps their slot and its position.
- **Changing anyone's job**: a member's job in the slots tables is a dropdown with every job, for when the recruitment
  has them on the wrong one. It's recorded the same way. For someone pfsear.ch doesn't have yet, it's kept in the plugin
  until the next sync sends it. Someone on a crafter has no job a slot takes: they're listed as **needs a job** by the
  sync button until you pick one, and in the preview before opening, where everyone's job can be changed too.
- **Flex**: right-click a job in that dropdown to mark it as one the member can also play; right-click it again to take
  it off. Flex jobs are outlined there and follow the member's name ("Kaito Rin (or VPR)"), on pfsear.ch too. Picking
  one makes it their job and the old one a flex job. Only for members pfsear.ch has, so update it first for others.
- **Changing positions** after opening: the slots tables, in the main window and the compact panel, have a position
  picker at the end of each row (none, or one of the eight), for the leader and co-leaders. Picking one another slot
  has moves it, leaving that slot without. Each pick is a pfsear.ch call (`POST /api/plugin/recruitment/labels`); a
  pfsear.ch that doesn't have it yet answers 404, and the plugin says so.
- **Holding the rest of the party**: when an 8-seat listing leaves seats of the standard setup out (two tanks, a pure
  and a shield healer, two melee, a physical ranged and a caster), say because only you are online and you recruit
  for one melee, the preview asks whether to hold them on pfsear.ch for the rest of your party ("Your listing leaves 6
  seat(s) out: 2 tanks, a pure healer, a melee, a physical ranged and a caster"), and won't open until you answer.
  **Yes, hold them** adds a slot for each, held by job alone for whoever plays its jobs (`"held": true` in `slots`),
  with H1/H2/R1/R2 guessed as for the others (change them in the preview): nobody can register for them, your listing
  keeps them omitted, and once the open slots fill, the plugin makes the listing private with the password, those
  seats open for their jobs, for your party to join through. **No, open it as it is** opens only the listing's
  slots. Each slot of the standard setup is matched to one of yours first by jobs it takes all of, then by any it
  takes; when one of yours matches none left (three "any healer" seats), or for any other party size, it doesn't
  ask. The website's form gets them held too, unless you said no (free any there).
- **Holding them for a saved party**: once you say yes, **Hold for** picks one of your saved parties with someone in
  it (yours, or shared with you; `GET /api/plugin/parties`, loaded when the preview opens; **Manage…** opens Saved
  parties), instead of whoever plays the jobs. Its members already in the party are left out, and the rest are ticked as
  coming: untick who isn't, and pick what becomes of their seat: **Open to anyone**, or **Kept for a guest** (held for
  whoever plays its jobs). Each one
  coming is held a seat by name and world, on the jobs of theirs it takes (`name`, `world`, `heldJobs` on the held slot): on
  their own position when it's among the seats, else for the job highest on their list, moving someone placed
  earlier when that lets both in. Someone no seat left takes is said so, with nothing held for them. The website's
  form gets the names too.
- **Picking who a seat is held for**: once you say yes, each held seat has a **Pick who…** button (**Change…** once it's
  held for someone by name), with or without a saved party. It opens the same popup as **Holding a slot for a friend**
  below. Someone who had another held seat moves to this one, and the saved party's other members share the seats left.
  Picking **whoever plays their jobs** under **Hold for** clears every name. The slot still takes all of the seat's jobs
  (only `heldJobs` are theirs), so it can be changed to someone on another job once the recruitment is open.
- **Saved parties** (**Friends and parties** at the top of the main window, the button beside the compact panel's party
  picker, or `/pfsearch parties`): the parties you play with, as on the website's My parties, changed from the game.
  **New party…** makes one, **Join with a link…** joins one with an invite link someone sent you. For each party:
  - **Members**: who's in it, with their jobs in the order they'd rather play them and where they'd rather stand.
    Owners and co-owners add someone (one of your characters, someone by name and world, or someone from your party
    in game), change them (click their jobs in the order they'd rather play them, which numbers them; click one off and on
    again to move it to the end) or remove them.
  - **Shared with…**: its owner, co-owners and members. Its owner makes members co-owners or back, and takes anyone's
    access away; a co-owner, a member's. Owners and co-owners make invite links (for a member, or a co-owner for its
    owner; working an hour to 30 days, for 1 to 25 people or anyone until then), shown once to copy and send yourself,
    and revoke the ones waiting. Nobody is looked up.
  - The **pen** renames it (its owner and co-owners), and the **bin** deletes it (its owner). When it isn't yours, a
    **door** in the bin's place leaves it.

  Each change goes to pfsear.ch on its click, one at a time (`POST /api/plugin/parties/…`), and the pickers below see
  it straight away. Removing someone, taking access away, leaving and deleting ask first.
- **Friend list** and **Blacklist** (tabs of the same window, `/pfsearch friends` or `/pfsearch blacklist`): adds
  characters on your friend list or blacklist in the game to the same list on pfsear.ch, a tab for each. It marks those
  on either list there already; a character is on one of the two at most. Tick some, or all, and press **Import**: only
  then are the ticked names and home worlds sent (`POST /api/plugin/character-lists/friends/import` or
  `…/blacklist/import`). pfsear.ch looks up the ones it doesn't know on the Lodestone, one every few seconds, and the
  window shows how far it is and who couldn't be matched; it goes on with the window or the game closed. It only goes
  that way: nothing changes in the game, someone removed there stays on pfsear.ch, and an import takes nobody off either
  list. The **×** beside someone who's on one takes them off it, asking first for the blacklist (`POST /api/plugin/character-lists/characters/…/remove`),
  and they can be ticked again.
  Friends are read from the game's memory: when there are none, open the friend list in the game first, as the plugin
  doesn't request it from the game server. The blacklist is read off the game's Blacklist window, so open that with the
  Blacklist tab open; the notes in it aren't read. **Open Friend List** and **Open Blacklist** on the tabs open them.
- **Notes and groups**: what you wrote about someone on pfsear.ch and the groups you put them in, which only you see. Under
  their name on the tabs above, in the tooltip of their Friend List badge (a page instead of the check when there's a
  note), beside your friends when holding a slot, and as an icon by the name of someone registered whom you have a note
  on. The buttons on top of the **Friend list** tab show one group: its note and everyone in it, on the game's friend
  list or not. They come with your lists (`GET /api/plugin/character-lists`), which a new registration loads too,
  at most once a minute; the button below a group loads them again.
- **Changing notes and groups**, on the same tabs, as on the website. The pen beside someone listed on pfsear.ch opens
  their note in their row, saved with **Save** or Ctrl+Enter (`POST …/character-lists/characters/…/note`, all of it; empty
  removes it). The button before it picks the groups a friend is in, or makes another with them in it. **New group** on top makes one
  (`POST …/character-lists/groups`), up to 20. In a group, **Add friends** picks from everyone on your friend list there, the pen changes its name and
  note (`…/groups/{id}`), the button at the end of a row takes them out, and **Delete group** asks first (`…/groups/{id}/delete`);
  its members stay on your friend list. Each tick puts a friend in or takes them out at once (`…/groups/{id}/members/…`, and `/remove`).
  Changes go one at a time in the order you made them. When one doesn't get through, it says why, what you typed stays, and
  your lists load again.
- **Friend List marks**: a badge beside each friend in the game's Friend List who's on your friend list on pfsear.ch.
  Opening the Friend List loads your lists from pfsear.ch (at most once a minute); nothing about your friends is sent.
  Clicking the badge opens a small window with your note on them and their groups, to change as above; it closes once the note
  is saved. Settings turns the badges off, or only the line in their tooltips that says to click them.
- **Adding or removing a friend from the game's Friend List**: right-click them there and pick **Add to pfsear.ch friends**. Only then
  are that friend's name and home world sent (`POST /api/plugin/character-lists/friends/import`, with them alone). Their
  badge is an hourglass until pfsear.ch has found them, then the check; a red one says on hover why they weren't added.
  A toast or your chat log, as picked in Settings, says when they're added or why not. pfsear.ch runs one import into the list at a time: those added meanwhile
  wait in the plugin and go together in the next one, so they're lost if the game closes first. Someone on your friend
  list there has **Remove from pfsear.ch friends** instead (`POST /api/plugin/character-lists/characters/…/remove`), which
  takes them off it with your note on them, once no import runs; they stay your friend in the game. For someone on your
  blacklist there the entry only says so.
- **Setting the listing up for a saved party**: with no recruitment open, the compact panel beside **Recruitment
  Criteria** (yours, as the party's leader or alone) offers **Set the seats up for a saved party**. Pick one, untick
  who isn't coming (**Open to anyone** or **Kept for a guest**, as above, for their seat), and it lists the seats of an 8-seat duty: your party where the game seats it, a seat omitted for
  each member coming and each guest (placed as above, from the positions your party's current jobs leave), and every other position
  open for its jobs. **Write the seats** writes them into the window, as Apply to Party Finder does; nothing is
  posted, so check the window and press **Recruit Members** yourself. Then **Open from my listing** asks about the
  omitted seats: hold them for the same saved party there.
- **Holding slots** for someone who isn't on pfsear.ch, as the website's "Hold it for someone" does: in the slots
  tables, in the main window and the compact panel, an open slot's last button holds it, for the jobs picked by their icons (some of the slot's) and, if given,
  a name and home world (`POST /api/plugin/recruitment/slots/{position}/occupy`, body `{jobs, name, world}`). A slot
  held for someone has two: one to change who it's held for, in the same popup filled in with their jobs, name and
  world (`…/held`, same body; without a name and world it's held for whoever plays the jobs), and one to open it
  again (`…/vacate`, no body), which offers holding it for someone else too. Each answers with the recruitment, 204 when none is open, 409 when the slot is taken
  (or, for held and vacate, not held), 422 for jobs the slot doesn't take; a 404 says the pfsear.ch doesn't have them
  yet. Someone a sync found in the party stays so while their name and world don't change.
- **Holding a slot for a friend**: that popup, for an open slot and a held one alike, lists your friends to click,
  searched by name, world or group: your saved parties' members first (those who play the slot's jobs on top), then your friend
  list on pfsear.ch, then those who have another slot of the recruitment, who can't be picked. The last row adds the
  friends who are only on the game's friend list, or opens it while the game hasn't loaded it. For anyone else, type
  their name, with `@World` if you know it, and click **Hold it for "…"**. Under the list is who it would be held for,
  with a × to hold it for whoever plays the jobs. A pick clicks on the jobs they play in your saved parties among the
  slot's, or on all of the slot's when theirs aren't known, unless you clicked jobs yourself. Opening the popup loads your lists (at most once a minute) and your saved
  parties from pfsear.ch; nothing about your friends is sent until you press **Hold it** or **Save**, and then only that
  name and world.
- **Duty**: pfsear.ch keys duties by `ContentFinderCondition` row id, the Party Finder's own duty id, so the listing's
  duty id is sent as it is when its duty type says it's a duty (field operations like Eureka, Bozja, Delubrum Reginae
  and the Occult Crescent included). Roulettes and the categories that number their own content (deep dungeons,
  FATEs, treasure maps, ...) are sent without a duty. The duty's name, for the title, comes from the game's own
  sheets. Each source carries a duty and a comment: the criteria and your own listing in `StoredRecruitmentInfo`;
  a received listing as its duty, duty type and description; a listing's details as a duty id and category, from
  which the duty type is inferred.
- **Title** from the duty's name (or the comment's first line), **notes** from the comment, the **start**, and optionally **how long** you plan to play, from 1 h to 6 h to click. It only informs: it
  never changes when the recruitment closes. You can edit all of them in the preview.
- **Start**: **Now** or **Not before** a time, for a party that's up in the game, or **Later**, which plans the
  recruitment for a time (all in your local time). A planned one isn't tied to the listing it was drafted from. To plan
  one for another duty, or without a listing, use [**Plan for later**](#planning-one-for-later).
- **One for later isn't about the party you have now**: with **Later** picked, only you are in it (you lead it, as a member
  too), and its other seats are the standard setup's, whatever the listing has open or who's in the party. Each is open to
  anyone until you hold it: for a saved party under **Hold for**, or one at a time with **Pick who…**. **Open to anyone**
  in that popup lets go of it. For any other party size, the seats are the listing's.
- **Ask the party first**, for one for later with a seat held for someone: pfsear.ch asks each whether they can make it, and
  only they see it listed until you open it to everyone. Anyone with its link can see it meanwhile. It needs API version 3
  of pfsear.ch; with an older one the box is off and says so.
- **You**: your logged-in character, matched by name and home world against your claimed pfsear.ch characters. If it
  isn't claimed, the preview says so and links to pfsear.ch instead of sending.

- **The listing**: the draft names whose listing it fills (the party's leader in the game) and, when the game gives
  it, the listing's own id, read from the list or the listing's details once you've had either open; Recruitment
  Criteria have none. Syncs send the id too, so pfsear.ch keeps up with the listing the party is in. When the party
  leader ends their listing and posts it again, their plugin records the new id on the open recruitment the next time
  they see the listing in the list or open its details (`POST /api/plugin/recruitment/listing`, body `{listingId, listingOwner}`).

**Already on pfsear.ch**: as the preview opens, it asks pfsear.ch which open recruitments fill that listing
(`GET /api/plugin/recruitments/by-listing?name=&world=&listingId=`): those with the listing's id ("this listing"),
or by the same party leader ("same party leader", most likely the same listing posted again), oldest first. It
doesn't stop you opening another. With none it says so above the form, with **Check again**. With some, each shows
its title, leaders, how many slots are taken, when it opened, its start and how long it goes on (if set), and a link to its page; the form folds away under
**Open another recruitment for this listing**. **Join as co-leader** (`POST /api/plugin/recruitments/{id}/co-leaders/me`)
makes you a co-leader of one, and the plugin follows it straight away. pfsear.ch only lets you when it sees you in that
party: registered and accepted in it, or the listing's leader or one of the members a sync recorded, by name and home
world. Otherwise, or when you lead another recruitment that's on now or its leaders blocked you, the card says why instead of
offering the button. A recruitment you can't see is mentioned without its details.

The preview's **Open recruitment** button is the only thing that opens one (`POST /api/plugin/recruitments`). On success
the preview closes and the main window shows the new recruitment, with its link to copy; joining one as a co-leader does
the same. The plugin follows it straight away and records your listing as already matching it. If you already
have one on now (`409`) it says so and shows that one; if pfsear.ch refuses the body (`422`) it lists why.

### Planning one for later

**Plan for later**, under **Your recruitments**, in the main window with none open and in the compact panel, plans a
recruitment for any duty without a Party Finder listing. Your party, its listing and a recruitment that's on now stay as
they are.

- **Duty**: pick it from the game's own list, high-end duties first, then the newest. Search by words of its name ("m4
  savage") or its initials ("DMU"); Up and Down move, Enter picks. Or leave it for no duty in particular, and give the
  recruitment a title.
- **Title**: the duty's name, until you change it.
- **Leader**: you, on your current job, or on the one you pick next to your name.
- **Slots**: the duty's party, with you in the seat your job takes. A full party has the standard setup, a light party
  a tank, a healer and two DPS, an alliance raid one tank, two healers and five DPS, and where the game names no roles
  (deep dungeons, field operations), each seat takes any job. Another duty keeps what you filled in, and who seats are held
  for where it has the same seats.

The rest is as above for one drafted from your listing with **Later** picked. Once the party is up in the game, start it
with **Start with this party**.

### Updating pfsear.ch from the game (sync)

The other direction: when the game is right and pfsear.ch is behind (people joined through the listing without
registering, you changed the listing's seats by hand, someone left), **Update pfsear.ch from the game** in the
Recruitment section, or `/pfsearch sync` in chat, makes pfsear.ch match the game. For example: your party has only a
WHM/AST seat open in game but the recruitment shows 7 open slots; after a sync it shows the people in, that one open
slot, and any reserved ones.

- It runs when you press it, or by itself when someone joins or leaves (see below), and only while you're the party leader with your listing up (the button's tooltip, or the chat
  line, says why not otherwise), or once the party fills the recruitment (see below).
- When the party fills every slot that isn't reserved (or all 8 seats), the game closes the listing and won't let you
  post one again, not even a private one. The sync then uses the party alone: everyone as an occupant on the job
  pfsear.ch has them on (or, for someone it doesn't have yet, the one they're on now), the party leader first, the rest in party order. There's no open seat to lose. This works for a
  member syncing too, ahead of a listing their client received before the party filled up.
- It reads, locally, the listing's seats and the party, and sends them in game order: each seated member as an
  occupant (name, home world, and the job their seat records, falling back to their current job as for a draft), each
  open seat with its jobs (mapped like a draft's slots; a seat with no pfsear.ch job, or a member whose job pfsear.ch
  can't take, stops it with a message), omitted seats left out. When the seats and the slots pfsear.ch keeps reserved
  would come to more than 8, an open seat that takes a reserved member's job is taken to be theirs (left open in a
  private listing for them to join through) and left out too.
- pfsear.ch then matches each member to their accepted registration, accepts a pending one if they're in, or records
  them as an occupant; keeps or makes the open slots; keeps the slots reserved for accepted members who aren't in the
  party; and drops the rest. Pending registrations on a dropped slot wait without a slot.
- **It asks first when that takes open slots away**: a slot nobody joined that would be removed, or take other jobs, is
  listed with who asked for it, with **Apply to Party Finder instead** for when the listing is the one to change.
  `/pfsearch sync` opens the main window with the same question.
- **A private listing** is sent the same way: its open seats are open slots. Private only decides who can join in game;
  people you play with can still ask for a slot on pfsear.ch. Hold a slot yourself when it's for someone.
- On success the plugin follows the result straight away and records your listing as matching it, so no Party Finder
  changes are pending. If none is open (`204`), there's a concurrent change (`409`, fetched again), or pfsear.ch refuses
  the body (`422`), it says so.
- Between syncs, an occupant who has left the party leaves a stale slot: the plugin treats it as open with that slot's
  jobs and suggests a sync.

#### Whether your listing is up

While you're on the character whose listing the recruitment has, and lead the party, each check of it tells pfsear.ch how
the listing is doing (`GET /api/plugin/recruitment?recruitment=<id>&listing=…`), read locally from your online status:

- `up`: at once, and at least every 5 minutes while it is. Without it, or xivpf.com seeing the listing, pfsear.ch warns
  after 15 minutes that the party may not be up any more.
- `down`: once it's been down for 2 minutes, as you may be posting it again. pfsear.ch then warns right away.
- `filled`: when it's down because everyone is in the party. Someone who just joined is recorded first (below). Once
  someone leaves without the listing going up again, it's `down` after the same 2 minutes.

With **Auto-refresh** off, this only goes with the checks you make yourself, so the warning can show while your listing is
up. Nothing is said between areas, or about a co-leader's or another character's listing.

#### When someone joins or leaves

With **Update pfsear.ch automatically** on, the same update runs by itself. Nobody checks what it sends, so it only runs
when who's in the party is all that changed. Until then, what it waits for shows under **pfsear.ch is behind the game**:

- You're the party leader with your listing up; or the party fills the recruitment, and someone in it besides you is on
  it. In a full party the leader's plugin goes first (after 5 s), a co-leader's after 8 s, if pfsear.ch is still behind.
- Your listing matches the recruitment apart from who joined or left, and no open slot would go or take other jobs.
- Whoever joined isn't likely to be someone a slot is held for: that's asked first, as ever.
- With **Auto-refresh** off, it checks pfsear.ch once when someone joins or leaves, so as not to go by an old answer.

The Party Finder doesn't have to be open. The game only updates your listing's seats when you open it, so until then the
plugin seats whoever joined by itself, as it does for a member (see below): in an open seat for the job they're on, when
that can leave just one set of seats open. Otherwise it updates once you open the Party Finder.
When it hasn't run 30 s later, "pfsear.ch is out of date" tells you, as it does with the setting off. Whoever was in the party
when the recruitment opened, or when the plugin loaded, didn't join, unless you tick the setting after that. Like any update, it accepts the pending registration of someone who's in.

When someone leaves:

- It waits until you open the Party Finder. Until then the game still has them in their seat, and doesn't say which jobs
  it's open for. The slot then takes the jobs the seat does, which may be more than the one they played.
- The slot of an accepted member, or of someone it's held for, stays theirs. Your listing has their seat open, so the
  update runs once you've pressed **Apply to Party Finder**, or press **Update pfsear.ch** yourself.
- When the party was full, the game had closed your listing. The update runs if you post it again within 10 minutes.
- Only the party leader's plugin does it. Leaving someone else's party changes nothing.

Someone switching jobs isn't a change to the party: that's still asked about, from the job's icon next to their name.

#### Syncing as a party member (not the party leader)

A co-leader who sits in the party while someone else leads it in game (and owns the listing) can sync too, from what
**their own client** has seen of the party's listing. Two sources, used in this order:

1. **The party's Recruitment Criteria.** Open the Party Finder and press its **Recruitment Criteria** button (as a
   member it shows your party's criteria). The plugin reads them (`StoredRecruitmentInfo`, locally) while the window is
   open, and keeps what they were when it last opened, refreshed or closed. It only uses them when they're your party's
   (seat 1 is the party leader's content id), consistent (everyone in the party sits in exactly one seat, nobody else
   does) and fresh (the window is open, or was within 5 minutes). Seats are matched to party members by content id,
   exactly. If they're out of date (say, two people joined since), it names who isn't seated and tells you to reopen
   Recruitment Criteria, or falls back to the listing below.

   The game doesn't send a member the listing again when someone joins, so for both sources the plugin seats whoever
   joined since by itself, in an open seat for the job they're on. It does so only when that can leave just one set of
   seats open: a Dragoon joining with two identical melee seats open, but not with a melee seat and an any-DPS seat.
   Otherwise, or when someone left, it's out of date as above, and **Open Recruitment Criteria** shows even while the
   listing's details are open.
2. **The party leader's listing as received** in the Party Finder: on a page of the list, or in the listing's details
   (opening your party's listing). The details also say who sits in each seat (content ids), and then members are
   placed by that, exactly, instead of by job:

- Find your party's listing in the Party Finder (the page that shows it is enough). The plugin keeps the most
  recent listing whose recruiter is your current party leader, as Dalamud's `IPartyFinderGui.ReceiveListing` hands it
  over. It never refreshes or requests anything itself: only what arrives because you opened or browsed the window.
- The Recruitment section shows how long ago the party's listing was seen. Older than 5 minutes, or never seen, and
  the button (and `/pfsearch sync`) tells you to open the Party Finder and find it again; stale data isn't sent.
- The listing says which job sits in each filled seat but not who, so filled seats are matched to party members by
  the job they're on now: the party leader to seat 1, everyone else in seat order (in party order among members on
  the same job). If the listing and the party don't line up (a different number of people, or a seat's job nobody is
  on now, as when someone switched job after joining), it refuses rather than guess, naming the seat and its job and
  pointing at Recruitment Criteria or the listing's details, which place people by who they are. Open seats and the
  other checks are as for the leader's sync.
- The button's tooltip and the line beside it say which source it will use and how old it is: your own listing
  (party leader with the listing up), the Recruitment Criteria, or the party leader's listing as received. Applying
  to the listing stays with the party leader.
- Your own listing data is only used when you're the party leader and sit in its seat 1, with everyone in the party
  seated in it: an old listing of yours (from before someone else led) is refused rather than read as the party's.

### Listings recruiting on pfsear.ch

While you browse the game's Party Finder, a round badge on the window's left edge marks each listing with an open
recruitment you can see on pfsear.ch: green with spots open, grey once it's full. Hover it for the title and the open
spots. It takes no clicks. Turn it off in the settings, **In game**, **Party Finder: listings recruiting on pfsear.ch** (on by default).

- It only uses the listings the game receives because you opened, paged or refreshed the list. It never requests or
  refreshes any, and doesn't touch the game's window.
- Each listing's id, recruiter and home world go to pfsear.ch
  (`POST /api/plugin/recruitments/by-listings`, body `{listings: ["<id>:<name>@<world>"]}`), only with the setting
  on: once no more came in for half a second, up to 50 per request, one request at a time. An answer is used for 2
  minutes, and after that the listing is asked about again when the game receives it again, or every 10 minutes while
  it stays on screen. Without a token only public recruitments are marked; with one, also the private ones you're shown
  or in the party of. Your party's own listing is asked about again as soon as its recruitment opens or closes. After an
  error it waits a minute (10 when pfsear.ch refused it), and Settings says why.
- A row is marked only when its place in the game's list and the recruiter's name on it (in full or as initials)
  agree, so another plugin changing the list leaves rows unmarked rather than marked wrongly. The game keeps the ids
  of the first 50 rows where the plugin can read them: rows past that aren't marked.

### How pfsear.ch slots map to in-game seats

A pfsear.ch `position` identifies and orders a slot; it isn't the in-game seat number, because the game decides who
sits where: the party leader is always seat 1, current party members are seated next (each seat locked to that member's job), and omitted seats
are always moved to the end. So the plugin leaves occupied seats alone, puts the open slots into the free seats in
pfsear.ch order, and omits every remaining seat (reserved slots, and seats the composition doesn't use).

## Troubleshooting

- `/xllog` shows every apply step (`[Apply] ...`) and debug line (`[PF debug] ...`).
- "pfsear.ch doesn't accept the plugin's token any more": it was revoked. Press **Connect to pfsear.ch** again.
- "Your browser didn't answer within 5 minutes", though you pressed **Allow**: something keeps the browser from reaching
  `127.0.0.1`, such as a browser that runs in a sandbox or on another computer. Connect with a token instead (see
  [Setup](#setup)).
- "Not allowed …": a `403`. The token's owner doesn't lead or co-lead the recruitment.
