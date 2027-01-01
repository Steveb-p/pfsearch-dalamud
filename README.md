# pfsear.ch (Dalamud plugin)

A Dalamud plugin for party leaders who fill their **Party Finder** listing through [pfsear.ch](https://pfsear.ch).
Members register for a slot of your recruitment there, and the plugin keeps your listing in line with who has one.

<img src="docs/mockup/attention.png" width="560" alt="The plugin's main window: pending registrations, what differs from the listing, and the party's slots">

## What it does

- Opens a recruitment from the listing you have up, or plans one for any duty for later and asks your party first.
- Shows who registered, to accept or decline.
- Compares your listing with the recruitment, and changes it when you press **Apply to Party Finder**. Slots of members who
  haven't joined yet are left out of it, so nobody else takes them.
- Updates pfsear.ch when someone joins or leaves your party, unless you untick it.
- Calls accepted members in, with the password of your private listing.
- Holds slots for friends and saved parties.
- Marks listings recruiting on pfsear.ch in the game's Party Finder.

It changes your listing only when you press a button, never by itself.

## Install

1. Sign in on pfsear.ch and copy the plugin repository's address from [its downloads page](https://pfsear.ch/plugin/downloads).
2. In game, open `/xlsettings` → **Experimental**, and add it under **Custom Plugin Repositories**.
3. Install **pfsear.ch** from `/xlplugins`.
4. Type `/pfsearch settings`, press **Create one on pfsear.ch** to make a plugin token, and paste it under **Connection**.

Then type `/pfsearch` to open the main window. If you used the plugin while it was called Tenebris, remove that one: your
settings and token are taken over.

## What it sends

The plugin only talks to pfsear.ch. Besides what you do in it yourself, by default it sends:

- the listings you browse in the Party Finder (their id, and the recruiter's name and home world), to mark the ones
  recruiting on pfsear.ch;
- who's in your party (names, home worlds and jobs) and which seats are open, when someone joins or leaves
  while you have a recruitment open;
- whether your listing is up, when it checks the recruitment it belongs to, so pfsear.ch can warn others when it isn't.

You can turn the first two off in the settings. Your token is stored in plain text in the plugin's settings file, so
revoke it on pfsear.ch if that file leaks.

## More

- [Using the plugin](docs/guide.md): every feature in detail, and troubleshooting
- [Developing the plugin](docs/development.md): the rules it follows in the game, building and releasing
- [In-game checklist](docs/in-game-checklist.md): what to check in the game before a release

## License

pfsear.ch (Dalamud plugin) is licensed under the [GNU Affero General Public License, version 3](LICENSE).

The screenshots in `docs/mockup` show FINAL FANTASY XIV's icons, which belong to Square Enix and aren't covered by it.
