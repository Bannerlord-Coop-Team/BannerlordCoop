# Morale panic across two clients

Development `b127b6a7` and PR `6d86a46e` used the same Danustica save and reinforced Looters encounter. Both clients saw Victory in each run. The late joiner received an ordinary regroup and returned to the campaign after selecting Done.

The native panic and local formation clear each ran once per client. Formation traffic was measured in the panic window. The byte counts are serialized message sizes.

| Measure | Development | PR |
| --- | ---: | ---: |
| Native panic callbacks (authority / observer) | 1 / 1 | 1 / 1 |
| Local formation clears (authority / observer) | 1 / 1 | 1 / 1 |
| Authority clear after native panic | 7.86 ms | 9.33 ms |
| Authority `NetworkBattleAgentFormations` traffic | 1 message, 0.04/s, 75 bytes (23.0 s window) | 0 messages, 0.00/s, 0 bytes (23.3 s window) |
| Observer clear after native panic | 7.49 ms | 7.49 ms |
| Observer `NetworkBattleAgentFormations` traffic | 1 message, 0.04/s, 75 bytes (22.8 s window) | 0 messages, 0.00/s, 0 bytes (23.1 s window) |
| Panic messages received for the selected looter | 1 | 1 |
| Formation-clear entries received for the selected looter | 1 | 0 |

Animation channels 0 and 1 are aligned to the local native panic. Values show action name, progress, and actual sample time. The timing tolerance is 50 ms.

| Client | Time from panic | Development | PR | Within tolerance and same actions |
| --- | ---: | --- | --- | --- |
| Authority | -250 ms | `act_none` 0.00 / `act_none` 0.00 (-242 ms) | `act_none` 0.00 / `act_none` 0.00 (-244 ms) | Yes |
| Authority | +0 ms | `act_none` 0.00 / `act_none` 0.00 (+9 ms) | `act_none` 0.00 / `act_none` 0.00 (+11 ms) | Yes |
| Authority | +50 ms | `act_none` 0.00 / `act_none` 0.00 (+58 ms) | `act_none` 0.00 / `act_none` 0.00 (+56 ms) | Yes |
| Authority | +250 ms | `act_none` 0.00 / `act_none` 0.00 (+258 ms) | `act_none` 0.00 / `act_none` 0.00 (+256 ms) | Yes |
| Authority | +500 ms | `act_none` 0.00 / `act_none` 0.00 (+491 ms) | `act_none` 0.00 / `act_none` 0.00 (+490 ms) | Yes |
| Authority | +1000 ms | `act_none` 0.00 / `act_none` 0.00 (+991 ms) | `act_none` 0.00 / `act_none` 0.00 (+989 ms) | Yes |
| Authority | Recorded reactions for selected looter | None | None | |
| Observer | -250 ms | `act_none` 0.00 / `act_none` 0.00 (-241 ms) | `act_none` 0.00 / `act_none` 0.00 (-236 ms) | Yes |
| Observer | +0 ms | `act_none` 0.00 / `act_none` 0.00 (-4 ms) | `act_none` 0.00 / `act_none` 0.00 (-2 ms) | Yes |
| Observer | +50 ms | `act_none` 0.00 / `act_none` 0.00 (+65 ms) | `act_none` 0.00 / `act_none` 0.00 (+65 ms) | Yes |
| Observer | +250 ms | `act_none` 0.00 / `act_none` 0.00 (+266 ms) | `act_none` 0.00 / `act_none` 0.00 (+235 ms) | Yes |
| Observer | +500 ms | `act_none` 0.00 / `act_none` 0.00 (+505 ms) | `act_none` 0.00 / `act_none` 0.00 (+504 ms) | Yes |
| Observer | +1000 ms | `act_none` 0.00 / `act_none` 0.00 (+1010 ms) | `act_none` 0.00 / `act_none` 0.00 (+1012 ms) | Yes |
| Observer | Recorded reactions for selected looter | None | None | |
