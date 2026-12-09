# Battle animation trace evidence for #5053

A dedicated server and one rendered client opened the deserter battle near Danustica. The client hosted the battle and recorded 8 opposing AI agents it owned across 73.90 seconds of deployment and combat.

| Measurement | Result |
| --- | ---: |
| Selected opposing AI agents | 8 |
| Samples with both animation channels and stance | 8,843 |
| Native reactions involving selected agents | 26 |
| Selected action entries with serialized channel bytes | 267 |
| Action packets serialized by the client | 227 |
| Total action packet payload | 47,352 bytes |

The trace recorded 20 strikes, four blocks and two kills involving the selected agents. At 65.501 seconds, a selected Imperial Recruit took a 39-damage strike. Its channel 1 reaction snapshot reported `act_defend_left_staff_passive` at 0.5 progress. Each animation sample includes the action index, name, type and progress for both channels, plus crouch, walk and mounted state.

| Channel | Field bytes for selected agents | On-foot locomotion field bytes across the trace | Locomotion fields |
| --- | ---: | ---: | ---: |
| 0 | 2,937 | 90 | 5 |
| 1 | 4,757 | 0 | 0 |

The total payload covers all serialized action packets. The selected-agent and locomotion columns count their respective protobuf fields within that payload.

![Danustica field battle at deployment](screenshots/deserter-battle.png)

*Deployment immediately before combat.*

Source commit `bbe5dba1e86db866a00fc3afbf9003a37bb20b24`

Trace SHA-256 `b72e2da943d3db0826ac8f32dde8fce288768f7d4f66299f09f6dbca3847ee6b`
