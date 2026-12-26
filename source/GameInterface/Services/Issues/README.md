# Quests and issues in co-op

Vanilla issues and quests assume one player. This folder is the shared code that lets several players
use them in one campaign. Only quest types that have been wired up here run. Every other vanilla issue
stays switched off.

How it works and how to add a quest type are in [AGENTS.md](AGENTS.md).

Quests only run in nightly builds and local Debug builds. Stable releases have every issue and quest
switched off, and a server running one cancels any quest a nightly save still has in progress.

## What players get

- Every player sees the same issue on the same notable or lord, built from the server's values.
- The first player to accept an issue owns it. Everyone else sees it as taken and nothing more: no quest,
  no journal entry, no pop-up.
- Rewards, relations and endings are worked out by the server as the owning player. Clients only show the
  result.
- Settlement ownership changes reach active quests on the server, so vanilla cancellations end the owner's quest.
- Village Needs Grain Seeds supports direct delivery, timeout, war/crime endings and the funded companion solution;
  its verification recipe is [here](../../../../doc/automated-testing/headman-needs-grain.md).
- Quests are not saved between sessions. A quest ends when its player leaves or the server restarts.

Army of Poachers supports direct village battles, negotiation and sending a companion.
The owner receives its journal and personal rewards; other players may accept separate copies.
See [the verification recipe](../../../../../doc/automated-testing/quests/army-of-poachers.md).

The Art of the Trade supports buying the goods, selling them on commission, paying or breaking the agreement and
sending a companion. The owner's sales count on their client and the server settles each choice with them.

Extortion by Deserters supports the owner's village ambush, battle, reward branches and companion solution. See [the verification recipe](../../../../doc/automated-testing/extortion-by-deserters.md).

Lord Needs a Tutor gives the owner the pupil, the training progress and the gift when the pupil leaves. See [the verification recipe](../../../../doc/automated-testing/quests/lord-needs-tutor.md).

Betting Fraud sends the owner through the thug's briefing before a co-op tournament join. The server judges each
briefed tournament from the bracket, pays the small rewards and tells the owner what the thug says next.

## Trying it in game

Use a server and a client. All commands are `coop.debug.issues.*`.

- `list_types` (both sides) lists the registered quest types.
- `give <hero_id> <quest_type>` (server) gives a notable or a lord an issue. Player heroes are refused.
- `complete <hero_id> [success|fail|betrayal|cancel|timeout|ailord]` (server) ends it. With an accepted quest it
  runs the outcome as the owner. Without one only `timeout`, `cancel` and `ailord` work, `ailord` has the
  settlement owner's clan leader solve it the way an AI lord would. It calls
  `CompleteQuestWithSuccess()` and the other endings directly, so it skips the quest's branch methods, where
  vanilla pays rewards, moves items and changes settlements. Use it to check that an ending is announced and
  replayed, not that a success pays out.
- `army_needs_supplies.setup <controller_id>` (server) gets a player ready to take Army Needs Supplies from
  Rhagaea, and `army_needs_supplies.stock` (server) tops up the owner's party with what the quest asks for.
- `company_of_trouble.setup <controller_id>` (server) gets a player ready to take Company of Trouble from
  Rhagaea. `company_of_trouble.choose <accept|sell|leave|fight|steal|persuade1|persuade2|persuade3>` (owner's
  client) picks one of the quest's dialog choices, `company_of_trouble.engage` (owner's client) sends the owner's
  party to attack the hostile company, and `company_of_trouble.unrest` (server) cuts the owner's other troops so
  the mercenaries ask to leave on the next hour.
- `the_conquest_of_settlement.setup <controller_id>` (server) puts a player in a ruler's kingdom, gives the ruler
  The Conquest of Settlement and counts the player as having talked to them. `the_conquest_of_settlement.accept
  <ruler id>` (that player's client) then accepts it like the dialog does, and `the_conquest_of_settlement.state
  <ruler id>` (both sides) prints the issue and the conquest quests in that machine's quest manager.
- `gang_leader_goods.find_giver <settlement_id>` (server) names a notable of the town with no issue, a gang leader
  first, to give `GangLeaderNeedsToOffloadStolenGoodsIssue` to. `gang_leader_goods.accept <hero id>` (that player's
  client) accepts it like the dialog does, and `gang_leader_goods.state <hero id>` (both sides) prints that machine's
  copy of the quest: hideout, price, and whether the owner paid, is fighting and has the goods.
- `art_of_trade.sell <controller_id> <count> <denars>` (server) sells that many of the owner's loaned goods for
  that total, like a market trade, so a run can reach each way of settling. `art_of_trade.journal [close]` (the
  owner's client) opens or closes the journal on the quest and prints its stages.
- `lords_needs_tutor.setup <controller_id>` (server) raises the player's clan to tier 2 and gives Lord Needs a Tutor
  to the first lord at peace with them whose clan has a pupil, then prints both ids. `lords_needs_tutor.state <giver id>
  <pupil id>` (both sides) prints the issue, the quest's progress and where the pupil is on that machine.
- `betting_fraud.prepare <controller_id> <settlement_id> [renown]` (server) sets the town's security and the player's
  clan renown, then names the town's gang leader to give `BettingFraudIssue` to. `betting_fraud.directive <hero id>
  <2|3|4>` (owner's client) sets the directive while the thug's answers are on screen, `betting_fraud.progress
  <hero id> <fixed> <minor> [state]` (server) sets the counts to reach the last tournaments sooner, and
  `betting_fraud.state <hero id>` (both sides) prints that machine's copy of the quest.

Example on Danustica (`town_ES1`): stand in the town on a client and run
`coop.debug.settlements.list_notables`. It prints each notable's id and what they offer. On the server run
`coop.debug.issues.give <id of the gang leader> GangLeaderNeedsToOffloadStolenGoodsIssue`, accept it
from the client, then end it with `coop.debug.issues.complete <same id> cancel`.

To check who sees what, use two clients: the second client should see no quest, no pop-up and no
"updated" marker for the first client's quest, including after it leaves and rejoins.
