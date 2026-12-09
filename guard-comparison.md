# Guard exchange before and after

The runs used the same save and observer inputs. The BEFORE build adds the evidence commands to development at b127b6a7b7c8. The AFTER build adds the same evidence commands to PR #5058 at cf5c208cdab6.

In the moving foot weapon-guard test, the defender sent two redundant right-guard pose entries after the hold settled on BEFORE. Those entries used 42 serialized channel bytes. AFTER sent zero of those entries and zero bytes for them. Both legs recorded the block and the subsequent guard direction change and release.

The tables report the captured measurements. The full comparator flagged 57 differences. In the moving foot-shield case the AFTER striking client reported 0.00 m/s at contact, while the defender's closest sample recorded 0.97 m/s 15 ms earlier. Both legs recorded a shield parry. The field release follow-up struck at no held guard and did zero damage in both legs. Both Danustica terminal sequences incapacitated the defender after 13 contacts, with one point of damage on the final hit. The local defender's final fall clip differed.


Animation timing tolerance is 180 ms and progress tolerance is 0.20. Damage tolerance is 2.0 HP for the same contact.
Settled holds were checked at intervals of at most 150 ms.

## Effects

| Case | Client | Before guard directions | After guard directions | Blocked strikes before / after | Input to observed guard in ms |
| --- | --- | --- | --- | --- | --- |
| field-mounted-shield-still | testclient | Left, None, Right, None | Left, None, Right, None | 1 / 1 | left 32 / 31, right 32 / 32, release 266 / 266 |
| field-mounted-shield-still | testclient2 | Left, None, Right, None | Left, None, Right, None | 1 / 1 | left 168 / 141, right 143 / 143, release 110 / 110 |
| field-mounted-shield-moving | testclient | Left, None, Right, None | Left, None, Right, None | 1 / 1 | left 33 / 33, right 34 / 33, release 266 / 265 |
| field-mounted-shield-moving | testclient2 | Left, None, Left, None, Right, None, Right, None, Right, None, Right, None, Right, None, Right, None | Left, None, Right, None, Right, None, Right, None, Right, None, Right, None, Right, None, Right, None, Right, None, Right, None, Right, None, Right, None, Right, None, Right, None | 1 / 1 | left 148 / 146, right 149 / 113, release 14 / 79 |
| field-mounted-weapon-still | testclient | Left, None, Right, None | Left, None, Right, None | 2 / 2 | left 32 / 32, right 32 / 34, release 266 / 266 |
| field-mounted-weapon-still | testclient2 | Left, None, Right, None | Left, None, Right, None | 2 / 2 | left 147 / 146, right 114 / 147, release 113 / 79 |
| field-mounted-weapon-moving | testclient | Left, None, Right, None | Left, None, Right, None | 1 / 1 | left 33 / 33, right 32 / 33, release 265 / 266 |
| field-mounted-weapon-moving | testclient2 | Left, None, Left, None, Right, None, Right, None, Right, None, Right, None, Right, None, Right, None, Right, None, Right, None | Left, None, Left, None, Right, None, Right, None, Right, None, Right, None, Right, None, Right, None, Right, None, Right, None, Right, None | 1 / 1 | left 146 / 145, right 113 / 146, release 113 / 13 |
| field-foot-shield-still | testclient | Left, None, Right, None | Left, None, Right, None | 1 / 1 | left 32 / 32, right 32 / 31, release 1266 / 1267 |
| field-foot-shield-still | testclient2 | Left, None, Right, None | Left, None, Right, None | 1 / 1 | left 148 / 157, right 123 / 132, release 118 / 91 |
| field-foot-shield-moving | testclient | Left, None, Right, None | Left, None, Right, None | 1 / 1 | left 33 / 31, right 33 / 33, release 1266 / 1265 |
| field-foot-shield-moving | testclient2 | Left, None, Right, None | Left, None, Right, None | 1 / 1 | left 150 / 112, right 117 / 114, release 84 / 113 |
| field-foot-weapon-still | testclient | Left, None, Right, None | Left, None, Right, None | 2 / 2 | left 32 / 33, right 32 / 33, release 1265 / 1271 |
| field-foot-weapon-still | testclient2 | Left, None, Right, None | Left, None, Right, None | 2 / 2 | left 151 / 114, right 150 / 115, release 115 / 115 |
| field-foot-weapon-moving | testclient | Left, None, Right, None | Left, None, Right, None | 1 / 1 | left 33 / 33, right 33 / 32, release 1266 / 1266 |
| field-foot-weapon-moving | testclient2 | Left, None, Right, None | Left, None, Right, None | 1 / 1 | left 121 / 126, right 155 / 125, release 88 / 125 |
| arena-shield-still | testclient | Left, None, Right, None | Left, None, Right, None | 1 / 1 | left 31 / 31, right 32 / 32, release 1266 / 1265 |
| arena-shield-still | testclient2 | Left, None, Right, None | Left, None, Right, None | 1 / 1 | left 137 / 136, right 126 / 152, release 97 / 114 |
| arena-shield-moving | testclient | Left, None, Right, None | Left, None, Right, None | 1 / 1 | left 23 / 33, right 33 / 32, release 1265 / 1265 |
| arena-shield-moving | testclient2 | Left, None, Right, None | Left, None, Right, None | 1 / 1 | left 146 / 133, right 138 / 131, release 105 / 97 |

## Contact results

| Case | Client | Strike | Collision and guard directions before / after | Damage before / after |
| --- | --- | --- | --- | --- |
| field-mounted-shield-still | testclient | contact | health samples / health samples | 0.0 / 0.0 |
| field-mounted-shield-still | testclient2 | contact | Parried (None, Left) / Parried (None, Left) | 0.0 / 0.0 |
| field-mounted-shield-moving | testclient | contact | health samples / health samples | 0.0 / 0.0 |
| field-mounted-shield-moving | testclient2 | contact | Parried (None, Left) / Parried (None, Left) | 0.0 / 0.0 |
| field-mounted-weapon-still | testclient | contact | health samples / health samples | 0.0 / 0.0 |
| field-mounted-weapon-still | testclient | right contact | health samples / health samples | 0.0 / 0.0 |
| field-mounted-weapon-still | testclient2 | contact | Blocked (None, Left) / Blocked (None, Left) | 0.0 / 0.0 |
| field-mounted-weapon-still | testclient2 | right contact | Blocked (None, Right) / Blocked (None, Right) | 0.0 / 0.0 |
| field-mounted-weapon-moving | testclient | contact | health samples / health samples | 0.0 / 0.0 |
| field-mounted-weapon-moving | testclient2 | contact | Blocked (None, Left) / Blocked (None, Left) | 0.0 / 0.0 |
| field-foot-shield-still | testclient | contact | health samples / health samples | 0.0 / 0.0 |
| field-foot-shield-still | testclient2 | contact | Parried (None, Left) / Parried (None, Left) | 0.0 / 0.0 |
| field-foot-shield-moving | testclient | contact | health samples / health samples | 0.0 / 0.0 |
| field-foot-shield-moving | testclient2 | contact | Parried (None, Left) / Parried (None, Left) | 0.0 / 0.0 |
| field-foot-weapon-still | testclient | contact | health samples / health samples | 0.0 / 0.0 |
| field-foot-weapon-still | testclient | open hit | health samples / health samples | 0.0 / 0.0 |
| field-foot-weapon-still | testclient2 | contact | Blocked (None, Left) / Blocked (None, Left) | 0.0 / 0.0 |
| field-foot-weapon-still | testclient2 | open hit | StrikeAgent (None, None) / StrikeAgent (None, None) | 0.0 / 0.0 |
| field-foot-weapon-moving | testclient | contact | health samples / health samples | 0.0 / 0.0 |
| field-foot-weapon-moving | testclient2 | contact | Blocked (None, Left) / Blocked (None, Left) | 0.0 / 0.0 |
| arena-shield-still | testclient | contact | health samples / health samples | 0.0 / 0.0 |
| arena-shield-still | testclient2 | contact | Parried (None, Left) / Parried (None, Left) | 0.0 / 0.0 |
| arena-shield-moving | testclient | contact | health samples / health samples | 0.0 / 0.0 |
| arena-shield-moving | testclient2 | contact | Parried (None, Left) / Parried (None, Left) | 0.0 / 0.0 |

## Animation

| Case | Client | Actor and phase | Before channel 0 / 1 | After channel 0 / 1 |
| --- | --- | --- | --- | --- |
| field-mounted-shield-still | testclient | defender left | act_horse_stand_4 (0.05) / act_defend_shield_left_1h_passive_down (0.04) | act_horse_stand_3 (0.01) / act_defend_shield_left_1h_passive_down (0.04) |
| field-mounted-shield-still | testclient | defender right | act_horse_stand_4 (0.26) / act_defend_shield_right_1h_passive_down (0.04) | act_horse_stand_3 (0.24) / act_defend_shield_right_1h_passive_down (0.04) |
| field-mounted-shield-still | testclient | defender release | act_horse_stand_4 (0.35) / act_none (0.31) | act_horse_stand_3 (0.33) / act_none (0.32) |
| field-mounted-shield-still | testclient | defender contact reaction | ch1 act_defend_shield_left_1h_active_down (0.17, +82 ms) | ch1 act_defend_shield_left_1h_active_down (0.17, +111 ms) |
| field-mounted-shield-still | testclient | attacker left | act_none (0.00) / act_none (0.00) | act_horse_stand_4 (0.04) / act_none (0.00) |
| field-mounted-shield-still | testclient | attacker right | act_horse_stand_3 (0.12) / act_none (0.00) | act_horse_stand_4 (0.27) / act_quick_blocked_slash_horseback_right (0.74) |
| field-mounted-shield-still | testclient | attacker release | act_horse_stand_3 (0.20) / act_none (0.00) | act_horse_stand_4 (0.36) / act_none (0.00) |
| field-mounted-shield-still | testclient | attacker contact reaction | ch1 act_quick_blocked_slash_horseback_right (0.56, +82 ms) | ch1 act_quick_blocked_slash_horseback_right (0.56, +45 ms) |
| field-mounted-shield-still | testclient2 | defender left | act_horse_stand_3 (0.06) / act_defend_shield_left_1h_passive_down (0.05) | act_horse_stand_3 (0.02) / act_defend_shield_left_1h_passive_down (0.04) |
| field-mounted-shield-still | testclient2 | defender right | act_horse_stand_3 (0.26) / act_defend_shield_right_1h_passive_down (0.05) | act_horse_stand_3 (0.24) / act_defend_shield_right_1h_passive_down (0.04) |
| field-mounted-shield-still | testclient2 | defender release | act_horse_stand_3 (0.33) / act_none (0.26) | act_horse_stand_3 (0.31) / act_none (0.25) |
| field-mounted-shield-still | testclient2 | defender contact reaction | ch1 act_defend_shield_left_1h_active_down (0.08, +19 ms) | ch1 act_defend_shield_left_1h_active_down (0.08, +18 ms) |
| field-mounted-shield-still | testclient2 | attacker left | act_none (0.00) / act_ready_slash_horseback_right (0.03) | act_horse_stand_1 (0.06) / act_none (0.00) |
| field-mounted-shield-still | testclient2 | attacker right | act_horse_stand_1 (0.12) / act_none (0.00) | act_horse_stand_1 (0.28) / act_none (0.00) |
| field-mounted-shield-still | testclient2 | attacker release | act_horse_stand_1 (0.19) / act_none (0.00) | act_horse_stand_1 (0.35) / act_none (0.00) |
| field-mounted-shield-still | testclient2 | attacker contact reaction | ch1 act_quick_blocked_slash_horseback_right (0.56, +19 ms) | ch1 act_quick_blocked_slash_horseback_right (0.56, +18 ms) |
| field-mounted-shield-moving | testclient | defender left | act_horse_stand_4 (0.49) / act_defend_shield_left_1h_passive_down (0.05) | act_horse_stand_3 (0.47) / act_defend_shield_left_1h_passive_down (0.05) |
| field-mounted-shield-moving | testclient | defender right | act_none (0.00) / act_defend_shield_right_1h_passive_down (0.05) | act_none (0.00) / act_defend_shield_right_1h_passive_down (0.05) |
| field-mounted-shield-moving | testclient | defender release | act_none (0.00) / act_none (0.33) | act_none (0.00) / act_none (0.47) |
| field-mounted-shield-moving | testclient | defender contact reaction | ch1 act_defend_shield_left_1h_active_down (0.17, +51 ms) | ch1 act_defend_shield_left_1h_active_down (0.17, +86 ms) |
| field-mounted-shield-moving | testclient | attacker left | act_horse_stand_3 (0.34) / act_none (0.00) | act_horse_stand_4 (0.50) / act_none (0.00) |
| field-mounted-shield-moving | testclient | attacker right | act_horse_stand_3 (0.53) / act_none (0.00) | act_horse_stand_4 (0.71) / act_quick_blocked_slash_horseback_right (0.74) |
| field-mounted-shield-moving | testclient | attacker release | act_horse_stand_3 (0.62) / act_none (0.00) | act_horse_stand_4 (0.85) / act_none (0.00) |
| field-mounted-shield-moving | testclient | attacker contact reaction | ch1 act_quick_blocked_slash_horseback_right (0.56, +51 ms) | ch1 act_quick_blocked_slash_horseback_right (0.56, +53 ms) |
| field-mounted-shield-moving | testclient2 | defender left | act_horse_stand_3 (0.48) / act_defend_shield_left_1h_passive_down (0.05) | act_horse_stand_3 (0.46) / act_defend_shield_left_1h_passive_down (0.04) |
| field-mounted-shield-moving | testclient2 | defender right | act_none (0.00) / act_defend_shield_right_1h_passive_down (0.05) | act_none (0.00) / act_defend_shield_right_1h_passive_down (0.02) |
| field-mounted-shield-moving | testclient2 | defender release | act_none (0.00) / act_none (0.04) | act_none (0.00) / act_none (0.06) |
| field-mounted-shield-moving | testclient2 | defender contact reaction | ch1 act_defend_shield_left_1h_active_down (0.08, -0 ms) | ch1 act_defend_shield_left_1h_active_down (0.08, +0 ms) |
| field-mounted-shield-moving | testclient2 | attacker left | act_horse_stand_1 (0.35) / act_ready_slash_horseback_right (0.04) | act_horse_stand_1 (0.50) / act_none (0.00) |
| field-mounted-shield-moving | testclient2 | attacker right | act_horse_stand_1 (0.54) / act_none (0.00) | act_horse_stand_1 (0.71) / act_none (0.00) |
| field-mounted-shield-moving | testclient2 | attacker release | act_horse_stand_1 (0.60) / act_none (0.00) | act_horse_stand_1 (0.83) / act_none (0.00) |
| field-mounted-shield-moving | testclient2 | attacker contact reaction | ch1 act_quick_blocked_slash_horseback_right (0.56, -0 ms) | ch1 act_quick_blocked_slash_horseback_right (0.56, +0 ms) |
| field-mounted-weapon-still | testclient | defender left | act_none (0.00) / act_defend_left_1h_passive (0.05) | act_none (0.00) / act_defend_left_1h_passive (0.06) |
| field-mounted-weapon-still | testclient | defender right | act_none (0.00) / act_defend_right_1h_passive (0.05) | act_none (0.00) / act_defend_right_1h_passive (0.06) |
| field-mounted-weapon-still | testclient | defender release | act_none (0.00) / act_none (0.23) | act_none (0.00) / act_none (0.22) |
| field-mounted-weapon-still | testclient | defender contact reaction | ch1 act_defend_left_1h_parry_light (0.16, +85 ms) | ch1 act_defend_left_1h_parry_light (0.16, +86 ms) |
| field-mounted-weapon-still | testclient | defender right contact reaction | ch1 act_defend_right_1h_parry_light (0.16, +53 ms) | ch1 act_defend_right_1h_parry_light (0.16, +86 ms) |
| field-mounted-weapon-still | testclient | attacker left | act_horse_stand_3 (0.89) / act_none (0.00) | act_none (0.00) / act_none (0.00) |
| field-mounted-weapon-still | testclient | attacker right | act_none (0.00) / act_none (0.00) | act_horse_stand_3 (0.14) / act_quick_blocked_slash_horseback_right (0.76) |
| field-mounted-weapon-still | testclient | attacker release | act_horse_stand_1 (0.08) / act_none (0.00) | act_horse_stand_3 (0.37) / act_quick_blocked_slash_horseback_left (0.79) |
| field-mounted-weapon-still | testclient | attacker contact reaction | ch1 act_quick_blocked_slash_horseback_right (0.56, +51 ms) | ch1 act_quick_blocked_slash_horseback_right (0.56, +86 ms) |
| field-mounted-weapon-still | testclient | attacker right contact reaction | ch1 act_quick_blocked_slash_horseback_left (0.65, +53 ms) | ch1 act_quick_blocked_slash_horseback_left (0.65, +86 ms) |
| field-mounted-weapon-still | testclient2 | defender left | act_none (0.00) / act_defend_left_1h_passive (0.05) | act_none (0.00) / act_defend_left_1h_passive (0.06) |
| field-mounted-weapon-still | testclient2 | defender right | act_none (0.00) / act_defend_right_1h_passive (0.06) | act_none (0.00) / act_defend_right_1h_passive (0.06) |
| field-mounted-weapon-still | testclient2 | defender release | act_none (0.00) / act_none (0.13) | act_none (0.00) / act_none (0.11) |
| field-mounted-weapon-still | testclient2 | defender contact reaction | ch1 act_defend_left_1h_parry_light (0.08, -0 ms) | ch1 act_defend_left_1h_parry_light (0.08, -0 ms) |
| field-mounted-weapon-still | testclient2 | defender right contact reaction | ch1 act_defend_right_1h_parry_light (0.08, +1 ms) | ch1 act_defend_right_1h_parry_light (0.08, -0 ms) |
| field-mounted-weapon-still | testclient2 | attacker left | act_horse_stand_1 (0.89) / act_none (0.00) | act_none (0.00) / act_ready_slash_horseback_right (0.04) |
| field-mounted-weapon-still | testclient2 | attacker right | act_none (0.00) / act_none (0.00) | act_horse_stand_1 (0.15) / act_none (0.00) |
| field-mounted-weapon-still | testclient2 | attacker release | act_horse_stand_1 (0.07) / act_none (0.00) | act_horse_stand_1 (0.35) / act_none (0.00) |
| field-mounted-weapon-still | testclient2 | attacker contact reaction | ch1 act_quick_blocked_slash_horseback_right (0.56, -0 ms) | ch1 act_quick_blocked_slash_horseback_right (0.56, -0 ms) |
| field-mounted-weapon-still | testclient2 | attacker right contact reaction | ch1 act_quick_blocked_slash_horseback_left (0.64, +1 ms) | ch1 act_quick_blocked_slash_horseback_left (0.64, -0 ms) |
| field-mounted-weapon-moving | testclient | defender left | act_none (0.00) / act_defend_left_1h_passive (0.06) | act_none (0.00) / act_defend_left_1h_passive (0.06) |
| field-mounted-weapon-moving | testclient | defender right | act_none (0.00) / act_defend_right_1h_passive (0.06) | act_none (0.00) / act_defend_right_1h_passive (0.06) |
| field-mounted-weapon-moving | testclient | defender release | act_none (0.00) / act_none (0.53) | act_none (0.00) / act_none (0.43) |
| field-mounted-weapon-moving | testclient | defender contact reaction | ch1 act_defend_left_1h_parry_light (0.16, +53 ms) | ch1 act_defend_left_1h_parry_light (0.16, +87 ms) |
| field-mounted-weapon-moving | testclient | attacker left | act_horse_stand_1 (0.19) / act_none (0.00) | act_horse_stand_3 (0.48) / act_none (0.00) |
| field-mounted-weapon-moving | testclient | attacker right | act_horse_stand_1 (0.38) / act_none (0.00) | act_horse_stand_3 (0.69) / act_quick_blocked_slash_horseback_right (0.73) |
| field-mounted-weapon-moving | testclient | attacker release | act_horse_stand_1 (0.50) / act_none (0.00) | act_horse_stand_3 (0.78) / act_none (0.00) |
| field-mounted-weapon-moving | testclient | attacker contact reaction | ch1 act_quick_blocked_slash_horseback_right (0.56, +53 ms) | ch1 act_quick_blocked_slash_horseback_right (0.56, +53 ms) |
| field-mounted-weapon-moving | testclient2 | defender left | act_none (0.03) / act_defend_left_1h_passive (0.05) | act_none (0.00) / act_defend_left_1h_passive (0.05) |
| field-mounted-weapon-moving | testclient2 | defender right | act_none (0.00) / act_defend_right_1h_passive (0.06) | act_none (0.00) / act_defend_right_1h_passive (0.03) |
| field-mounted-weapon-moving | testclient2 | defender release | act_none (0.00) / act_none (0.08) | act_none (0.00) / act_none (0.04) |
| field-mounted-weapon-moving | testclient2 | defender contact reaction | ch1 act_defend_left_1h_parry_light (0.08, +2 ms) | ch1 act_defend_left_1h_parry_light (0.08, +1 ms) |
| field-mounted-weapon-moving | testclient2 | attacker left | act_horse_stand_1 (0.20) / act_ready_slash_horseback_right (0.03) | act_horse_stand_1 (0.49) / act_none (0.00) |
| field-mounted-weapon-moving | testclient2 | attacker right | act_horse_stand_1 (0.39) / act_none (0.00) | act_horse_stand_1 (0.70) / act_none (0.00) |
| field-mounted-weapon-moving | testclient2 | attacker release | act_horse_stand_1 (0.49) / act_none (0.00) | act_horse_stand_1 (0.76) / act_none (0.00) |
| field-mounted-weapon-moving | testclient2 | attacker contact reaction | ch1 act_quick_blocked_slash_horseback_right (0.56, +2 ms) | ch1 act_quick_blocked_slash_horseback_right (0.56, +1 ms) |
| field-foot-shield-still | testclient | defender left | act_none (0.00) / act_defend_shield_left_1h_passive_down (0.05) | act_none (0.00) / act_defend_shield_left_1h_passive_down (0.04) |
| field-foot-shield-still | testclient | defender right | act_none (0.00) / act_defend_shield_right_1h_passive_down (0.04) | act_none (0.00) / act_defend_shield_right_1h_passive_down (0.04) |
| field-foot-shield-still | testclient | defender release | act_none (0.00) / act_none (0.26) | act_none (0.00) / act_none (0.27) |
| field-foot-shield-still | testclient | defender contact reaction | ch1 act_defend_shield_left_1h_active_down (0.17, +83 ms) | ch1 act_defend_shield_left_1h_active_down (0.18, +81 ms) |
| field-foot-shield-still | testclient | attacker left | act_none (0.94) / act_none (0.00) | act_none (0.02) / act_none (0.00) |
| field-foot-shield-still | testclient | attacker right | act_horse_stand_1 (0.04) / act_none (0.00) | act_horse_stand_3 (0.21) / act_none (0.00) |
| field-foot-shield-still | testclient | attacker release | act_horse_stand_1 (0.23) / act_none (0.00) | act_horse_stand_3 (0.40) / act_none (0.00) |
| field-foot-shield-still | testclient | attacker contact reaction | ch1 act_quick_blocked_slash_horseback_right (0.62, +83 ms) | ch1 act_quick_blocked_slash_horseback_right (0.62, +81 ms) |
| field-foot-shield-still | testclient2 | defender left | act_none (0.00) / act_defend_shield_left_1h_passive_down (0.04) | act_none (0.00) / act_defend_shield_left_1h_passive_down (0.04) |
| field-foot-shield-still | testclient2 | defender right | act_none (0.00) / act_defend_shield_right_1h_passive_down (0.05) | act_none (0.00) / act_defend_shield_right_1h_passive_down (0.04) |
| field-foot-shield-still | testclient2 | defender release | act_none (0.00) / act_none (0.35) | act_none (0.00) / act_none (0.33) |
| field-foot-shield-still | testclient2 | defender contact reaction | ch1 act_defend_shield_left_1h_active_down (0.08, -0 ms) | ch1 act_defend_shield_left_1h_active_down (0.09, +0 ms) |
| field-foot-shield-still | testclient2 | attacker left | act_none (0.95) / act_none (0.00) | act_none (0.00) / act_none (0.00) |
| field-foot-shield-still | testclient2 | attacker right | act_horse_stand_1 (0.05) / act_none (0.00) | act_horse_stand_4 (0.22) / act_none (0.00) |
| field-foot-shield-still | testclient2 | attacker release | act_horse_stand_1 (0.14) / act_none (0.00) | act_horse_stand_4 (0.31) / act_none (0.00) |
| field-foot-shield-still | testclient2 | attacker contact reaction | ch1 act_quick_blocked_slash_horseback_right (0.62, -0 ms) | ch1 act_quick_blocked_slash_horseback_right (0.61, +0 ms) |
| field-foot-shield-moving | testclient | defender left | act_none (0.00) / act_defend_shield_left_1h_passive_down (0.04) | act_none (0.00) / act_defend_shield_left_1h_passive_down (0.05) |
| field-foot-shield-moving | testclient | defender right | act_none (0.00) / act_defend_shield_right_1h_passive_down (0.04) | act_none (0.00) / act_defend_shield_right_1h_passive_down (0.04) |
| field-foot-shield-moving | testclient | defender release | act_none (0.00) / act_none (0.26) | act_none (0.00) / act_none (0.26) |
| field-foot-shield-moving | testclient | defender contact reaction | ch1 act_defend_shield_left_1h_active_down (0.17, +83 ms) | ch1 act_defend_shield_left_1h_active_down (0.17, +84 ms) |
| field-foot-shield-moving | testclient | attacker left | act_horse_stand_3 (0.86) / act_none (0.00) | act_horse_stand_1 (0.04) / act_none (0.00) |
| field-foot-shield-moving | testclient | attacker right | act_none (0.00) / act_none (0.00) | act_horse_stand_1 (0.31) / act_none (0.00) |
| field-foot-shield-moving | testclient | attacker release | act_horse_stand_2 (0.13) / act_none (0.00) | act_horse_stand_1 (0.50) / act_none (0.00) |
| field-foot-shield-moving | testclient | attacker contact reaction | ch1 act_quick_blocked_slash_horseback_right (0.56, +83 ms) | ch1 act_quick_blocked_slash_horseback_right (0.56, +84 ms) |
| field-foot-shield-moving | testclient2 | defender left | act_none (0.00) / act_defend_shield_left_1h_passive_down (0.04) | act_none (0.00) / act_defend_shield_left_1h_passive_down (0.04) |
| field-foot-shield-moving | testclient2 | defender right | act_none (0.00) / act_defend_shield_right_1h_passive_down (0.04) | act_none (0.00) / act_defend_shield_right_1h_passive_down (0.04) |
| field-foot-shield-moving | testclient2 | defender release | act_none (0.00) / act_none (0.35) | act_none (0.00) / act_none (0.35) |
| field-foot-shield-moving | testclient2 | defender contact reaction | ch1 act_defend_shield_left_1h_active_down (0.08, +1 ms) | ch1 act_defend_shield_left_1h_active_down (0.08, +1 ms) |
| field-foot-shield-moving | testclient2 | attacker left | act_horse_stand_4 (0.87) / act_none (0.00) | act_horse_stand_4 (0.04) / act_none (0.00) |
| field-foot-shield-moving | testclient2 | attacker right | act_none (0.00) / act_none (0.00) | act_horse_stand_4 (0.31) / act_none (0.00) |
| field-foot-shield-moving | testclient2 | attacker release | act_horse_stand_3 (0.03) / act_none (0.00) | act_horse_stand_4 (0.41) / act_none (0.00) |
| field-foot-shield-moving | testclient2 | attacker contact reaction | ch1 act_quick_blocked_slash_horseback_right (0.56, +1 ms) | ch1 act_quick_blocked_slash_horseback_right (0.56, +1 ms) |
| field-foot-weapon-still | testclient | defender left | act_none (0.00) / act_defend_left_1h_passive (0.05) | act_none (0.00) / act_defend_left_1h_passive (0.05) |
| field-foot-weapon-still | testclient | defender right | act_none (0.00) / act_defend_right_1h_passive (0.05) | act_none (0.00) / act_defend_right_1h_passive (0.06) |
| field-foot-weapon-still | testclient | defender release | act_none (0.00) / act_none (0.26) | act_none (0.00) / act_none (0.27) |
| field-foot-weapon-still | testclient | defender contact reaction | ch1 act_defend_left_1h_parry_light (0.16, +83 ms) | ch1 act_defend_left_1h_parry_light (0.16, +84 ms) |
| field-foot-weapon-still | testclient | attacker left | act_horse_stand_2 (0.30) / act_none (0.00) | act_horse_stand_1 (0.66) / act_none (0.00) |
| field-foot-weapon-still | testclient | attacker right | act_horse_stand_2 (0.62) / act_none (0.00) | act_none (0.94) / act_none (0.00) |
| field-foot-weapon-still | testclient | attacker release | act_horse_stand_2 (0.81) / act_none (0.00) | act_none (0.00) / act_none (0.00) |
| field-foot-weapon-still | testclient | attacker contact reaction | ch1 act_quick_blocked_slash_horseback_right (0.61, +83 ms) | ch1 act_quick_blocked_slash_horseback_right (0.61, +84 ms) |
| field-foot-weapon-still | testclient | attacker open hit reaction | ch1 act_quick_blocked_slash_horseback_right (0.59, +68 ms) | ch1 act_quick_blocked_slash_horseback_right (0.59, +68 ms) |
| field-foot-weapon-still | testclient2 | defender left | act_none (0.00) / act_defend_left_1h_passive (0.06) | act_none (0.00) / act_defend_left_1h_passive (0.05) |
| field-foot-weapon-still | testclient2 | defender right | act_none (0.00) / act_defend_right_1h_passive (0.05) | act_none (0.00) / act_defend_right_1h_passive (0.05) |
| field-foot-weapon-still | testclient2 | defender release | act_none (0.00) / act_none (0.32) | act_none (0.00) / act_none (0.45) |
| field-foot-weapon-still | testclient2 | defender contact reaction | ch1 act_defend_left_1h_parry_light (0.08, -0 ms) | ch1 act_defend_left_1h_parry_light (0.08, -0 ms) |
| field-foot-weapon-still | testclient2 | attacker left | act_horse_stand_3 (0.28) / act_none (0.00) | act_horse_stand_4 (0.66) / act_none (0.00) |
| field-foot-weapon-still | testclient2 | attacker right | act_horse_stand_3 (0.57) / act_none (0.00) | act_horse_stand_4 (0.94) / act_none (0.00) |
| field-foot-weapon-still | testclient2 | attacker release | act_horse_stand_3 (0.64) / act_none (0.00) | act_none (0.00) / act_none (0.00) |
| field-foot-weapon-still | testclient2 | attacker contact reaction | ch1 act_quick_blocked_slash_horseback_right (0.60, -0 ms) | ch1 act_quick_blocked_slash_horseback_right (0.60, -0 ms) |
| field-foot-weapon-still | testclient2 | attacker open hit reaction | ch1 act_quick_blocked_slash_horseback_right (0.58, +15 ms) | ch1 act_quick_blocked_slash_horseback_right (0.58, +19 ms) |
| field-foot-weapon-moving | testclient | defender left | act_none (0.00) / act_defend_left_1h_passive (0.05) | act_none (0.00) / act_defend_left_1h_passive (0.05) |
| field-foot-weapon-moving | testclient | defender right | act_none (0.00) / act_defend_right_1h_passive (0.05) | act_none (0.00) / act_defend_right_1h_passive (0.05) |
| field-foot-weapon-moving | testclient | defender release | act_none (0.00) / act_none (0.26) | act_none (0.00) / act_none (0.26) |
| field-foot-weapon-moving | testclient | defender contact reaction | ch1 act_defend_left_1h_parry_light (0.16, +78 ms) | ch1 act_defend_left_1h_parry_light (0.16, +75 ms) |
| field-foot-weapon-moving | testclient | attacker left | act_none (0.00) / act_none (0.00) | act_horse_stand_1 (0.21) / act_none (0.00) |
| field-foot-weapon-moving | testclient | attacker right | act_horse_stand_2 (0.11) / act_none (0.00) | act_horse_stand_1 (0.50) / act_none (0.00) |
| field-foot-weapon-moving | testclient | attacker release | act_horse_stand_2 (0.32) / act_none (0.00) | act_horse_stand_1 (0.69) / act_none (0.00) |
| field-foot-weapon-moving | testclient | attacker contact reaction | ch1 act_quick_blocked_slash_horseback_right (0.56, +45 ms) | ch1 act_quick_blocked_slash_horseback_right (0.56, +75 ms) |
| field-foot-weapon-moving | testclient2 | defender left | act_none (0.00) / act_defend_left_1h_passive (0.05) | act_none (0.00) / act_defend_left_1h_passive (0.06) |
| field-foot-weapon-moving | testclient2 | defender right | act_none (0.00) / act_defend_right_1h_passive (0.05) | act_none (0.00) / act_defend_right_1h_passive (0.05) |
| field-foot-weapon-moving | testclient2 | defender release | act_none (0.00) / act_none (0.43) | act_none (0.00) / act_none (0.46) |
| field-foot-weapon-moving | testclient2 | defender contact reaction | ch1 act_defend_left_1h_parry_light (0.08, +0 ms) | ch1 act_defend_left_1h_parry_light (0.08, +0 ms) |
| field-foot-weapon-moving | testclient2 | attacker left | act_none (0.00) / act_none (0.00) | act_horse_stand_3 (0.22) / act_ready_slash_horseback_right (0.02) |
| field-foot-weapon-moving | testclient2 | attacker right | act_horse_stand_1 (0.11) / act_none (0.00) | act_horse_stand_3 (0.50) / act_none (0.00) |
| field-foot-weapon-moving | testclient2 | attacker release | act_horse_stand_1 (0.20) / act_none (0.00) | act_horse_stand_3 (0.61) / act_none (0.00) |
| field-foot-weapon-moving | testclient2 | attacker contact reaction | ch1 act_quick_blocked_slash_horseback_right (0.56, +0 ms) | ch1 act_quick_blocked_slash_horseback_right (0.56, +0 ms) |
| arena-shield-still | testclient | defender left | act_none (0.00) / act_defend_shield_left_1h_passive_down (0.04) | act_none (0.00) / act_defend_shield_left_1h_passive_down (0.04) |
| arena-shield-still | testclient | defender right | act_none (0.00) / act_defend_shield_right_1h_passive_down (0.04) | act_none (0.00) / act_defend_shield_right_1h_passive_down (0.05) |
| arena-shield-still | testclient | defender release | act_none (0.00) / act_none (0.27) | act_none (0.00) / act_none (0.26) |
| arena-shield-still | testclient | defender contact reaction | ch1 act_defend_shield_left_1h_active_down (0.17, +77 ms) | ch1 act_defend_shield_left_1h_active_down (0.17, +76 ms) |
| arena-shield-still | testclient | attacker left | act_none (0.00) / act_none (0.00) | act_none (0.00) / act_none (0.00) |
| arena-shield-still | testclient | attacker right | act_none (0.00) / act_none (0.00) | act_none (0.00) / act_none (0.00) |
| arena-shield-still | testclient | attacker release | act_none (0.00) / act_none (0.00) | act_none (0.00) / act_none (0.00) |
| arena-shield-still | testclient | attacker contact reaction | ch1 act_quick_blocked_slashright_1h (0.54, +77 ms) | ch1 act_quick_blocked_slashright_1h (0.53, +76 ms) |
| arena-shield-still | testclient2 | defender left | act_none (0.00) / act_defend_shield_left_1h_passive_down (0.05) | act_none (0.00) / act_defend_shield_left_1h_passive_down (0.04) |
| arena-shield-still | testclient2 | defender right | act_none (0.00) / act_defend_shield_right_1h_passive_down (0.04) | act_none (0.00) / act_defend_shield_right_1h_passive_down (0.04) |
| arena-shield-still | testclient2 | defender release | act_none (0.00) / act_none (0.35) | act_none (0.00) / act_none (0.25) |
| arena-shield-still | testclient2 | defender contact reaction | ch1 act_defend_shield_left_1h_active_down (0.08, +2 ms) | ch1 act_defend_shield_left_1h_active_down (0.08, +0 ms) |
| arena-shield-still | testclient2 | attacker left | act_none (0.00) / act_none (0.00) | act_none (0.00) / act_none (0.00) |
| arena-shield-still | testclient2 | attacker right | act_none (0.00) / act_none (0.00) | act_none (0.00) / act_none (0.00) |
| arena-shield-still | testclient2 | attacker release | act_none (0.00) / act_none (0.00) | act_none (0.00) / act_none (0.00) |
| arena-shield-still | testclient2 | attacker contact reaction | ch1 act_quick_blocked_slashright_1h (0.54, +2 ms) | ch1 act_quick_blocked_slashright_1h (0.52, +0 ms) |
| arena-shield-moving | testclient | defender Unconscious | act_fall_right_front_alt (0.00) / act_none (0.00) (1119 ms) | act_fall_right_front (0.00) / act_none (0.00) (1116 ms) |
| arena-shield-moving | testclient | defender left | act_none (0.00) / act_defend_shield_left_1h_passive_down (0.04) | act_none (0.00) / act_defend_shield_left_1h_passive_down (0.04) |
| arena-shield-moving | testclient | defender right | act_none (0.00) / act_defend_shield_right_1h_passive_down (0.05) | act_none (0.00) / act_defend_shield_right_1h_passive_down (0.04) |
| arena-shield-moving | testclient | defender release | act_none (0.00) / act_none (0.27) | act_none (0.00) / act_none (0.26) |
| arena-shield-moving | testclient | defender contact reaction | ch1 act_defend_shield_left_1h_active_down (0.17, +88 ms) | ch1 act_defend_shield_left_1h_active_down (0.17, +67 ms) |
| arena-shield-moving | testclient | attacker left | act_none (0.00) / act_none (0.00) | act_none (0.00) / act_none (0.00) |
| arena-shield-moving | testclient | attacker right | act_none (0.00) / act_none (0.00) | act_none (0.00) / act_none (0.00) |
| arena-shield-moving | testclient | attacker release | act_none (0.00) / act_none (0.00) | act_none (0.00) / act_none (0.00) |
| arena-shield-moving | testclient | attacker contact reaction | ch1 act_quick_blocked_slashright_1h (0.56, +57 ms) | ch1 act_quick_blocked_slashright_1h (0.56, +67 ms) |
| arena-shield-moving | testclient2 | defender Unconscious | act_fall_right_front_alt (0.00) / act_none (0.00) (1087 ms) | act_fall_right_front_alt (0.00) / act_none (0.00) (1082 ms) |
| arena-shield-moving | testclient2 | defender left | act_none (0.00) / act_defend_shield_left_1h_passive_down (0.05) | act_none (0.00) / act_defend_shield_left_1h_passive_down (0.05) |
| arena-shield-moving | testclient2 | defender right | act_none (0.00) / act_defend_shield_right_1h_passive_down (0.04) | act_none (0.00) / act_defend_shield_right_1h_passive_down (0.04) |
| arena-shield-moving | testclient2 | defender release | act_none (0.00) / act_none (0.27) | act_none (0.00) / act_none (0.26) |
| arena-shield-moving | testclient2 | defender contact reaction | ch1 act_defend_shield_left_1h_active_down (0.08, +0 ms) | ch1 act_defend_shield_left_1h_active_down (0.08, +0 ms) |
| arena-shield-moving | testclient2 | attacker left | act_none (0.00) / act_none (0.00) | act_none (0.00) / act_none (0.00) |
| arena-shield-moving | testclient2 | attacker right | act_none (0.00) / act_none (0.00) | act_none (0.00) / act_none (0.00) |
| arena-shield-moving | testclient2 | attacker release | act_none (0.00) / act_none (0.00) | act_none (0.00) / act_none (0.00) |
| arena-shield-moving | testclient2 | attacker contact reaction | ch1 act_quick_blocked_slashright_1h (0.55, +0 ms) | ch1 act_quick_blocked_slashright_1h (0.55, +0 ms) |

## AgentActionPacket traffic

| Case | Client | Send messages/s | Send bytes/s | Receive messages/s | Receive bytes/s | Raw settled guard entries | Pose-only entries | Guard channel bytes |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| field-mounted-shield-still | testclient | 2.27 / 2.13 | 202.7 / 185.9 | 0.91 / 0.85 | 73.7 / 72.5 | 0 / 0 | 0 / 0 | 0 / 0 |
| field-mounted-shield-still | testclient2 | 0.88 / 0.83 | 71.3 / 70.4 | 2.19 / 2.06 | 196.1 / 180.5 | 0 / 0 | 0 / 0 | 0 / 0 |
| field-mounted-shield-moving | testclient | 2.39 / 1.96 | 207.0 / 166.4 | 0.96 / 0.79 | 79.5 / 67.0 | 0 / 0 | 0 / 0 | 0 / 0 |
| field-mounted-shield-moving | testclient2 | 0.95 / 0.79 | 79.5 / 67.0 | 2.39 / 1.96 | 207.0 / 166.4 | 0 / 0 | 0 / 0 | 0 / 0 |
| field-mounted-weapon-still | testclient | 1.74 / 1.95 | 150.9 / 165.0 | 1.16 / 1.30 | 93.7 / 109.3 | 0 / 0 | 0 / 0 | 0 / 0 |
| field-mounted-weapon-still | testclient2 | 1.16 / 1.30 | 93.7 / 109.3 | 1.74 / 1.95 | 150.9 / 165.0 | 0 / 0 | 0 / 0 | 0 / 0 |
| field-mounted-weapon-moving | testclient | 2.23 / 2.28 | 190.6 / 189.9 | 0.89 / 0.91 | 74.3 / 77.7 | 0 / 0 | 0 / 0 | 0 / 0 |
| field-mounted-weapon-moving | testclient2 | 0.88 / 0.91 | 73.6 / 77.7 | 2.21 / 2.28 | 188.7 / 189.9 | 0 / 0 | 0 / 0 | 0 / 0 |
| field-foot-shield-still | testclient | 0.36 / 0.35 | 30.1 / 28.8 | 0.08 / 0.08 | 6.7 / 7.0 | 0 / 0 | 0 / 0 | 0 / 0 |
| field-foot-shield-still | testclient2 | 0.08 / 0.08 | 6.7 / 7.0 | 0.36 / 0.35 | 30.1 / 28.8 | 0 / 0 | 0 / 0 | 0 / 0 |
| field-foot-shield-moving | testclient | 1.68 / 1.78 | 140.8 / 145.6 | 0.56 / 0.59 | 45.4 / 50.5 | 0 / 0 | 0 / 0 | 0 / 0 |
| field-foot-shield-moving | testclient2 | 0.56 / 0.60 | 45.4 / 50.8 | 1.68 / 1.79 | 140.9 / 146.5 | 0 / 0 | 0 / 0 | 0 / 0 |
| field-foot-weapon-still | testclient | 1.38 / 1.32 | 115.6 / 108.2 | 0.92 / 0.88 | 76.4 / 73.7 | 0 / 0 | 0 / 0 | 0 / 0 |
| field-foot-weapon-still | testclient2 | 0.92 / 0.88 | 76.3 / 73.3 | 1.37 / 1.31 | 115.5 / 107.7 | 0 / 0 | 0 / 0 | 0 / 0 |
| field-foot-weapon-moving | testclient | 1.94 / 1.76 | 164.8 / 144.2 | 0.55 / 0.59 | 43.9 / 50.0 | 2 / 0 | 2 / 0 | 42 / 0 |
| field-foot-weapon-moving | testclient2 | 0.55 / 0.58 | 43.9 / 49.7 | 1.94 / 1.75 | 164.7 / 143.5 | 0 / 0 | 0 / 0 | 0 / 0 |
| arena-shield-still | testclient | 0.21 / 0.28 | 17.3 / 23.2 | 0.09 / 0.12 | 7.0 / 9.4 | 0 / 0 | 0 / 0 | 0 / 0 |
| arena-shield-still | testclient2 | 0.09 / 0.12 | 7.0 / 9.4 | 0.21 / 0.28 | 17.2 / 23.2 | 0 / 0 | 0 / 0 | 0 / 0 |
| arena-shield-moving | testclient | 1.20 / 1.33 | 91.3 / 101.4 | 3.10 / 3.44 | 255.7 / 285.1 | 0 / 0 | 0 / 0 | 0 / 0 |
| arena-shield-moving | testclient2 | 3.20 / 3.44 | 264.2 / 284.7 | 1.24 / 1.33 | 94.3 / 101.3 | 0 / 0 | 0 / 0 | 0 / 0 |

## Differences that need investigation

- Before field-mounted-shield-still testclient2: The settled Left hold has a sample gap over 150 ms or no samples.
- After field-mounted-shield-still testclient2: The settled Left hold has a sample gap over 150 ms or no samples.
- field-mounted-shield-still testclient defender left animation differs.
- field-mounted-shield-still testclient defender right animation differs.
- field-mounted-shield-still testclient defender release animation differs.
- field-mounted-shield-still testclient attacker left animation differs.
- field-mounted-shield-still testclient attacker right animation differs.
- field-mounted-shield-still testclient attacker release animation differs.
- field-mounted-shield-still testclient2 attacker left animation differs.
- field-mounted-shield-moving testclient defender left animation differs.
- field-mounted-shield-moving testclient attacker left animation differs.
- field-mounted-shield-moving testclient attacker right animation differs.
- field-mounted-shield-moving testclient attacker release animation differs.
- field-mounted-shield-moving testclient2 guard transitions differ. ['Left', 'None', 'Left', 'None', 'Right', 'None', 'Right', 'None', 'Right', 'None', 'Right', 'None', 'Right', 'None', 'Right', 'None'] vs ['Left', 'None', 'Right', 'None', 'Right', 'None', 'Right', 'None', 'Right', 'None', 'Right', 'None', 'Right', 'None', 'Right', 'None', 'Right', 'None', 'Right', 'None', 'Right', 'None', 'Right', 'None', 'Right', 'None', 'Right', 'None']
- field-mounted-shield-moving testclient2 attacker left animation differs.
- field-mounted-shield-moving testclient2 attacker release animation differs.
- field-mounted-weapon-still testclient attacker left animation differs.
- field-mounted-weapon-still testclient attacker right animation differs.
- field-mounted-weapon-still testclient attacker release animation differs.
- field-mounted-weapon-still testclient2 attacker left animation differs.
- field-mounted-weapon-still testclient2 attacker right animation differs.
- field-mounted-weapon-still testclient2 attacker release animation differs.
- field-mounted-weapon-moving testclient attacker left animation differs.
- field-mounted-weapon-moving testclient attacker right animation differs.
- field-mounted-weapon-moving testclient attacker release animation differs.
- field-mounted-weapon-moving testclient2 guard transitions differ. ['Left', 'None', 'Left', 'None', 'Right', 'None', 'Right', 'None', 'Right', 'None', 'Right', 'None', 'Right', 'None', 'Right', 'None', 'Right', 'None', 'Right', 'None'] vs ['Left', 'None', 'Left', 'None', 'Right', 'None', 'Right', 'None', 'Right', 'None', 'Right', 'None', 'Right', 'None', 'Right', 'None', 'Right', 'None', 'Right', 'None', 'Right', 'None']
- field-mounted-weapon-moving testclient2 attacker left animation differs.
- field-mounted-weapon-moving testclient2 attacker right animation differs.
- field-mounted-weapon-moving testclient2 attacker release animation differs.
- field-foot-shield-still testclient attacker right animation differs.
- field-foot-shield-still testclient attacker release animation differs.
- field-foot-shield-still testclient2 attacker right animation differs.
- field-foot-shield-still testclient2 attacker release animation differs.
- After field-foot-shield-moving contact occurred at defender speed 0.00 m/s.
- field-foot-shield-moving testclient attacker left animation differs.
- field-foot-shield-moving testclient attacker right animation differs.
- field-foot-shield-moving testclient attacker release animation differs.
- field-foot-shield-moving testclient2 attacker left animation differs.
- field-foot-shield-moving testclient2 attacker right animation differs.
- field-foot-shield-moving testclient2 attacker release animation differs.
- Before field-foot-weapon-still open hit: StrikeAgent, blocked=True, 0.0 HP.
- After field-foot-weapon-still open hit: StrikeAgent, blocked=True, 0.0 HP.
- field-foot-weapon-still testclient has a missing defender reaction for open hit.
- field-foot-weapon-still testclient attacker left animation differs.
- field-foot-weapon-still testclient attacker right animation differs.
- field-foot-weapon-still testclient attacker release animation differs.
- field-foot-weapon-still testclient2 has a missing defender reaction for open hit.
- field-foot-weapon-still testclient2 attacker left animation differs.
- field-foot-weapon-still testclient2 attacker right animation differs.
- field-foot-weapon-still testclient2 attacker release animation differs.
- field-foot-weapon-moving testclient attacker left animation differs.
- field-foot-weapon-moving testclient attacker right animation differs.
- field-foot-weapon-moving testclient attacker release animation differs.
- field-foot-weapon-moving testclient2 attacker left animation differs.
- field-foot-weapon-moving testclient2 attacker right animation differs.
- field-foot-weapon-moving testclient2 attacker release animation differs.
- arena-shield-moving testclient terminal actions differ.
