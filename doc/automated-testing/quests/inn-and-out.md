# Inn and Out

No flow below has been run live yet. Run them with a dedicated server and two clients. Automated E2E results are not live evidence.

Source: installed SandBox v1.5.7, `SandBox.dll` SHA-256 `194B44E6B427BF49D50FA4235434A221C8D7D0581300CF82D3166C791F582B9C`, and `TaleWorlds.CampaignSystem.dll` SHA-256 `D7E5C67A04EF83964C882FDA2A1F20F0E2AFAF2BFE31345ED31D1061C495D462`. Whole-type decompilations inspected: `RuralNotableInnAndOutIssueBehavior`, `IssueBase`, `QuestBase`, `QuestHelper`. Member names in this table refer to those types, except `BoardGameRewardHandler`, `ActiveIssueDismisser` and the proof strategy, which are the mod's own.

The framework owns acceptance races, owner resolution, branch dispatch and completion replay. Inn and Out adds the 1000 denar wager, the three endings with the Game Host and the raid, siege and war endings. The owner plays the board game on their own client, so the server takes that client's word for who won and checks the rest itself: the quest still runs, its owner is in the Game Host's town and has the gold to pay. Every reward and penalty is applied on the server inside the owner's `MainHeroSubstitutionScope`.

## Setup and observations

The giver is a headman or rural notable of a village bound to a town, with Mercy and Honor adding up to less than 0. The commands below use Polisia (`village_ES1_2`), bound to Danustica (`town_ES1`), whose culture plays Tablut. The hero id in them is an example; copy your own from the lookup.

1. Stand in Polisia on a client and run `coop.debug.settlements.list_notables`. Take the id of a notable whose occupation is `Headman` or `RuralNotable`.
2. On the server, read the giver's Mercy with `coop.debug.hero_developer.social_parameter Hero_CharacterObject_1524 mercy`, then set it with `coop.debug.hero_developer.social_parameter Hero_CharacterObject_1524 mercy -2 0`, where the last number is the value just read.
3. On the server, `coop.debug.issues.list_types` must list `RuralNotableInnAndOutIssue`. Give it with `coop.debug.issues.give Hero_CharacterObject_1524 RuralNotableInnAndOutIssue`. Debug creation uses vanilla `ConditionsHold`, so another notable is refused, and so is one with Honor 2, which Mercy -2 can't bring below 0. Then set the Mercy back and take another notable.
4. On the owner's client, `coop.debug.mobile_party.who_am_i` prints the hero id. Set the gold on the server with `coop.debug.hero.set_gold <hero id> 5000`. `coop.debug.players.list` on the server prints every controller id.

For every row retain the server's and both clients' owner gold, renown and relation with the giver, the town's loyalty from `coop.debug.town.info town_ES1`, and the quest journal. Capture the Game Host's dialog and the journal on the owner's client. Verify the server log has no error and that the second client shows no quest.

## Required flows

| Source member | Action / distinct cases | Expected server and clients |
| --- | --- | --- |
| `ConditionsHold`, `OnCheckForIssue` | Headman and rural notable of a village bound to a town; of a village bound to a castle; Mercy and Honor adding up to 0 or more | Server offers the issue only to the first; all clients show the same offer. |
| `CanPlayerTakeQuestConditions` | Relation below -10; at war with the village's faction; under 2000 gold | Refusals apply to the requester only. The gold is checked on the requester's client. |
| `IssueStayAliveConditions` | Giver's village is raided before anyone accepts; a player beat the target town's Game Host within the last week | A raid removes the offer on every machine. After the win that player's own client refuses the quest, and the offer stays for the others. |
| `QuestAcceptedConsequences` | Decline; accept; two players accept the same giver at once | Decline changes nothing. One owner per issue. The owner gets a journal entry and the town is tracked on their map. |
| `GetGameHostDialogFlow`, `StartBoardGame` | Owner sits with the Game Host in the town's tavern and takes the wager; owner has under 1000 gold; another player talks to the same Game Host | The game starts on the owner's client with a 1000 denar wager. Without the gold the wager is not offered. The other player gets the normal tavern dialog. |
| `PlayerWonTheBoardGame`, `BoardGameRewardHandler` | Win the first game; win the second after losing one | Server pays the 1000 wager, then ends the quest with 1000 more, +5 relation, +1 renown and +5 loyalty. A lost game before it costs 1000. |
| `GetGameHostDialogueAfterFirstGame`, `PlayerFailAfterBoardGame` | Lose once and give up; lose twice | Each lost game costs 1000. The quest then fails with -5 relation and -5 loyalty. |
| `PlayerPaid1000QuestSuccess` | Buy the deed without playing | Server takes 1000 and pays 800, with +5 relation, +1 renown and +5 loyalty. |
| Proof strategy refusal | Set the owner's gold to 0 on the server between the dialog opening and the payment | Server logs a warning and changes nothing. The quest keeps running. |
| `BoardGameRewardHandler` | Second client plays the same Game Host for 100 to 500; owner plays another town's Game Host | Normal tavern wagers still pay and cost as before, and the quest does not change. |
| `OnTimedOut` | `coop.debug.advance_time 15` on the server | Quest ends once with -5 relation and -5 loyalty. |
| `OnVillageBeingRaided` | Another party raids the giver's village; a raid on another village | The first cancels the quest with no penalty, the second leaves it running. |
| `OnSiegeStarted` | `coop.debug.siege.start town_ES1`; a siege of another town | The first cancels the quest with no penalty, the second leaves it running. |
| `OnWarDeclared`, `OnClanChangedKingdom` | `coop.debug.kingdom.declare_war` with cause `hostility` and the owner's controller id; the same with a second player of the owner's kingdom; owner joins a kingdom at war with the giver's faction | The first fails the quest, the others cancel it. No relation or loyalty changes from the quest itself. |
| `OnMapEventStarted` | At peace, owner forces supplies or volunteers in the giver's village, once where it resists and once where it gives in; a player of another faction does | Resisting starts a war first, so the owner's quest fails through `OnWarDeclared` with no penalty from the quest. The hostile act itself still costs relation with the village's notables. When the village gives in, no war or battle starts and the quest keeps running. The other player's action leaves it running. The listener's own -5 relation, -10 giver power and -50 Honor need a quest that still runs while its owner is at war with the giver, which only the E2E test covers. |
| `OnFinalize` | Another player's war or siege ends the quest while its owner is in a battle, and while they sit in the tavern | The quest leaves the owner's journal and the battle or the tavern visit goes on. A board game still running then moves no wager. Known limit: if the Game Host's options are on screen at that moment, they point at removed lines and the next click can fail or answer with another line. The framework ends every owner's running quest mid dialog this way. |
| `AlternativeSolutionCondition` | Send a companion with `1 + ceil(3 * difficulty)` healthy troops; send too few; have under 1000 gold | They leave for `1 + ceil(3 * difficulty)` days and the issue is taken on every machine. Vanilla only checks the 1000 gold and never takes it. The others are refused. |
| `AlternativeSolutionEndWithSuccessConsequence`, `AlternativeSolutionEndWithFailureConsequence` | Companion returns with success; with failure | Success gives the owner 1000 gold, +5 relation, +5 renown and +5 loyalty. Failure gives no gold, -5 relation and -5 loyalty. The companion and troops return to the owner's party only. |
| `IssueManager.OnHeroKilled` | `coop.debug.hero.kill_npc Hero_CharacterObject_1524 old_age PlayerOne`, with the owner's controller id last | Quest cancels on every machine. |
| `ActiveIssueDismisser` | Owner disconnects; second client disconnects; server restarts with a running quest | The departed owner's quest is dismissed. A second client leaving changes nothing. Reconnect does not restore the quest. |

## Inapplicable solutions and effects

`IsThereLordSolution` is false. The quest creates no mobile party, asks for no item and has no persuasion or counter-offer.
