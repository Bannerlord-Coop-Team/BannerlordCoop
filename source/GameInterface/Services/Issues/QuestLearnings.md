# Quest learnings

Shared notes for anyone working on quests. Add things here that apply to more than one quest. Keep each entry
short: what goes wrong and what to do instead.

The rules in `AGENTS.md` come first. The PR numbers point at the merged PR where each problem was fixed, so the fix
can be copied.

## Updating this doc

Before a quest PR leaves draft, offer to update this doc (see GitHub Etiquette in the root `AGENTS.md`). Only add to
it once the user agrees:

1. Read the PR's review comments and see if anything learned from the suggested changes would help new quests.
2. Read the fix commits pushed after review or a live test. A bug found that late is often one other quests have.
3. Skip anything that only applies to that one quest, that isn't quest specific (that goes in `doc/CodeStyle.md`
   or the root Testing section), or that `AGENTS.md` or this doc already says.
4. Add each new point to the matching section as one short entry, what goes wrong and what to do instead, with
   the PR number. Only cite merged PRs or the PR being updated, so the fix is on development when the entry is.
5. Point at rules by their symbol or file, not their number, so a reorder of `AGENTS.md` doesn't break the entry.
6. Remove or update entries the PR made untrue, like a framework gap it closed.

## Common pitfalls

### Who runs what

- **Check how a world event reaches the quest.** The server's mirror quest is never started, so its own vanilla
  listeners never fire there. Check `IssueGiverDeathDispatchPatches` for `OnHeroKilled` and
  `QuestWorldEventRelayPatches` for other listeners. If a relay is missing, ask before adding it. Only forcing
  supplies or volunteers are relayed for `OnMapEventStarted`. A differently named listener, such as
  `OnPrisonerTaken`, still needs a per-quest dispatch. (#3810, #5194)
- **Keep the giver's death listener with a blocked cancellation.** A `CampaignEventDispatcher.OnHeroKilled`
  postfix runs after `IssueManager.OnHeroKilled`, which can already have detached the quest and skipped its
  branch reward. The shared prefix runs the listener first. If the owner has no party,
  `IssueCancellationCoordinator` retries that listener as the owner before the
  generic cancellation, without relaying the death again to the other quests. Catch listener failures on
  retry so cancellation can still end an attached quest. Dismissing the issue alone leaves it running. (#5194)
- **A patched caller can skip a patched writer.** A method Harmony compiles before the patch on a small writer like
  `AddPower` is installed inlines the unpatched writer, so the write never syncs. Put the writer's patch in
  `HARMONY_STATIC_FIXES_CATEGORY` like `HeroAddPowerPatch` in `HeroFieldPatches.cs`. Synced property setters don't need
  this, because `DetourSetters` detours them before any other patch.
- **The owner's dialog and quest listeners only run on the owner's client.** State a consequence or listener sets
  (`_isPayingForGoods`) stays at vanilla's default on the server, so a server check on it always fails, and a payment
  in it is never charged because `GiveGoldAction` is blocked on clients. Send the choice as a request the server
  checks and applies as the owner, then reply to the owner, like `GangLeaderDealHandler`. Evidence the client sends
  right before its own branch request can't tell a stale request from a fresh one. (#4025)
- **Use the owner's current party to check battle participation.** A substituted `MainParty` can be a registered
  party the owner has left, or null when none resolves. Compare with
  `Hero.MainHero.PartyBelongedTo`, not `PartyBase.MainParty`. (#4025)
- **Decide who fought a battle with the shared trackers.** A defeated party is gone before the battle completes, and a
  retreated one stays on its side until the map event is finalized. Record joins from `MapEventInvolvedPartiesAdded`,
  check `IRetreatedMapEventPartyTracker`, and keep the rule in a static classifier that a unit test can call, like
  `GangLeaderHideoutBattleService.Classify`. (#4025)
- **Scope a player with their registered party.** Native `TakePrisonerAction` takes the hero out of their party
  before it raises `OnHeroPrisonerTaken`, so `PartyBelongedTo` is null there. `IOutcomeDispatcher.RunAsOwners` swaps
  in `IIssueOwnerResolver.TryResolveOwnerParty`, and leaves `MainParty` null when no party resolves. A hand-built
  `MainHeroSubstitutionScope` needs the same party and `clearPartyIfMissing: true`. In a listener, read
  `MobileParty.MainParty?.Party`, because
  `PartyBase.MainParty` throws when the party is null. (#3951, #5190)

### Server authority

- **Guard repeated behavior orders.** Before an hourly tick issues a party order, compare the party's current
  behavior to the intended behavior. Reissuing the same order can reset progress and resend state. See
  `SetRaidBehaviorIfNeeded`. (#3797)
- **Keep one writer for troop journals.** When a quest sends troop mission progress and return entries from the
  server, implement `IServerTroopJournalDescriptor`. The shared client tick then clears local effects when due
  and leaves the journal to the server snapshot. (#3797)
- **Cancellation must keep the troop owner's context.** `IssueCancellationCoordinator` holds a blocked
  cancellation until that owner has a party and the troops can return, then retries hourly. Do not let vanilla
  queue those troops globally or persist the session's pending set. The generic cancel dispatch leaves an
  ongoing quest to finalize its issue once through `OnQuestCompleted`.
- **Ownership is not enough to accept an ending.** A request sent from a stale dialog or a double-click can arrive
  when the game state no longer allows it. Check the game state vanilla's condition checks on the server:
  `LordWantsRivalCapturedFinalizationProofStrategy` only accepts a capture it recorded as a `CaptureEntitlement`
  from the owner's battle, and `GangLeaderNeedsWeaponsDeliveryPatch` refuses a delivery away from the giver's
  settlement. (#3810, #3834)
- **Server checks must run as the owner.** `CanAccept`, fee and difficulty checks that run before
  `MainHeroSubstitutionScope` and `IssueDifficultyOverride` use the server's own `PlayerProgress`, which is per
  machine. Run them in the same scope as the charge. (#3834)
- **Resolve a request's sender with `IIssueOwnerResolver.TryResolveRequestingOwner`.** It checks the sender owns the
  issue and returns their hero and party, so a request handler doesn't copy that chain. (#4025)
- **Check the owner can pay on the server.** `Hero.Gold` clamps at 0, so a fee charged without a server-side check
  lets the companion go out when the owner's gold dropped after the dialog. (#3834)
- **Don't be stricter than vanilla.** A server check vanilla doesn't have (a 120 skill companion when vanilla only
  checks the roster) rejects every client accept. Copy vanilla's condition exactly. (#3795)
- **The owner's checks can run before the server's grant arrives.** When the owner starts the quest and the server
  hands out the goods after the branch, vanilla's hourly tick on the owner reads the roster before the update lands
  and logs the goods as lost. Hold such checks until the grant reaches the owner's party, like
  `ArtOfTradeLoanTracker`. (#3948)

### Persistence and rejoin

- **In-memory quest state must survive a load.** A service that fills its owner map only at accept is empty after
  a save and load or a rejoin, and a reset that runs after `LoadBehaviorData` wipes what was restored. Rebuild it
  from the save or the join snapshot, and check the `Campaign.OnInitialize` order. (#3821)

### Network

- **Send owner-only messages to the owner's peer.** `SendAll` for a journal or state message that only the owner
  reads sends it to everyone for every issue. Look the owner up in `IIssueOwnershipRegistry`. `issue.IssueOwner`
  is the NPC giver, not the player. (#3795)
- **Hold a removal while the player talks to the giver.** A replay that takes an issue or its quest out mid
  conversation strands the dialog, because the lines on screen read the issue or belong to its quest and the
  options point at them by index. Run client replays and stray quest cancels through `RunWhenNotTalkingTo`
  on `IIssueConversationGuard`, except the owner's running quest ending, which vanilla ends mid dialog. (#4162)
- **Queue a giver's later messages behind a held removal instead of flushing it.** Running it early so a new issue or
  an owner change can land pulls the lines out under the dialog anyway. Apply those, and every accept, with
  `IIssueConversationGuard.RunInOrder`, so an accept for a new issue can't arrive before the issue does. A refusal
  that hands back sent companions stays immediate, behind a held replay they would already be cleared. (#4162)
- **Per quest handlers apply at once.** `*PartyCreatedHandler`, `*JournalHandler`, `ScoutEnemyGarrisonsTargetsHandler`
  and `MerchantOutlawsProgressHandler` resolve the issue by giver and id without the guard, so behind held work for
  that giver they can miss an issue that hasn't arrived yet. Route a new one through `RunInOrder`. (#4162)
- **Suppress journal replay echoes.** Applying a received journal change (`OnQuestLogAdded`, a `CurrentProgress`
  update or `RemoveLog`) can send a `RequestQuestJournal` back to the server. `AllowedThread` doesn't stop it, so
  wrap the apply in `QuestJournalReplay` too. (#3953)
- **Reach the owner's peer through the issue.** Use `IIssueOwnerResolver.TryGetOwnerControllerId` and
  `IPlayerManager.TryGetPeer` while the issue is registered. Startup dismissal can recover the owner from saved
  quest state when the registry is empty. For notices vanilla raises after the issue is finalized, look up the
  player from the branch's owner scope, as `LordsNeedsTutorProgress.NotifyReward` does. (#3951)
- **Send the state back when a branch request is refused.** A client prefix that marks a step done before the server
  confirms it stays stuck when the server refuses, and the step is never offered again. Send the owner's
  authoritative journal from that branch's server handler, even on refusal, like
  `LordsNeedsTutorFinalizationProofStrategy.RunIntroduction`. (#3951)

## Review learnings

- **Decision callbacks reject on exception.** Wrap them like `AlternativeSolutionAcceptCoordinator.AcceptOnServer`
  does, or the client keeps waiting. (#3795)
- **Reading a capture fails cleanly on truncated data.** Check lengths before `BinaryReader.ReadString()`. (#3798)
- **Log skipped cases** in a finalization proof the way `ArmyNeedsSuppliesFinalizationProofStrategy` does. (#3795)
- **Check a branch's rule once.** The finalization proof strategy is the only server caller of a branch method, so
  the branch prefix returns true on the server and the strategy checks the rule and logs a refusal. If a
  server listener already sets the flag the dialog checks, reuse that flag for the proof. (#3951)
- **Keep `README.md` and `AGENTS.md` current** when a PR adds a registered quest or closes a known gap. (#3832)
- **Test a finalization proof with the real quest type.** `QuestScenario`'s `UnstartedQuest` fails the proof's quest
  type check, so the checks after it never run. Attach an uninitialized real quest with the fields its constructor
  sets, like `GangLeaderNeedsToOffloadStolenGoodsTests`. (#4025)
- **Log missing dialog lines when rewiring consequences.** A game update that changes a text id leaves the
  original client-side consequence in place. See `GangLeaderDealHandler.RewireDealLines`. (#4025)
- **World-event replay already suppresses local quest endings.** `IsClientEndingOutsideReplay` drops endings
  when a client applies a world event under `AllowedThread`. To test a quest listener's own gate, check a side
  effect it blocks, such as the crime request that vanilla `OnTimedOut` would send during ending replay. (#3948)
- **Build a test giver's issue through `QuestScenario`'s issue factory.** Writing a quest issue over the scenario's
  own issue runs `OnIssueCreatedForHero` twice with two issues. Pass a factory like `HeadmanNeedsGrainTests` does. (#3948)
