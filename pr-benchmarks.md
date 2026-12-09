## How was this tested?

The same looters_1 field deaths on development 09b98ea9d37c and this PR 9cb6ea6f513c.
The battle host owned the victims. Both clients took turns attacking and observing.
The observer is paired with the victim owner in each run. Development already replayed a different reaction for the nonhost wound and one host headshot. The wound difference was identical after the change.
Ragdoll onset uses a 100 ms tolerance between the owner and observer on the candidate and across runs for the same reaction on the same client.
The action progress tolerance is 0.20 at native removal for the same action.
Paired entries show before / after.

| Case | View | Victim ch 0 | Victim ch 1 | Attacker ch 0 | Attacker ch 1 | Native death reaction | Ragdoll onset ms |
| --- | --- | --- | --- | --- | --- | --- | --- |
| nonhost-headshot | testclient | act_fall_hard_chest_front (0.00) | act_none (0.00) | act_none (0.00) | act_none (0.00) | act_fall_hard_chest_front | 622 / 587 |
| nonhost-headshot | testclient2 | act_fall_hard_chest_front (0.00) | act_none (0.00) | act_none (0.00) | act_none (0.00) | act_fall_hard_chest_front | 568 / 577 |
| nonhost-horse | testclient | act_horse_fall_right (0.00) | act_none (0.00) | act_none (0.00) | act_none (0.00) | act_horse_fall_right | 604 / 614 |
| nonhost-horse | testclient2 | act_horse_fall_right (0.00) | act_none (0.00) | act_none (0.00) | act_none (0.00) | act_horse_fall_right | 590 / 612 |
| nonhost-wounded | testclient | act_fall_hard_chest_front (0.00) | act_none (0.00) | act_none (0.00) | act_none (0.00) | act_fall_hard_chest_front | 514 / 532 |
| nonhost-wounded | testclient2 | act_fall_hard_abdomen_hold_front (0.00) | act_none (0.00) | act_none (0.00) | act_none (0.00) | act_fall_hard_abdomen_hold_front | 466 / 478 |
| observer-headshot | testclient | act_fall_hard_chest_front (0.00) / act_fall_hard_abdomen_hold_front (0.00) | act_none (0.00) | act_none (0.00) | act_none (0.00) | act_fall_hard_chest_front / act_fall_hard_abdomen_hold_front | 585 / 468 |
| observer-headshot | testclient2 | act_fall_hard_abdomen_hold_front (0.00) | act_none (0.00) | act_none (0.00) | act_none (0.00) | act_fall_hard_abdomen_hold_front | 448 / 453 |

| Case | Victim owner | Puppet observer | Reaction and channels | Owner/observer onset gap (ms) |
| --- | --- | --- | --- | --- |
| nonhost-headshot | testclient | testclient2 | matched | 53.8 / 9.7 |
| nonhost-horse | testclient | testclient2 | matched | 14.5 / 1.8 |
| nonhost-wounded | testclient | testclient2 | different | 47.7 / 54.2 |
| observer-headshot | testclient | testclient2 | different / matched | 137.1 / 15.1 |


| Case | View | Casualty | Deaths | Ragdolls | Personal | General | Headshots personal/general | Kills |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| nonhost-headshot | testclient | Killed | 1 / 1 | 1 / 1 | 0 | 1 | 0/1 | 1 |
| nonhost-headshot | testclient2 | Killed | 1 / 1 | 1 / 1 | 1 | 1 | 1/1 | 1 |
| nonhost-horse | testclient | Killed | 1 / 1 | 1 / 1 | 0 | 0 | 0/0 | 1 |
| nonhost-horse | testclient2 | Killed | 1 / 1 | 1 / 1 | 1 | 0 | 1/0 | 1 |
| nonhost-wounded | testclient | Unconscious | 1 / 1 | 1 / 1 | 0 | 1 | 0/0 | 1 |
| nonhost-wounded | testclient2 | Unconscious | 1 / 1 | 1 / 1 | 1 | 1 | 0/0 | 1 |
| observer-headshot | testclient | Killed | 1 / 1 | 1 / 1 | 1 | 1 | 1/1 | 1 |
| observer-headshot | testclient2 | Killed | 1 / 1 | 1 / 1 | 0 | 1 | 0/1 | 1 |

Network counts use serialized bytes per peer before transport headers.

| Case | Direction | All messages/s | All bytes | Death messages/s | Death bytes | Bytes per death | Bytes removed per death |
| --- | --- | --- | --- | --- | --- | --- | --- |
| nonhost-headshot | server sent | 9.4 | 6603 / 6591 | 0 | 0 | 0 | 0 |
| nonhost-headshot | server received | 17.32 / 17.02 | 30399 / 29573 | 0 | 0 | 0 | 0 |
| nonhost-headshot | testclient sent | 29.71 / 42.26 | 176088 / 430951 | 0.04 | 53 / 52 | 53 / 52 | 1 |
| nonhost-headshot | testclient received | 13.09 / 12.95 | 28398 / 27829 | 0 | 0 | 0 | 0 |
| nonhost-headshot | testclient2 sent | 16.95 / 16.71 | 40187 / 39296 | 0 | 0 | 0 | 0 |
| nonhost-headshot | testclient2 received | 25.64 / 38.36 | 164056 / 419560 | 0.04 | 53 / 52 | 53 / 52 | 1 |
| nonhost-horse | server sent | 8.05 / 8.02 | 5475 | 0 | 0 | 0 | 0 |
| nonhost-horse | server received | 17.51 / 17.57 | 30310 / 30520 | 0 | 0 | 0 | 0 |
| nonhost-horse | testclient sent | 33.72 / 48.25 | 192831 / 438793 | 0.04 | 54 / 53 | 54 / 53 | 1 |
| nonhost-horse | testclient received | 12.45 / 12.46 | 27852 / 27960 | 0 | 0 | 0 | 0 |
| nonhost-horse | testclient2 sent | 17.19 / 17.41 | 40299 / 40947 | 0 | 0 | 0 | 0 |
| nonhost-horse | testclient2 received | 28.96 / 43.54 | 180390 / 426593 | 0.04 | 54 / 53 | 54 / 53 | 1 |
| nonhost-wounded | server sent | 9.33 | 6509 / 6401 | 0 | 0 | 0 | 0 |
| nonhost-wounded | server received | 17.71 / 17.4 | 31241 / 30191 | 0 | 0 | 0 | 0 |
| nonhost-wounded | testclient sent | 36.56 / 46.88 | 204314 / 399633 | 0.04 | 57 / 56 | 57 / 56 | 1 |
| nonhost-wounded | testclient received | 13.11 / 13.01 | 28794 / 27970 | 0 | 0 | 0 | 0 |
| nonhost-wounded | testclient2 sent | 17.26 / 16.84 | 41224 / 39494 | 0 | 0 | 0 | 0 |
| nonhost-wounded | testclient2 received | 32.22 / 42.33 | 191906 / 385407 | 0.04 | 57 / 56 | 57 / 56 | 1 |
| observer-headshot | server sent | 9.4 / 9.38 | 6766 / 6496 | 0 | 0 | 0 | 0 |
| observer-headshot | server received | 17.27 / 17.71 | 31027 / 30537 | 0 | 0 | 0 | 0 |
| observer-headshot | testclient sent | 30.34 / 44.72 | 185312 / 401102 | 0.04 | 53 / 52 | 53 / 52 | 1 |
| observer-headshot | testclient received | 13.01 / 13.16 | 29135 / 28131 | 0 | 0 | 0 | 0 |
| observer-headshot | testclient2 sent | 16.87 / 17.14 | 41115 / 39842 | 0 | 0 | 0 | 0 |
| observer-headshot | testclient2 received | 26.2 / 40.34 | 172861 / 388327 | 0.04 | 53 / 52 | 53 / 52 | 1 |

The replacement presence flag uses two protobuf bytes when set and zero when absent.

| Case | Score-hit reports | Hit reward reports | Upgrade reports | Casualty reports |
| --- | --- | --- | --- | --- |
| nonhost-headshot | 1 | 1 | 1 | 1 |
| nonhost-horse | 0 | 0 | 0 | 0 |
| nonhost-wounded | 1 | 1 | 0 | 1 |
| observer-headshot | 1 | 1 | 1 | 1 |
