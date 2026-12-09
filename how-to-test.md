# how to test the Danustica ladder

1. use the same campaign save on both builds with two co-op clients. leave any settlements first. from the dedicated server console, set Danustica's garrison to 24 and start a ladder-only assault.

   ```text
   coop.debug.settlements.set_garrison town_ES1 24
   coop.debug.siege.start town_ES1
   coop.debug.siege.join_players town_ES1 2 declare-missing-wars
   coop.debug.siege.prepare_ladders_only town_ES1
   coop.debug.siege.assault town_ES1
   ```

2. start raising the same ladder while the second client joins. watch the second client catch the moving ladder and see the same wall landing. use the defender's fork to push it back and check that both clients see it reach the ground.
3. raise it again with two attackers. have the second attacker let go during the raise, then have the first attacker let go. check that both clients see the speed drop before the ladder falls back.
4. on the next raise, have the observing client take over a raising position. after the ladder lands, use `coop.debug.battle.ladder_state` on both clients to compare the state, angle and enabled standing points. the tested save used ladder 1935. confirm both clients can use the same ladder.

[measurements and action traces](comparison.md)
