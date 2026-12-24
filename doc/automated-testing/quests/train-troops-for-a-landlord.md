# Train Troops for a Landlord

No flow below has been run live yet. Run them with a dedicated server and two clients. Automated E2E results are not live evidence.

Source: installed Native v1.5.7, `TaleWorlds.CampaignSystem.dll` SHA-256 `D7E5C67A04EF83964C882FDA2A1F20F0E2AFAF2BFE31345ED31D1061C495D462`. Whole-type decompilations inspected: `LandlordTrainingForRetainersIssueBehavior`, `IssueBase`, `IssueManager`, `QuestBase`, `QuestManager`. Member names in this table refer to those types, except `MapEvent.FinalizeEventAux`, which carries its own type name, and `ActiveIssueDismisser`, the mod's own class.

The framework owns acceptance races, owner resolution, branch dispatch and completion replay. Train Troops adds the room check and the server's grant of the recruits and grain, the server's own troop count behind each choice, the owner's hourly checks and popup, the timeout hold and the cleanup of the borrowed troops. The server mirror is never started with `StartQuest`; only the owner has a running quest in the quest manager. That client never ends the quest itself: it asks the server, which runs the ending inside the owner's `MainHeroSubstitutionScope`. The owner's client counts its troops once an hour, so the journal and the popup can be up to an hour behind the roster.

## Setup and observations

The giver is a rural notable of a village whose main product is a horse. The commands below use Canterion (`village_ES4_3`, bound to Lycaron, `town_ES4`), whose production is `europe_horse_ranch` in the v1.5.7 `settlements.xml`. The ids in them are worked examples; copy your own from the lookup each step names.

1. Stand in Canterion on a client and run `coop.debug.settlements.list_notables`. Take the id of a notable whose occupation is `RuralNotable`.
2. On the server, `coop.debug.issues.list_types` must list `LandlordTrainingForRetainersIssue`. Give it with `coop.debug.issues.give Hero_CharacterObject_1524 LandlordTrainingForRetainersIssue`. Debug creation uses vanilla `ConditionsHold`, so another notable is refused.
3. On the owner's client, `coop.debug.mobile_party.who_am_i` prints the hero id and the party id. On the server, `coop.debug.players.list` prints every controller id.

The lent troops are `borrowed_troop` and they upgrade to `veteran_borrowed_troop`. Train them the real way at least once: fight, or run `coop.debug.mobile_party.add_troop_xp "Valaria" 1000` on the server with the owner's hero name or id, then upgrade them on the owner's party screen. For the other rows set either count directly on the server. This gives the owner five veterans, and `false 0 0 0` instead of `true 5 0 0` removes them:

`coop.debug.mobile_party.set_troop_state MobileParty_Player_recovered_517c7a227d364777915062f6ab47967f veteran_borrowed_troop true 5 0 0`

`coop.debug.advance_time 60` on the server reaches the 60 day limit, and `coop.debug.hero.kill_npc Hero_CharacterObject_1524 old_age PlayerOne` kills the giver, with the owner's controller id last.

For every row retain the server's and both clients' counts of both troop types in the owner's party, the owner's grain, gold, renown and relation with the giver, the giver's power, the quest journal and the campaign time speed before and after the popup. Capture the popup and the journal on the owner's client. Verify the server log has no error, that the second client shows no quest, no popup and no borrowed troops of its own, and that co-op time kept running while the popup was open.

## Required flows

| Source member | Action / distinct cases | Expected server and clients |
| --- | --- | --- |
| `ConditionsHold`, `OnCheckForIssue` | Rural notable in a horse village; notable of another village; gang leader or merchant | Server offers the issue only to the first; all clients show the same offer. |
| `IssueStayAliveConditions` | Giver's village is raided before anyone accepts | Offer is removed on every machine. |
| `CanPlayerTakeQuestConditions` | Relation below -10; at war with the village's faction; party without room for the lent troops; party with exactly enough room | Refusals apply to the requester only and give no troops or grain. With exactly enough room the accept goes through. |
| `IssueBase` dialogue | Decline; accept; two players accept the same giver at once | Decline changes nothing. One owner per issue; the loser gets no troops and no quest. |
| `QuestAcceptedConsequences` | Accept at each end of the difficulty range | Server adds `3 + ceil(17 * difficulty)` recruits and 3 grain to the owner's party once, and the clients mirror them. Owner's journal starts at 0 trained. Neither troop type can be transferred on the owner's party screen. |
| `OnPlayerUpgradedTroops`, `HourlyTick` | Upgrade some recruits, then all of them; lose a veteran | Within an hour the owner's Trained Troops count equals the veterans in the party, up and down. No popup while a recruit is left. |
| `CheckSuccess`, `OpenDecisionPopUp` | Only veterans left, on the map; inside a settlement and after leaving it; during a conversation, a tournament or another mission; with the party, inventory, clan or another screen with its own game state open; with another popup open | One popup, on the owner's client only, within an hour of being on the map or in a settlement menu. None during a conversation, a mission, a screen with its own game state or another popup. It may open over the encyclopedia or options screen, which keep the map's state. Time keeps its speed for every player, and the server shows no popup. |
| `CompleteQuestSuccessfully` | Send back all veterans; more than half; half or fewer | Server removes every borrowed troop and pays the reward gold and +10 giver power, with +2 renown, +5 relation and +50 Honor; +1, +3 and +30; or +1, +1 and +10. Quest ends with success on every machine; only the owner gets rewards and Honor. |
| `EpicFail` | Hold on to them | Quest fails with -10 relation, -10 giver power and -10 Honor. The veterans and any recruits left stay in the owner's party as the giver culture's elite basic and basic troops. |
| Proof strategy refusal | Choose in the popup while the server's roster has no veteran, or while the server has the party in a battle | Server logs a warning and changes nothing. If the quest still runs with only veterans left, the popup is offered again on a later hour, one to two hours after it closed. |
| `CheckFail`, `Fail` | Lose every borrowed troop in battle; they desert; remove both troop types with `coop.debug.mobile_party.set_troop_state ... false 0 0 0`; leave a settlement right after the accept | Within an hour the owner's client asks and the server fails the quest with -5 relation and -10 giver power. With one borrowed troop left nothing is sent. An hour that passes before the borrowed troops reach the owner's client leaves the quest running; the server may log that it refused the request. |
| `OnBeforeTimedOut` | Time runs out with a veteran in the party, with and without recruits left | Quest stays open and the owner's client offers the choice. Server opens no popup. Either choice then settles as above. |
| `OnTimedOut`, `QuestManager.HourlyTick` | Time runs out with recruits only | Server runs the timeout once: -5 relation, -10 giver power, recruits removed. The owner's client ends its quest from the server's message. |
| Battle, captivity | Hour passes while the owner fights; time runs out during the battle; owner is taken prisoner with only veterans; time runs out while the owner is a prisoner | The owner's client sends no choice or lost troops request and opens no popup during the battle or captivity. The server holds a timeout until the first hour after the battle. A captive owner's timeout waits until they are free. |
| `OnMapEventStarted` | Owner raids the giver's village, forces supplies or volunteers there; another player does; owner does it in another village | Only the acting owner's quest fails: -5 relation, -10 giver power, -50 Honor. Other cases leave the quest running. |
| `OnWarDeclared`, `OnClanChangedKingdom` | Owner starts a war with the giver's faction; a war starts without them; owner joins a kingdom at war with it | An owner-caused war fails the quest and the borrowed troops stay as the giver culture's normal troops. The others cancel it and the borrowed troops leave the owner's party. |
| Popup cleanup | Another player starts a war with the giver's faction while the owner's popup is open; the same with a second popup on top of it; the server stops while the popup is open | The popup leaves the owner's screen, or the queue behind the second one, once the quest ends. The second popup stays. After a lost connection only the disconnect message is left on the main menu. |
| `IssueManager.OnHeroKilled` | Giver dies while the quest runs | Quest cancels on every machine and the borrowed troops leave the owner's party once. |
| `AlternativeSolutionCondition`, `GetAlternativeSolutionSkill` | Send a companion with Steward or Leadership 120 and `8 + ceil(19 * difficulty)` healthy troops of tier 2 or higher; send too few | They leave for `9 + ceil(10 * difficulty)` days and the issue is taken on every machine. No recruits or grain are lent and no quest starts. Too few are refused and stay in the party. |
| `AlternativeSolutionEndWithSuccessConsequence`, `AlternativeSolutionEndWithFailureConsequence` | Companion returns with success; with failure | Success gives the owner `2000 + 4000 * difficulty` gold, +5 relation and +10 giver power. Failure gives no gold, -5 relation and -10 giver power. The companion and the troops that survived return to the owner's party only. |
| `OnFinalize` | Any ending while borrowed troops sit in another party or a prison roster; a second player with their own running quest | Leftover borrowed troops become the giver culture's basic and elite basic troops. The second player's borrowed troops are untouched. |
| `MapEvent.FinalizeEventAux` | The quest ends while its owner fights a battle: another player starts a war with the giver's faction; the owner disconnects from a battle shared with the second client | The quest ends at once, and the borrowed troops stay in the battle with the losses they take. When the battle is over the server takes back the ones left, or turns them into normal troops if the quest failed. |
| `ActiveIssueDismisser`, `IssueBase.IssueFinalized` | Owner disconnects; second client disconnects; server restarts with a running quest | The departed owner's quest is dismissed and its borrowed troops are taken back. A second client leaving changes nothing. Reconnect does not restore the quest. |
| Second client | Watch every row above from a client that does not own the quest | No quest, journal entry, popup, reward or troop change of its own. It sees the owner's party roster change like any other party. |

## Inapplicable solutions and effects

`IsThereLordSolution` is false. The quest creates no mobile party, asks for no item and has no persuasion or counter-offer.
