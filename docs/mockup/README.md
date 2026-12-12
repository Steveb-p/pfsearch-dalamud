# UI mockup

Screenshots of the plugin's windows drawn outside the game:

- `recruitment.png`: the main window's Recruitment tab, with the slots, their positions, and pending registrations.
- `hold.png`: holding an open slot for someone from the slots table.
- `change-held.png`: changing who a held slot is held for (their name, world and jobs) from the slots table.
- `party-finder.png`: the Party Finder tab, comparing the listing and tenebris with the party.
- `compact.png`: the compact panel beside the listing's details, with an open slot's hold button hovered.
- `none.png`: the main window with no recruitment open.
- `open-ask.png`: opening a recruitment from a listing that leaves standard seats out, before answering whether to
  hold them.
- `open-hold.png`: the same, holding them, with the answer's tooltip.
- `open-found.png`: a member of the party opening one for its leader's listing, which already recruits on tenebris:
  one recruitment to join as a co-leader (its button hovered), an older one for the leader's previous listing that
  tenebris doesn't see you in the party of, and the form folded away.
- `private-sync.png`: the Party Finder tab while the listing is private and tenebris still has its seats open.

The job and role icons and the job names come from the game data, and each slot shows its icons the way the plugin
does (`JobIconSet`). The windows follow Dalamud's default style as it looks in game, with the plugin's own colours (`UiKit`), and the
text is the plugin's. The recruitment, its members and their names are made up, and the listing's details window
beside the compact panel is only an approximation of the game's.

Regenerate them with the game installed (XIVLauncher.Core's default path shown):

```bash
dotnet run -c Release --project docs/mockup/tool -- ~/.xlcore/ffxiv/game/sqpack docs/mockup
for s in recruitment hold change-held party-finder open-ask private-sync; do google-chrome --headless=new --hide-scrollbars --virtual-time-budget=4000 --window-size=760,800 --screenshot=$PWD/docs/mockup/$s.png "file://$PWD/docs/mockup/mockup.html?shot=$s"; done
google-chrome --headless=new --hide-scrollbars --virtual-time-budget=4000 --window-size=760,460 --screenshot=$PWD/docs/mockup/none.png "file://$PWD/docs/mockup/mockup.html?shot=none"
google-chrome --headless=new --hide-scrollbars --virtual-time-budget=5000 --window-size=1060,820 --screenshot=$PWD/docs/mockup/open-hold.png "file://$PWD/docs/mockup/mockup.html?shot=open-hold"
google-chrome --headless=new --hide-scrollbars --virtual-time-budget=5000 --window-size=1060,520 --screenshot=$PWD/docs/mockup/open-found.png "file://$PWD/docs/mockup/mockup.html?shot=open-found"
google-chrome --headless=new --hide-scrollbars --virtual-time-budget=5000 --window-size=1340,660 --screenshot=$PWD/docs/mockup/compact.png "file://$PWD/docs/mockup/mockup.html?shot=compact"
```

`icons/` and `data.js` are extracted from the game, so they're git-ignored; the screenshots contain game icons too.
When a window changes, change `mockup.html` with it and regenerate the screenshots.
