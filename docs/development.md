# Developing the plugin

Before a release, go through the [in-game checklist](in-game-checklist.md).

## Policy note (read this before changing anything)

Dalamud's plugin rules forbid interacting with the game server automatically ("polling data or making requests
without direct interaction from the user") and submitting things "that would not be possible by normal means". A
version of this plugin that re-posted your listing by itself whenever pfsear.ch changed would break both. So the
design is:

- **Checking pfsear.ch only ever talks to pfsear.ch**, over HTTP, and only runs in the background if you turned that on,
  in Settings or when opening a recruitment.
  It never touches the game. Neither does closing the recruitment once the party is full, or updating it
  when someone joins or leaves: the party is read locally, and the rest are pfsear.ch calls too.
- **Every game-affecting action happens only because you pressed a button**: "Apply to Party Finder" drives the game's
  own Party Finder windows the way you would by hand (open your listing, Edit, set the slots, Recruit Members), and
  "Open Recruitment Criteria" opens the Party Finder and presses its Recruit Members button (opening, nothing more).
  Notifications tell you a change is *needed*; they never make it.
- **It only writes what the game's own Recruitment Criteria window can produce**: per-slot job selections and omitted
  slots. The plugin refuses to write any slot mask with bits the window can't set.

Even so, a plugin that clicks through game windows on your behalf is a judgement call for the Dalamud plugin
reviewers. Distribute it through a **custom plugin repository** unless the official repository accepts it.

## Building

Requirements:

- .NET SDK 10 (`dotnet --version`).
- Dalamud's dev files. The `Dalamud.NET.Sdk` finds them on its own: `~/.xlcore/dalamud/Hooks/dev` on Linux
  (XIVLauncher.Core; launch the game once so it downloads Dalamud), `%AppData%\XIVLauncher\addon\Hooks\dev` on Windows.
  Set `DALAMUD_HOME` to use another folder. This repository targets **Dalamud API 15** (`Dalamud.NET.Sdk/15.0.0`).

```sh
dotnet build PfSearch.slnx              # Debug: PfSearch/bin/x64/Debug/PfSearchCompanion.dll
dotnet build PfSearch.slnx -c Release   # Release: also PfSearch/bin/x64/Release/PfSearchCompanion/latest.zip
dotnet test PfSearch.slnx               # unit tests (no game needed)
```

Projects:

| Project | What |
|---|---|
| `PfSearch` | The plugin (`PfSearchCompanion.dll`): window, party reading, Party Finder applier, debug logger. |
| `PfSearch.Core` | No Dalamud dependency: API client, recruitment poll loop and live updates, job code ↔ slot mask mapping, reconciler, diff, seat planner, drafting a recruitment from the listing. |
| `PfSearch.Core.Tests` | xUnit tests for `PfSearch.Core`. |

Its InternalName is `PfSearchCompanion`, not `PfSearch` as in 0.2.0: Dalamud's own repository has a `PFSearch`, and
Dalamud leaves a plugin with the same name, in any case, out of every other repository.

## Loading it as a dev plugin (XIVLauncher.Core on Linux)

1. Build (Debug is fine).
2. In game: `/xlsettings` → **Experimental** → **Dev Plugin Locations**, add the full path to the built
   `PfSearchCompanion.dll`. Dalamud runs under Wine there, so use the Wine path to your Linux file system, e.g.
   `Z:\home\<you>\PhpstormProjects\pfsearch-dalamud\PfSearch\bin\x64\Debug\PfSearchCompanion.dll`. Save.
3. `/xlplugins` → **Dev Tools** → **Installed Dev Plugins**, enable **pfsear.ch**. Rebuild and use the reload button
   to pick up changes.

With pfsear.ch also installed from a pfsear.ch server's repository, keep only one of the two enabled: disable the
installed one under **Installed Plugins** before enabling the dev build, and the other way round to go back. Both
would register the same commands and windows.

## Releasing

Players install the plugin from a pfsear.ch server's custom plugin repository, at `/plugin/repository/pluginmaster.json`
on that server. Its `/plugin/downloads` page shows the full address to anyone signed in. Added under `/xlsettings` →
Experimental → Custom Plugin Repositories, it lets Dalamud install pfsear.ch from `/xlplugins` and keep it up to date.

To put a version there, make a **draft** GitHub release from `main` with a new tag, `v0.2.0`, and notes (members see
them on the downloads page and as Dalamud's changelog), then run the **Release** workflow with that tag, on GitHub or
from a terminal:

```bash
gh release create v0.2.0 --draft --target main --title 0.2.0 --notes-file notes.txt
gh workflow run release.yml -f tag=v0.2.0
```

Don't publish the draft yourself: the workflow does it once the zip is attached, as nothing can be attached to a
published release with GitHub's immutable releases turned on. If the build fails, the draft stays a draft, so fix it and
run the workflow again.

The version comes from the tag, so there's nothing to change in the project first: `<Version>` in
`PfSearch/PfSearch.csproj` is only for dev builds.

The workflow builds and tests the plugin, attaches `PfSearchCompanion-0.2.0.zip` to the release, publishes it, and
uploads it, with its `PfSearchCompanion.json` and the release's notes, to each pfsear.ch server set up for it: the
`production` and `test` environments, each with a `TENEBRIS_URL` variable and a `TENEBRIS_RELEASE_TOKEN` secret
(tenebris-server's `docs/plugin-releases.md` says how to make the token). A server that isn't set up is skipped with a
warning.

Run the workflow again with a published release's tag to upload it again, after editing its notes or setting up a
server, say. It takes the zip attached to the release then: a server refuses another build of a version it has, and only
updates the notes for the same one.

### Publishing from your machine

`scripts/publish.sh` builds the plugin and publishes it to one pfsear.ch server, with that server's release token in
`TENEBRIS_RELEASE_TOKEN` (it needs `dotnet`, `curl`, `jq` and `unzip`):

```bash
TENEBRIS_RELEASE_TOKEN=… scripts/publish.sh https://test.pfsear.ch
```

By default that's a testing build: numbered after the server's latest release (`0.1.0.1`, `0.1.0.2`…), with the commit
as its notes, or `--notes`. Dalamud offers it only to those who turned testing builds on for pfsear.ch (in
`/xlsettings` → Experimental, **Get plugin testing builds**, then right-click pfsear.ch in `/xlplugins` → **Receive
plugin testing versions**), and moves them on to the next release when it comes. With `--release 0.2.0` it publishes
that version as a release for everyone instead, as a GitHub release would, but with no GitHub release behind it.

It builds into a temporary folder, so the `bin/` folders a dev plugin loads from stay as they are.
