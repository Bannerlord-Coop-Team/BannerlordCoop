# Guard comparison with the mounted-reaction fix

Both legs passed on December 9, 2026 using the same save and evidence commands. BEFORE ran development at b127b6a7b7c8 with the evidence overlay. AFTER ran PR #5058 at 444c63a340d6 with the same overlay.

All five mounted strikes produced the same blocked-swing clip on both builds. The observer cleared the clip after the owner in every case. The largest increase in observer lag was 29.3 ms, within the 180 ms tolerance.

## Mounted blocked swings

Times are in milliseconds. Observer lag runs from the owner's action clear to the observer's action clear.

| Exchange | Strike | Reaction on both builds | Contact to owner clear, before / after | Contact to observer clear, before / after | Observer lag, before / after |
| --- | --- | --- | ---: | ---: | ---: |
| Shield, stationary | block | `act_quick_blocked_slash_horseback_right` | 120.3 / 126.7 | 193.0 / 187.9 | 72.7 / 61.2 |
| Shield, moving | block | `act_quick_blocked_slash_horseback_right` | 177.3 / 173.8 | 243.9 / 237.2 | 66.6 / 63.4 |
| Weapon, stationary | block | `act_quick_blocked_slash_horseback_right` | 166.4 / 166.5 | 209.7 / 239.0 | 43.3 / 72.6 |
| Weapon, stationary | right-block | `act_quick_blocked_slash_horseback_left` | 166.7 / 166.2 | 242.6 / 238.7 | 75.9 / 72.5 |
| Weapon, moving | block | `act_quick_blocked_slash_horseback_right` | 166.6 / 166.6 | 242.4 / 239.5 | 75.9 / 73.0 |

## Shield captures

| Exchange | Before | After |
| --- | --- | --- |
| Field shield, striking client | [Screenshot](field-shield-before.png) · [Video](field-shield-before.mp4) | [Screenshot](field-shield-after.png) · [Video](field-shield-after.mp4) |
| Field shield, defender | [Screenshot](field-shield-before-defender.png) | [Screenshot](field-shield-after-defender.png) |
| Danustica arena shield, striking client | [Screenshot](danustica-arena-before.png) · [Video](danustica-arena-before.mp4) | [Screenshot](danustica-arena-after.png) · [Video](danustica-arena-after.mp4) |

The earlier [guard benchmark](../guard-comparison.md) records the settled-pose packet and byte counts.
