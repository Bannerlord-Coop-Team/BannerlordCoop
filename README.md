# Battle animation trace evidence for #5053

The live functional check used one rendered client and a dedicated server. The client hosted the deserter battle near Danustica and traced eight opposing AI agents it owned. The trace captured 71.87 seconds of deployment and combat.

| Measurement | Result |
| --- | ---: |
| Selected opposing AI agents | 8 |
| Animation samples with both channels and stance | 8,604 |
| Native reactions involving selected agents | 12 |
| Selected action entries with serialized channel bytes | 161 |
| Action packets serialized by the client | 173 |
| Total action packet payload | 28,695 bytes |

The reactions consisted of eight strikes, three blocks and one kill. At 69.730 seconds a selected Looter took a 60-damage strike. Each sample records the action index, name, type and progress for both channels, plus crouch, walk and mounted state.

| Channel | Field bytes for selected agents | On-foot locomotion field bytes across the trace | Locomotion fields |
| --- | ---: | ---: | ---: |
| 0 | 1,830 | 252 | 14 |
| 1 | 2,859 | 0 | 0 |

The total payload covers all serialized action packets. The selected-agent and locomotion columns count their respective protobuf fields within that payload.

![Danustica field battle at deployment](screenshots/deserter-battle.png)

*Deployment view immediately before combat.*

Source commit `8f67e0cf6ccc0f47d5715d45072a850b1073e83e`  
Trace SHA-256 `623fc92f404fedb125cf27adfcc2bd53f88bd2c215f50f39bcbd76e875f44ba4`