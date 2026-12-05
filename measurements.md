# Battle sync before and after

The same saved field encounter used two clients. Both runs completed and cleanup was verified. **Observer stance failed in the candidate.** The scenario's pass status covered the owner's stance and the wield, shield and casualty checks.

The silent observer stance clips cover crouch, stand, wield and melee. The shield bearer moved out of the fixed camera's frame during the shield exchange. Shield and casualty outcomes come from paired state reads and native callbacks.

| Build | Product commit | Battle evidence commit | Verified screenshots |
| --- | --- | --- | ---: |
| Before | 435d336a4b72136494f7df35acd6ffe25c4dd6fa | 85c37ec791f105af69047bd193ac799c330d9788 | 14 |
| After | 76414317f6f58524f0f5953fc9dab65cb5c79a26 | 3407c9819f6c079adb696bce2ce325e353c451c4 | 14 |

## Stance and combat effects

Times are relative to the native input request. The observer target was 300 ms after the owner's native transition. Observer sound matching uses the owner's sound index through 300 ms after the scripted melee command replied.

| Measurement | Before owner | Before observer | After owner | After observer |
| --- | ---: | ---: | ---: | ---: |
| Crouch after request | 93 ms | Stayed upright | 85 ms | Stayed upright |
| Stand after request | 83 ms | Stayed upright | 66 ms | Stayed upright |
| Hero samples crouched / total | 91 / 2,148 | 0 / 2,138 | 90 / 2,159 | 0 / 2,148 |
| Scripted wield to empty main hand | Matched | Matched | Matched | Matched |
| Scripted melee blow registered | 1 | 0 | 1 | 0 |
| Matching scripted melee sound callback | 1 | 1 | 1 | 1 |
| Selected shield slot broken | 1 | 1 | 1 | 1 |
| Selected casualty removed | 1 | 1 | 1 | 1 |

The owner also crouched for the screenshot in each run. The observer reported standing at that checkpoint in both runs. The observer was the attacker for the shield-break exchange. Casualty counts are native removal callbacks.

| Build | View | All native callbacks during exchange |
| --- | --- | --- |
| Before | Owner | Blocked 7, Killed 1, Parried 1, makeSoundCompleted 87, registerBlow 87 |
| Before | Observer | Blocked 3, Killed 1, None 1, makeSoundCompleted 93 |
| After | Owner | Blocked 10, Killed 1, Parried 1, makeSoundCompleted 73, registerBlow 72 |
| After | Observer | Blocked 5, Killed 1, None 1, StrikeAgent 1, makeSoundCompleted 76, registerBlow 2 |

The full callback windows include ambient combat. None is the recorded collision-reaction value.

## Animation channels

Each entry gives channel 0 / channel 1 with normalized progress. Checkpoints are 550 ms after the crouch request and 600 ms after the stand request, using the nearest sample within ±200 ms. Reactions show the channels at the callback.

| Build | View | Agent | Crouch checkpoint | Stand checkpoint | Hit or removal reactions |
| --- | --- | --- | --- | --- | --- |
| Before | Owner | Owner hero (RandomPlayer) | act_none (0.00) / act_none (0.00) | act_none (0.00) / act_unequip_sword (0.71) | 0 |
| Before | Owner | Observer hero (RandomPlayer) | act_horse_stand_2 (0.40) / act_none (0.00) | act_horse_stand_2 (0.58) / act_none (0.00) | 0 |
| Before | Owner | Shield bearer / casualty (Imperial Legionary) | act_none (0.00) / act_none (0.00) | act_none (0.00) / act_none (0.00) | Killed act_fall_abdomen_hold_front_left_stance (0.00) / act_none (0.02) |
| Before | Owner | Nearby defender 1 (Looter) | act_none (0.00) / act_none (0.00) | act_none (0.00) / act_none (0.00) | 0 |
| Before | Owner | Nearby defender 3 (Imperial Legionary) | act_none (0.00) / act_none (0.00) | act_none (0.00) / act_none (0.00) | Blocked act_none (0.00) / act_defend_shield_up_1h_parry_light_down (0.00) |
| Before | Owner | Nearby defender 4 (Looter) | act_none (0.00) / act_none (0.00) | act_none (0.00) / act_none (0.00) | 0 |
| Before | Observer | Owner hero (RandomPlayer) | act_none (0.00) / act_none (0.00) | act_none (0.00) / act_unequip_sword (0.63) | 0 |
| Before | Observer | Observer hero (RandomPlayer) | act_horse_stand_1 (0.41) / act_none (0.00) | act_horse_stand_1 (0.57) / act_none (0.00) | 0 |
| Before | Observer | Shield bearer / casualty (Imperial Legionary) | act_none (0.00) / act_none (0.00) | act_none (0.00) / act_none (0.00) | None act_none (0.00) / act_defend_right_staff_passive (0.17)<br>Killed act_fall_hard_abdomen_hold_front (0.00) / act_none (0.17) |
| Before | Observer | Nearby defender 1 (Looter) | act_idle_1h_without_shield_2 (0.13) / act_none (0.00) | act_idle_1h_without_shield_2 (0.17) / act_none (0.00) | 0 |
| Before | Observer | Nearby defender 3 (Imperial Legionary) | act_idle_javelin_with_shield_3 (0.08) / act_none (0.00) | act_idle_javelin_with_shield_3 (0.12) / act_none (0.00) | 0 |
| Before | Observer | Nearby defender 4 (Looter) | act_idle_unarmed_1 (0.08) / act_none (0.00) | act_idle_unarmed_1 (0.11) / act_none (0.00) | 0 |
| After | Owner | Owner hero (RandomPlayer) | act_none (0.00) / act_none (0.00) | act_none (0.00) / act_unequip_sword (0.62) | 0 |
| After | Owner | Observer hero (RandomPlayer) | act_horse_stand_2 (0.40) / act_none (0.00) | act_horse_stand_2 (0.58) / act_none (0.00) | 0 |
| After | Owner | Shield bearer / casualty (Imperial Legionary) | act_none (0.00) / act_none (0.00) | act_none (0.00) / act_none (0.00) | Killed act_fall_abdomen_hold_front_left_stance (0.00) / act_none (0.25) |
| After | Owner | Nearby defender 1 (Looter) | act_none (0.00) / act_none (0.00) | act_none (0.00) / act_none (0.00) | 0 |
| After | Owner | Nearby defender 2 (Looter) | act_none (0.00) / act_none (0.00) | act_none (0.00) / act_none (0.00) | 0 |
| After | Owner | Nearby defender 4 (Imperial Legionary) | act_none (0.00) / act_none (0.00) | act_none (0.00) / act_none (0.00) | 0 |
| After | Observer | Owner hero (RandomPlayer) | act_none (0.00) / act_none (0.00) | act_none (0.00) / act_unequip_sword (0.61) | 0 |
| After | Observer | Observer hero (RandomPlayer) | act_horse_stand_2 (0.41) / act_none (0.00) | act_horse_stand_2 (0.59) / act_none (0.00) | 0 |
| After | Observer | Shield bearer / casualty (Imperial Legionary) | act_none (0.00) / act_none (0.00) | act_none (0.00) / act_none (0.00) | None act_none (0.00) / act_defend_left_1h_passive (0.25)<br>Killed act_fall_hard_abdomen_hold_front (0.00) / act_none (0.25) |
| After | Observer | Nearby defender 1 (Looter) | act_none (0.00) / act_none (0.00) | act_none (0.00) / act_none (0.00) | 0 |
| After | Observer | Nearby defender 2 (Looter) | act_none (0.00) / act_none (0.00) | act_none (0.00) / act_none (0.00) | 0 |
| After | Observer | Nearby defender 4 (Imperial Legionary) | act_none (0.00) / act_none (0.00) | act_none (0.00) / act_none (0.00) | 0 |

## Network payloads

Measured windows were 71.32–71.39 s before and 71.60–71.66 s after. Each cell lists messages / bytes / messages per second / bytes per second. Peer sends and receives are separate observations of the same traffic.

| Message | Direction | Before | After | Bytes/s Δ |
| --- | --- | ---: | ---: | ---: |
| NetworkShieldBreak | All roles, sent and received | 0 / 0 / 0.000 / 0.00 | 0 / 0 / 0.000 / 0.00 | 0.00 |
| NetworkAgentKilled | All roles, sent and received | 0 / 0 / 0.000 / 0.00 | 0 / 0 / 0.000 / 0.00 | 0.00 |
| NetworkDamageAgent | All roles, sent and received | 0 / 0 / 0.000 / 0.00 | 0 / 0 / 0.000 / 0.00 | 0.00 |
| NetworkAgentDamaged | All roles, sent and received | 0 / 0 / 0.000 / 0.00 | 0 / 0 / 0.000 / 0.00 | 0.00 |
| AgentEquipmentPacket | All roles, sent and received | 0 / 0 / 0.000 / 0.00 | 0 / 0 / 0.000 / 0.00 | 0.00 |
| AgentActionPacket | Owner sent | 637 / 93,033 / 8.931 / 1304.43 | 642 / 90,521 / 8.965 / 1264.10 | -40.33 |
| AgentActionPacket | Observer received | 638 / 93,127 / 8.937 / 1304.54 | 644 / 91,101 / 8.987 / 1271.29 | -33.26 |
| NetworkShieldDamaged | Observer sent | 9 / 289 / 0.126 / 4.05 | 15 / 481 / 0.209 / 6.71 | +2.66 |
| NetworkShieldDamaged | Owner received | 9 / 289 / 0.126 / 4.05 | 15 / 481 / 0.209 / 6.72 | +2.66 |
| NetworkApplyBattleDamage | Owner sent | 0 / 0 / 0.000 / 0.00 | 1 / 691 / 0.014 / 9.65 | +9.65 |
| NetworkApplyBattleDamage | Observer received | 0 / 0 / 0.000 / 0.00 | 1 / 691 / 0.014 / 9.64 | +9.64 |
| NetworkBattleAgentDied | Owner sent | 1 / 55 / 0.014 / 0.77 | 1 / 55 / 0.014 / 0.77 | -0.00 |
| NetworkBattleAgentDied | Observer received | 1 / 55 / 0.014 / 0.77 | 1 / 55 / 0.014 / 0.77 | -0.00 |

The five deletions saved **0 measured bytes per second** in this scenario. Active-message rates describe the whole encounter, including ambient combat.
