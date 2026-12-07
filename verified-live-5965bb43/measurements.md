# Morale panic in a reinforced Looters battle

BEFORE uses development `b127b6a7` with evidence head `7bc39fac631f823805f37c2f9780a107bcbc3d22`. AFTER uses PR commit `5965bb4341` with evidence head `ac2a9ecb054da8fa0a27b4e9e54676541ccc0996`. Both runs use the Danustica save and the same battle debug commands. BEFORE uses the original USB drive and AFTER uses the NVMe mirror with sequential client startup.

Both clients saw the selected looter leave formation 0 and reach formation -1. The late joiner saw a separate mid-battle regroup, received Victory, and returned to the campaign after selecting Done. The focused Release regression also checks that a pending Ranged regroup reaches the puppet before panic and that an independent clear still replicates.

| Measure | BEFORE | AFTER |
| --- | ---: | ---: |
| Native panic callbacks per client | 1 | 1 |
| Local formation clears per client | 1 | 1 |
| Authority clear after panic | 7.86 ms | 8.53 ms |
| Observer clear after panic | 7.49 ms | 8.53 ms |
| Authority formation messages sent (count / rate / bytes) | 1 / 0.044/s / 75 B | 0 / 0.000/s / 0 B |
| Observer formation messages received (count / rate / bytes) | 1 / 0.044/s / 75 B | 0 / 0.000/s / 0 B |
| Observer panic messages for selected looter | 1 | 1 |
| Observer clear entries for selected looter | 1 | 0 |

Formation packet figures are serialized message counts and bytes in the benchmark windows. Authority windows were 22.95 s BEFORE and 21.94 s AFTER. Observer windows were 22.80 s BEFORE and 21.86 s AFTER. Each run retained one 28-byte panic message.

The samples are relative to each client's native panic. Actual sample offsets appear in parentheses. Both samples must be within 50 ms of the target and within 50 ms of each other. The largest before/after offset difference was 22.8 ms. No hit, stagger, or death reaction was recorded for the selected looter in either run.

| Client | Sample target | BEFORE, channels 0 / 1 | AFTER, channels 0 / 1 | Match within 50 ms |
| --- | ---: | --- | --- | --- |
| Authority | -250 ms | `act_none` 0.00 / `act_none` 0.00 (-242 ms) | `act_none` 0.00 / `act_none` 0.00 (-241 ms) | Yes |
| Authority | +0 ms | `act_none` 0.00 / `act_none` 0.00 (+9 ms) | `act_none` 0.00 / `act_none` 0.00 (+11 ms) | Yes |
| Authority | +50 ms | `act_none` 0.00 / `act_none` 0.00 (+58 ms) | `act_none` 0.00 / `act_none` 0.00 (+59 ms) | Yes |
| Authority | +250 ms | `act_none` 0.00 / `act_none` 0.00 (+258 ms) | `act_none` 0.00 / `act_none` 0.00 (+259 ms) | Yes |
| Authority | +500 ms | `act_none` 0.00 / `act_none` 0.00 (+491 ms) | `act_none` 0.00 / `act_none` 0.00 (+492 ms) | Yes |
| Authority | +1000 ms | `act_none` 0.00 / `act_none` 0.00 (+991 ms) | `act_none` 0.00 / `act_none` 0.00 (+993 ms) | Yes |
| Observer | -250 ms | `act_none` 0.00 / `act_none` 0.00 (-241 ms) | `act_none` 0.00 / `act_none` 0.00 (-238 ms) | Yes |
| Observer | +0 ms | `act_none` 0.00 / `act_none` 0.00 (-4 ms) | `act_none` 0.00 / `act_none` 0.00 (-4 ms) | Yes |
| Observer | +50 ms | `act_none` 0.00 / `act_none` 0.00 (+65 ms) | `act_none` 0.00 / `act_none` 0.00 (+42 ms) | Yes |
| Observer | +250 ms | `act_none` 0.00 / `act_none` 0.00 (+266 ms) | `act_none` 0.00 / `act_none` 0.00 (+248 ms) | Yes |
| Observer | +500 ms | `act_none` 0.00 / `act_none` 0.00 (+505 ms) | `act_none` 0.00 / `act_none` 0.00 (+493 ms) | Yes |
| Observer | +1000 ms | `act_none` 0.00 / `act_none` 0.00 (+1010 ms) | `act_none` 0.00 / `act_none` 0.00 (+1012 ms) | Yes |

[Selected log lines](key-logs.txt)
