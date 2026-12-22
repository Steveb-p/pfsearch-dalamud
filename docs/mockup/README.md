# UI mockup

Screenshots of the plugin's windows drawn outside the game:

- `recruitment.png`: the main window's Recruitment tab, with the slots, their positions, and pending registrations.
- `quick-hold.png`: the same tab with a slot held by job alone, and the saved parties' members to hold it and the open
  slots for in one click (one's tooltip shown).
- `hold.png`: holding an open slot from the slots table, for a friend picked from the list, the saved parties' members
  first, which filled in their name, world and the jobs they play in those (the tooltip says which).
- `hold-empty.png`: the same with no friends to pick from yet.
- `change-held.png`: changing who a slot is held for from the slots table: a name without a world, with the friends
  searched.
- `party-finder.png`: the Party Finder tab, comparing the listing and pfsear.ch with the party.
- `compact.png`: the compact panel beside the listing's details, with an open slot's hold button hovered.
- `compact-hold.png`: holding an open slot for a friend from there.
- `pf-list.png`: the game's Party Finder list with the listings recruiting on pfsear.ch marked, one with spots open
  (hovered, its tooltip listing them) and one full.
- `settings.png`: the main window's Settings tab.
- `none.png`: the main window with no recruitment open.
- `open-ask.png`: opening a recruitment from a listing that leaves standard seats out, before answering whether to
  hold them.
- `open-hold.png`: the same, holding them, with the answer's tooltip.
- `open-party.png`: the same, holding them for a saved party picked from pfsear.ch: three of its members coming, each
  held their seat by name with the jobs of theirs it takes, and one not (a guest takes his seat), his tooltip shown.
- `open-found.png`: a member of the party opening one for its leader's listing, which already recruits on pfsear.ch:
  one recruitment to join as a co-leader (its button hovered), an older one for the leader's previous listing that
  pfsear.ch doesn't see you in the party of, and the form folded away.
- `criteria-party.png`: the compact panel beside Recruitment Criteria with no recruitment open, setting the seats up
  for a saved party: a seat omitted for each member coming, the rest open, with the write button's tooltip.
- `parties-members.png`: the Saved parties window, changing a member of a party: their jobs in the order they'd
  rather play them, and their position.
- `parties-sharing.png`: the same window's "Who has it" tab, with a co-owner and a member, a new invite link shown
  once, the form to make another (its button's tooltip shown), and the links still waiting.
- `friends.png`: the import window's Friend list tab, picking friends from the game to add to the friend list on
  pfsear.ch, with those on it, on the blacklist (the tooltip of its × shown) or the player's own marked.
- `friends-importing.png`: the same while pfsear.ch looks them up.
- `friends-done.png`: the same once it's done, with one the Lodestone doesn't have.
- `friends-empty.png`: the same before the game has loaded the friend list.
- `blacklist.png`, `blacklist-empty.png`: its Blacklist tab, and that before the game's Blacklist window was open.
- `friend-list.png`: the game's Friend List, approximated, with the badges on those on the friend list on pfsear.ch.
- `private-sync.png`: the Party Finder tab while the listing is private and pfsear.ch still has its seats open.

The job and role icons and the job names come from the game data, and each slot shows its icons the way the plugin
does (`JobIconSet`). The windows follow Dalamud's default style as it looks in game, with the plugin's own colours (`UiKit`), and the
text is the plugin's. The recruitment, the saved parties, their members and names are made up, the Recruitment Criteria window is a bare stand-in, and the listing's details window
beside the compact panel and the Party Finder's list are only approximations of the game's.

Regenerate them with the game installed (XIVLauncher.Core's default path shown):

```bash
dotnet run -c Release --project docs/mockup/tool -- ~/.xlcore/ffxiv/game/sqpack docs/mockup
for s in recruitment quick-hold party-finder settings open-ask private-sync; do google-chrome --headless=new --hide-scrollbars --virtual-time-budget=4000 --window-size=760,800 --screenshot=$PWD/docs/mockup/$s.png "file://$PWD/docs/mockup/mockup.html?shot=$s"; done
for s in hold hold-empty change-held; do google-chrome --headless=new --hide-scrollbars --virtual-time-budget=5000 --window-size=760,960 --screenshot=$PWD/docs/mockup/$s.png "file://$PWD/docs/mockup/mockup.html?shot=$s"; done
google-chrome --headless=new --hide-scrollbars --virtual-time-budget=5000 --window-size=1340,760 --screenshot=$PWD/docs/mockup/compact-hold.png "file://$PWD/docs/mockup/mockup.html?shot=compact-hold"
google-chrome --headless=new --hide-scrollbars --virtual-time-budget=5000 --window-size=720,520 --screenshot=$PWD/docs/mockup/pf-list.png "file://$PWD/docs/mockup/mockup.html?shot=pf-list"
google-chrome --headless=new --hide-scrollbars --virtual-time-budget=4000 --window-size=760,460 --screenshot=$PWD/docs/mockup/none.png "file://$PWD/docs/mockup/mockup.html?shot=none"
google-chrome --headless=new --hide-scrollbars --virtual-time-budget=5000 --window-size=1060,820 --screenshot=$PWD/docs/mockup/open-hold.png "file://$PWD/docs/mockup/mockup.html?shot=open-hold"
google-chrome --headless=new --hide-scrollbars --virtual-time-budget=5000 --window-size=1060,900 --screenshot=$PWD/docs/mockup/open-party.png "file://$PWD/docs/mockup/mockup.html?shot=open-party"
google-chrome --headless=new --hide-scrollbars --virtual-time-budget=5000 --window-size=1060,700 --screenshot=$PWD/docs/mockup/criteria-party.png "file://$PWD/docs/mockup/mockup.html?shot=criteria-party"
google-chrome --headless=new --hide-scrollbars --virtual-time-budget=5000 --window-size=1060,520 --screenshot=$PWD/docs/mockup/open-found.png "file://$PWD/docs/mockup/mockup.html?shot=open-found"
google-chrome --headless=new --hide-scrollbars --virtual-time-budget=5000 --window-size=1340,660 --screenshot=$PWD/docs/mockup/compact.png "file://$PWD/docs/mockup/mockup.html?shot=compact"
google-chrome --headless=new --hide-scrollbars --virtual-time-budget=5000 --window-size=880,860 --screenshot=$PWD/docs/mockup/parties-members.png "file://$PWD/docs/mockup/mockup.html?shot=parties-members"
google-chrome --headless=new --hide-scrollbars --virtual-time-budget=5000 --window-size=880,700 --screenshot=$PWD/docs/mockup/parties-sharing.png "file://$PWD/docs/mockup/mockup.html?shot=parties-sharing"
google-chrome --headless=new --hide-scrollbars --virtual-time-budget=5000 --window-size=760,630 --screenshot=$PWD/docs/mockup/friends.png "file://$PWD/docs/mockup/mockup.html?shot=friends"
google-chrome --headless=new --hide-scrollbars --virtual-time-budget=5000 --window-size=600,710 --screenshot=$PWD/docs/mockup/friends-importing.png "file://$PWD/docs/mockup/mockup.html?shot=friends-importing"
google-chrome --headless=new --hide-scrollbars --virtual-time-budget=5000 --window-size=600,690 --screenshot=$PWD/docs/mockup/friends-done.png "file://$PWD/docs/mockup/mockup.html?shot=friends-done"
google-chrome --headless=new --hide-scrollbars --virtual-time-budget=5000 --window-size=600,460 --screenshot=$PWD/docs/mockup/friends-empty.png "file://$PWD/docs/mockup/mockup.html?shot=friends-empty"
google-chrome --headless=new --hide-scrollbars --virtual-time-budget=5000 --window-size=600,460 --screenshot=$PWD/docs/mockup/blacklist.png "file://$PWD/docs/mockup/mockup.html?shot=blacklist"
google-chrome --headless=new --hide-scrollbars --virtual-time-budget=5000 --window-size=600,340 --screenshot=$PWD/docs/mockup/blacklist-empty.png "file://$PWD/docs/mockup/mockup.html?shot=blacklist-empty"
google-chrome --headless=new --hide-scrollbars --virtual-time-budget=5000 --window-size=520,440 --screenshot=$PWD/docs/mockup/friend-list.png "file://$PWD/docs/mockup/mockup.html?shot=friend-list"
```

`icons/` and `data.js` are extracted from the game, so they're git-ignored; the screenshots contain game icons too.
When a window changes, change `mockup.html` with it and regenerate the screenshots.
