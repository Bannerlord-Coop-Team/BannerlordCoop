# Server data locations

This page lists where the co-op server looks for `mod-config.json`, the session `.json` next to each save and the player blacklist and whitelist, and which environment variables change those places. It describes the code on the `development` branch. Older builds differ; the log lines below show what yours does.

Only the server reads these files. Players who join get the server's mod options and do not need to set anything. A host who plays from the game normally sets none of the variables. The dedicated server's own files (`server-config.json`, its logs and the `--data-dir` option) are described in its `release-info.txt`.

## mod-config.json

The server uses the first folder that applies:

1. The folder named by `COOP_DATA_DIR`.
2. The folder named by `BANNERLORD_USER_DIR`. The file sits directly in it, with no `CoopData` subfolder.
3. The `CoopData` folder in the game's user folder, `Documents\Mount and Blade II Bannerlord\CoopData` on Windows. A dedicated server on the same account shares this file.

If the file is missing, the server creates it from the `mod-config.default.json` that ships with the mod. The file is read once per session, so edits apply to the next session. When it loads, the server adds any setting that is new in the shipped template, so a deleted setting comes back with its default value. A setting you comment out with `//` stays out of the file. Values you set are kept.

An older `mod-config.json` directly in `Documents\Mount and Blade II Bannerlord` is not read.

The log shows the file in use: `mod-config.json loaded (<path>)`, after `created <path> from <template>` when the server had to create it. On a dedicated server, check this line to see which file your build reads.

## Saves and session files

`<save>.sav` holds the world. `<save>.json`, with the same name, holds each player's character and co-op progress. The server writes the `.json`:

- to the `Game Saves` folder inside the folder named by `BANNERLORD_USER_DIR`, when that variable is set;
- otherwise to the folder that holds the `.sav` files. When you host from the game, that is `Documents\Mount and Blade II Bannerlord\Game Saves` (under `OneDrive\Documents` when OneDrive backs up your Documents folder).

`COOP_DATA_DIR` does not change this folder. A dedicated server keeps its saves and their `.json` files in `Game Saves` inside its data directory.

On a PC that hosts from the game, `BANNERLORD_USER_DIR` moves the `.json` away from its `.sav`. The server then looks for each save's `.json` in the new folder, so returning players go to character creation, and bug reports leave out the session file. Set it only on a headless host whose saves are already in that folder.

Each time a player joins, the server also writes `TransferSave.json` next to the session files. A bug report writes a `coop_bug_report.sav` and `coop_bug_report.json` pair the same way as a save.

When the `.json` is missing, the log shows `Co-op session JSON was not found at <path>`. No line names the file when it is found, or when it exists but cannot be read.

## player-blacklist.json and player-whitelist.json

Both files sit in the same folder as `mod-config.json`, the first that applies in the list above. When none applies, the server uses `..\..\..\server-data`, relative to the folder that holds the server program.

The server creates a file the first time a `coop.access` command changes it, and needs write access to the folder. When the server reads a list file, the log shows `Player access list loaded from <path> (<n> id(s))`. A missing whitelist is an empty list and logs no such line. So is a missing blacklist when there is no old `steam-bans.json` either. Otherwise the server reads that file in its place, as below, and logs that file's path when the read works, or the can't be read line below when it doesn't. A file that can't be read logs `Player access list could not be read from <path>; keeping the previous list` when it first fails, and again for a failure after a read worked or with a new path or cause. The same read failure repeated logs only at Debug level. An add or remove refused because the file can't be read still logs an error each time.

While `player-blacklist.json` is missing, the server reads the old `steam-bans.json` as the blacklist, from the first that applies:

1. The file named by `COOP_STEAM_BAN_FILE`. This is the file itself, not its folder.
2. `steam-bans.json` in the folder named by `COOP_DATA_DIR`.
3. `..\..\..\server-data\steam-bans.json`, relative to the folder that holds the server program.

See [Player blacklist and whitelist](PlayerAccessLists.md) for the file format, the console commands and how `steam-bans.json` is carried over.

## Setting the variables

- Enter the path only, with no quotes and no spaces or line breaks before or after it. The server does not remove quotes, and a quoted path does not work.
- Use absolute paths. A relative path is resolved against the server's working directory.
- An empty variable counts as unset. Leave a variable unset rather than setting it to spaces.
- On Windows, set them as User variables of the account that runs the server, or as System variables. On Linux the names are case-sensitive.
- The server uses the values it was started with. Restart it after a change. When you host from the game, fully exit the game and Steam, then start them again.
- Setting, changing or removing a variable does not move your files. Copy what the variable moves to the new folder first: `mod-config.json`, `player-blacklist.json` and `player-whitelist.json` for either folder variable, `steam-bans.json` for `COOP_DATA_DIR` while `player-blacklist.json` doesn't exist yet, and each save's `.json` for `BANNERLORD_USER_DIR`. Otherwise the server starts on template settings, the lists are empty, nobody is banned, or returning players go to character creation.
- The server creates the folders for `mod-config.json`, the player lists and the session `.json` when they are missing, and needs write access to them.
- In a container, point the variables at a mounted volume. Files in the container's own filesystem are lost when it is recreated.
