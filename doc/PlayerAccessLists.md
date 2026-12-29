# Player blacklist and whitelist

Dedicated servers can refuse a player before their character is resolved or restored. The server reads two lists from the folder that holds `mod-config.json` (see [Server data locations](ServerDataLocations.md)):

- `player-blacklist.json`: these players can never join.
- `player-whitelist.json`: when `modOptions.whitelistEnabled` is `true` in `mod-config.json`, only these players can join. The blacklist still wins. Add yourself too, since you join as a player. Changing `whitelistEnabled` needs a server restart.

Both files use the same format. Each id is a controller id, which is the Steam64 id for a Steam player:

```json
{
  "controllerIds": [
    "76561198000000042"
  ],
  "entries": [
    {
      "controllerId": "76561198000000042",
      "heroName": "Example player",
      "reason": "Spamming chat"
    }
  ]
}
```

Only the ids in `controllerIds` are on the list, and each list file must have it. The `entries` array is optional and keeps display names for administration tools, so a name whose id isn't in `controllerIds` is ignored. On the blacklist an entry can also keep a `reason`, which a banned player sees under "You are banned from this server." when they are refused. Spaces around it are trimmed and a blank one is left out. Only its first 100 characters are sent, and many emoji count as two, so a cut that would leave half of one drops it. Braces show as parentheses. A `steamIds` list next to `controllerIds` is ignored too. Both must still be well formed: a `steamIds` that isn't a list of quoted ids, or a `heroName` or `reason` that isn't text or `null`, such as a number, stops the file from loading. A `heroName` and a `reason` can be left out.

A player who doesn't join through Steam can have the controller id `0`, and other such players may have it too. Putting `0` on the blacklist bans every player with that id, and putting it on the whitelist lets all of them past the whitelist, though the blacklist still applies to them.

## Console commands

Edit the lists from the server console. The list name is `blacklist` or `whitelist`.

- `coop.access.list <list>` shows each id on the list, with its reason if it has one.
- `coop.access.add <list> <controller_id> [reason]` adds an id. On the blacklist you can add a reason, which the player sees when they are refused or disconnected by the ban. A reason can't be given for the whitelist. If the id is already on the blacklist, its reason stays as it was. To change it, edit `player-blacklist.json` by hand as described below, or `steam-bans.json` while the server still reads that file instead. Change the `reason` in the id's last row in `entries`, which keeps its name and the ban. If the id has no row there, add one with its `controllerId` (its `steamId` in `steam-bans.json`) and a `reason`. Either way, don't remove the id from `controllerIds` or `steamIds`.
- `coop.access.remove <list> <controller_id>` removes an id.
- `coop.server.kick <controller_id> [reason]` disconnects every connected player with that id and shows them the reason if you give one. It changes neither list, so the usual join checks decide whether they can come back.

A reason can be at most 100 characters, and many emoji count as two, so the server never has to cut it. Put it in double quotes when it has spaces, such as `coop.access.add blacklist 76561198000000042 "Spamming chat"`. Inside the quotes, write a double quote as `\"` and a backslash as `\\`. A double quote without its backslash starts or ends the quotes and is left out of the reason, and a quote left open refuses the command. Spaces around the reason are trimmed. `coop.access.list` shows a line break in a reason as the text `\n`, `\r` or, for a Windows line break, `\r\n`.

When an add or remove changes a list, that player is disconnected if they are online and no longer allowed to play. A command that changes a list saves the file again with only `controllerIds` and the names and reasons of listed ids, so anything else, such as a `steamIds` list or a name for an id that isn't listed, is removed.

Each join checks the blacklist first and, if it lets the player in, the whitelist while it is on. A list is read again once its last modified time changed, its last read failed or, for the blacklist, `player-blacklist.json` was created or deleted, so you can also edit them by hand without a restart. `coop.access.add` and `coop.access.remove` read the file again first once their arguments are accepted. A hand edit does not disconnect anyone who is already online.

If an edit contains malformed JSON, a top-level key other than `controllerIds`, `entries` or `steamIds` (spelled exactly, capitals included), the ids aren't in a `controllerIds` list of quoted strings, an id is blank, or the file isn't saved as UTF-8 text, or as UTF-16 or UTF-32 text with a byte order mark, the server logs the error, keeps the last valid list and won't save over the file until you fix or delete it.

The server reads each list the first time a join or a `coop.access` command needs it after it starts. A list whose file was missing at that first read counts as read. For the blacklist that holds only if the old `steam-bans.json` was missing too or the server read it in its place. A broken file written there later is then such an edit too: the error is logged and the server keeps the last list it read or saved until you fix it. If it has read or saved nothing since that first read, that list is empty, or for the blacklist the bans in `steam-bans.json` if the server read that file. If the blacklist can't be read that first time, nobody can join until you fix it, because it could hold anyone. The same goes for the whitelist while it is on. A player refused because a list can't be read is told the server's player list can't be read, and the log names the file.

In `player-blacklist.json` and `player-whitelist.json`, a top-level key such as `controllerIds` written twice stops the file from loading. `steam-bans.json` instead reads every copy of `steamIds` and `entries` and combines them, and ignores its other top-level keys. The next change saves those bans once to `player-blacklist.json`, leaving `steam-bans.json` as it was. In every one of these files, a key repeated inside one entry, such as two `heroName`, stops the file from loading. So does a top-level key or a key of an entry that holds an escape such as `\ud800` that isn't a whole character.

## Moving from steam-bans.json

While `player-blacklist.json` does not exist, the server reads the old `steam-bans.json` as the blacklist, from the places listed in [Server data locations](ServerDataLocations.md). Its `steamIds` and the `steamId` of each row in its `entries` are the bans, as before. No other key, such as `controllerId`, adds a ban. A ban's name and reason come from the last row for its id. A valid `reason` there is shown to the banned player, and a missing or invalid `heroName` or `reason` leaves the ban without it, the other one kept. A row that isn't a quoted id, such as an id without quotes or an entry without a `steamId`, is skipped and logged, and the other bans still apply. The old ban list only took ids of 5 to 20 digits. That check is gone, so any other text in those places, such as a name typed in by mistake, now counts as a ban too. Only an id that is blank or still has a control character once trimmed, or holds an escape such as `\ud800` that isn't a whole character is still skipped. A file whose bytes aren't valid text doesn't load at all. Neither does a file with no `steamIds` or `entries` list, such as `{}`, though the old ban list read it as no bans. If the server starts with such a file, nobody can join until you add `"steamIds": []` or delete the file.

The first `coop.access.add` or `coop.access.remove` on the blacklist that changes it saves those bans into `player-blacklist.json`. A command that changes nothing, such as adding an id that is already banned, saves nothing. From then on `steam-bans.json` is not read while `player-blacklist.json` exists. If you delete `player-blacklist.json`, the server reads `steam-bans.json` again and its bans apply once that read works. If it can't read that file, it logs the error and keeps the last blacklist it read or saved, which is empty if that was a read that found neither file. If it has never read the blacklist, it refuses every join. The server leaves `steam-bans.json` as it was. Before you delete `steam-bans.json`, check that `player-blacklist.json` now exists and lists your bans.

Don't rename `steam-bans.json` to `player-blacklist.json`. `player-blacklist.json` is read only in the new format. A renamed file that doesn't fully match the new format, such as one without `controllerIds` or with an entry that has only a `steamId`, can't be read: the server keeps the last valid list, and if it starts with that file, nobody can join until you fix it. A renamed file that fully matches it loads, but only the ids in `controllerIds` are banned and its `steamIds` are ignored. Leave `steam-bans.json` where it is and let the first change move the bans.
