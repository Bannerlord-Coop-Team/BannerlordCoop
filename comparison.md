# Danustica ladder comparison

Development b127b6a7 and candidate 577f9716 used the same Danustica save and ladder-only assault with two clients. Both runs completed the raise, defender push-back, interrupted two-person raise, and transfer to the observer. The screenshots show the final wall landing on both builds.

The development build's observer missed the speed drop when the second raiser let go. On the candidate, both clients accelerated to 1.414× and then returned to single-raiser speed before the ladder fell back. The operator sent 2.47 versus 0.91 ladder motion messages per second, or 270.44 versus 102.90 B/s. The traffic table includes the state and authority messages.

The first successful join probe measured 0.163 clip progress difference and 0.50° angle difference on the candidate. The progress difference reached 0.011 and the angle difference was 0.64° 155 ms after that probe. The samples remained within tolerance through the rest of the 350 ms window. Both clients reached the same landing states and enabled the same standing points.

Animation counts are before / after.

| Client | Exchange | Raise | Push-back | Wall landing | Ground landing |
| --- | --- | ---: | ---: | ---: | ---: |
| operator | Mid-motion join | 1 / 1 | 0 / 0 | 1 / 1 | 0 / 0 |
| operator | Defender push-back | 0 / 0 | 1 / 1 | 0 / 0 | 1 / 1 |
| operator | Interrupted raise | 1 / 1 | 0 / 0 | 0 / 0 | 1 / 1 |
| operator | Handoff | 1 / 1 | 0 / 0 | 1 / 1 | 0 / 0 |
| observer | Mid-motion join | 1 / 1 | 0 / 0 | 1 / 1 | 0 / 0 |
| observer | Defender push-back | 0 / 0 | 1 / 1 | 0 / 0 | 1 / 1 |
| observer | Interrupted raise | 1 / 1 | 0 / 0 | 0 / 0 | 1 / 1 |
| observer | Handoff | 1 / 1 | 0 / 0 | 1 / 1 | 0 / 0 |

| Build | Event | Client | State | Angle | Enabled standing points |
| --- | --- | --- | --- | ---: | --- |
| Before | raised-after-join | operator | OnWall | -28.79° | 1925 |
| Before | raised-after-join | observer | OnWall | -28.79° | 1925 |
| Before | pushed-to-ground | operator | OnLand | 89.88° | 1925, 1929, 1930 |
| Before | pushed-to-ground | observer | OnLand | 89.88° | 1925, 1929, 1930 |
| Before | interrupted-to-ground | operator | OnLand | 89.40° | 1925, 1929, 1930 |
| Before | interrupted-to-ground | observer | OnLand | 89.46° | 1925, 1929, 1930 |
| Before | raised-after-handoff | operator | OnWall | -28.26° | 1925 |
| Before | raised-after-handoff | observer | OnWall | -28.90° | 1925 |
| After | raised-after-join | operator | OnWall | -29.33° | 1925 |
| After | raised-after-join | observer | OnWall | -29.22° | 1925 |
| After | pushed-to-ground | operator | OnLand | 89.88° | 1925, 1929, 1930 |
| After | pushed-to-ground | observer | OnLand | 89.88° | 1925, 1929, 1930 |
| After | interrupted-to-ground | operator | OnLand | 89.43° | 1925, 1929, 1930 |
| After | interrupted-to-ground | observer | OnLand | 89.71° | 1925, 1929, 1930 |
| After | raised-after-handoff | operator | OnWall | -28.52° | 1925 |
| After | raised-after-handoff | observer | OnWall | -28.98° | 1925 |

| Client | Direction | Message | Before msgs/s | After msgs/s | Before bytes | After bytes | Before B/s | After B/s |
| --- | --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |
| operator | Sent | NetworkSiegeLadderAnimationState | 2.47 | 0.91 | 7780 | 2842 | 270.44 | 102.90 |
| operator | Sent | NetworkSiegeMachineState | 13.70 | 14.52 | 17731 | 18052 | 616.36 | 653.62 |
| operator | Sent | NetworkSiegeMachineAuthority | 13.45 | 14.01 | 14713 | 14830 | 511.45 | 536.96 |
| operator | Sent | NetworkSiegeMachineClaim | 0.00 | 0.00 | 0 | 0 | 0.00 | 0.00 |
| operator | Received | NetworkSiegeLadderAnimationState | 0.73 | 0.22 | 2408 | 709 | 83.71 | 25.67 |
| operator | Received | NetworkSiegeMachineState | 0.07 | 0.11 | 100 | 150 | 3.48 | 5.43 |
| operator | Received | NetworkSiegeMachineAuthority | 0.00 | 0.00 | 0 | 0 | 0.00 | 0.00 |
| operator | Received | NetworkSiegeMachineClaim | 0.03 | 0.04 | 24 | 24 | 0.83 | 0.87 |
| observer | Sent | NetworkSiegeLadderAnimationState | 0.77 | 0.20 | 2735 | 709 | 87.27 | 23.27 |
| observer | Sent | NetworkSiegeMachineState | 0.06 | 0.10 | 100 | 150 | 3.19 | 4.92 |
| observer | Sent | NetworkSiegeMachineAuthority | 0.00 | 0.00 | 0 | 0 | 0.00 | 0.00 |
| observer | Sent | NetworkSiegeMachineClaim | 0.06 | 0.07 | 50 | 163 | 1.60 | 5.35 |
| observer | Received | NetworkSiegeLadderAnimationState | 2.30 | 0.85 | 7888 | 2955 | 251.69 | 97.00 |
| observer | Received | NetworkSiegeMachineState | 12.60 | 13.20 | 17780 | 18101 | 567.32 | 594.20 |
| observer | Received | NetworkSiegeMachineAuthority | 12.38 | 12.74 | 14753 | 14983 | 470.73 | 491.84 |
| observer | Received | NetworkSiegeMachineClaim | 0.00 | 0.00 | 0 | 0 | 0.00 | 0.00 |

| Build | Client | Peak raising speed | Speed increased | Speed decreased | Clip advanced | Reversed |
| --- | --- | ---: | --- | --- | --- | --- |
| Before | operator | 1.414× | yes | yes | yes | yes |
| Before | observer | 1.414× | yes | no | yes | yes |
| After | operator | 1.414× | yes | yes | yes | yes |
| After | observer | 1.414× | yes | yes | yes | yes |

Join and handoff align matching states and clips within 0.35 s. The first join sample and the sustained catch-up are shown separately. After must render the first join pose within 5.0° and reach 0.10 normalized progress agreement within 0.35 s.

| Build | Event | Observer clip | Operator progress | Observer progress | Progress difference | Angle difference | Sample offset | Since first sample |
| --- | --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Before | join first sample | siege_ladder_8m_rise | 0.403 | 0.347 | 0.056 | 5.33° | 0.009 s | 0.000 s |
| Before | join converged | siege_ladder_8m_rise | 0.425 | 0.412 | 0.013 | 1.24° | 0.020 s | 0.149 s |
| Before | handoff | siege_ladder_8m_rise | 0.200 | 0.194 | 0.007 | 0.11° | 0.011 s | 0.000 s |
| After | join first sample | siege_ladder_8m_rise | 0.331 | 0.168 | 0.163 | 0.50° | 0.017 s | 0.000 s |
| After | join converged | siege_ladder_8m_rise | 0.365 | 0.353 | 0.011 | 0.64° | 0.027 s | 0.155 s |
| After | handoff | siege_ladder_8m_rise | 0.161 | 0.156 | 0.006 | 0.30° | 0.029 s | 0.000 s |

Animation samples are aligned to each clip onset with a 0.35 s timing tolerance.

| Client | Event | Build | Rel. time | Ladder clip, progress and angle | Agent role | Channel 0 | Channel 1 | Reactions |
| --- | --- | --- | ---: | --- | --- | --- | --- | --- |
| operator | Mid-motion join, raise 1 | Before | 0.00s | BeingRaised, siege_ladder_8m_rise 0.000, 89.88° | raiser | act_none (0.000) | act_none (0.000) | none |
| operator | Mid-motion join, raise 1 | Before | 0.00s | BeingRaised, siege_ladder_8m_rise 0.000, 89.88° | assistant | act_none (0.000) | act_none (0.000) | none |
| operator | Mid-motion join, raise 1 | Before | 0.00s | BeingRaised, siege_ladder_8m_rise 0.000, 89.88° | pusher | act_none (0.000) | act_ready_continue_bow (0.038) | none |
| operator | Mid-motion join, raise 1 | Before | 0.25s | BeingRaised, siege_ladder_8m_rise 0.045, 88.89° | raiser | act_none (0.000) | act_usage_ladder_lift_from_right_1_start (0.066) | none |
| operator | Mid-motion join, raise 1 | Before | 0.25s | BeingRaised, siege_ladder_8m_rise 0.045, 88.89° | assistant | act_none (0.000) | act_none (0.000) | none |
| operator | Mid-motion join, raise 1 | Before | 0.25s | BeingRaised, siege_ladder_8m_rise 0.045, 88.89° | pusher | act_none (0.000) | act_ready_continue_bow (0.109) | none |
| operator | Mid-motion join, raise 1 | Before | 0.50s | BeingRaised, siege_ladder_8m_rise 0.078, 86.82° | raiser | act_none (0.000) | act_usage_ladder_lift_from_right_1_start (0.118) | none |
| operator | Mid-motion join, raise 1 | Before | 0.50s | BeingRaised, siege_ladder_8m_rise 0.078, 86.82° | assistant | act_none (0.000) | act_none (0.000) | none |
| operator | Mid-motion join, raise 1 | Before | 0.50s | BeingRaised, siege_ladder_8m_rise 0.078, 86.82° | pusher | act_none (0.000) | act_ready_continue_bow (0.170) | none |
| operator | Mid-motion join, raise 1 | Before | 1.00s | BeingRaised, siege_ladder_8m_rise 0.167, 80.79° | raiser | act_none (0.000) | act_usage_ladder_lift_from_right_1_start (0.228) | none |
| operator | Mid-motion join, raise 1 | Before | 1.00s | BeingRaised, siege_ladder_8m_rise 0.167, 80.79° | assistant | act_none (0.000) | act_none (0.000) | none |
| operator | Mid-motion join, raise 1 | Before | 1.00s | BeingRaised, siege_ladder_8m_rise 0.167, 80.79° | pusher | act_none (0.000) | act_ready_continue_bow (0.302) | none |
| operator | Mid-motion join, wall landing 1 | Before | 0.00s | OnWall, siege_ladder_8m_stop_wall_heavy 0.000, -28.54° | raiser | act_none (0.000) | act_usage_ladder_lift_from_right_1_end (0.745) | none |
| operator | Mid-motion join, wall landing 1 | Before | 0.00s | OnWall, siege_ladder_8m_stop_wall_heavy 0.000, -28.54° | assistant | act_none (0.000) | act_ready_continue_bow (0.317) | none |
| operator | Mid-motion join, wall landing 1 | Before | 0.00s | OnWall, siege_ladder_8m_stop_wall_heavy 0.000, -28.54° | pusher | act_none (0.000) | act_ready_continue_bow (0.511) | none |
| operator | Mid-motion join, wall landing 1 | Before | 0.00s | OnWall, siege_ladder_8m_stop_wall_heavy 0.000, -28.54° | observer | act_none (0.000) | act_none (0.000) | none |
| operator | Mid-motion join, wall landing 1 | Before | 0.25s | OnWall, siege_ladder_8m_stop_wall_heavy 0.184, -28.11° | raiser | act_none (0.000) | act_none (0.912) | none |
| operator | Mid-motion join, wall landing 1 | Before | 0.25s | OnWall, siege_ladder_8m_stop_wall_heavy 0.184, -28.11° | assistant | act_none (0.000) | act_ready_continue_bow (0.381) | none |
| operator | Mid-motion join, wall landing 1 | Before | 0.25s | OnWall, siege_ladder_8m_stop_wall_heavy 0.184, -28.11° | pusher | act_none (0.000) | act_release_bow (0.422) | none |
| operator | Mid-motion join, wall landing 1 | Before | 0.25s | OnWall, siege_ladder_8m_stop_wall_heavy 0.184, -28.11° | observer | act_none (0.000) | act_none (0.000) | none |
| operator | Mid-motion join, wall landing 1 | Before | 0.50s | OnWall, siege_ladder_8m_stop_wall_heavy 0.339, -28.35° | raiser | act_none (0.000) | act_none (0.000) | none |
| operator | Mid-motion join, wall landing 1 | Before | 0.50s | OnWall, siege_ladder_8m_stop_wall_heavy 0.339, -28.35° | assistant | act_none (0.000) | act_ready_continue_bow (0.451) | none |
| operator | Mid-motion join, wall landing 1 | Before | 0.50s | OnWall, siege_ladder_8m_stop_wall_heavy 0.339, -28.35° | pusher | act_none (0.000) | act_reload_bow_right (0.191) | none |
| operator | Mid-motion join, wall landing 1 | Before | 0.50s | OnWall, siege_ladder_8m_stop_wall_heavy 0.339, -28.35° | observer | act_none (0.000) | act_none (0.000) | none |
| operator | Mid-motion join, wall landing 1 | Before | 1.00s | OnWall, siege_ladder_8m_stop_wall_heavy 0.675, -28.47° | raiser | act_none (0.000) | act_none (0.000) | none |
| operator | Mid-motion join, wall landing 1 | Before | 1.00s | OnWall, siege_ladder_8m_stop_wall_heavy 0.675, -28.47° | assistant | act_none (0.000) | act_ready_continue_bow (0.583) | none |
| operator | Mid-motion join, wall landing 1 | Before | 1.00s | OnWall, siege_ladder_8m_stop_wall_heavy 0.675, -28.47° | pusher | act_none (0.000) | act_reload_bow_right (0.551) | none |
| operator | Mid-motion join, wall landing 1 | Before | 1.00s | OnWall, siege_ladder_8m_stop_wall_heavy 0.675, -28.47° | observer | act_none (0.000) | act_none (0.000) | none |
| operator | Defender push-back, push-back 1 | Before | 0.00s | BeingPushedBack, siege_ladder_8m_push_back 0.000, -28.54° | raiser | act_none (0.000) | act_none (0.000) | none |
| operator | Defender push-back, push-back 1 | Before | 0.00s | BeingPushedBack, siege_ladder_8m_push_back 0.000, -28.54° | assistant | act_none (0.000) | act_reload_bow_right (0.656) | none |
| operator | Defender push-back, push-back 1 | Before | 0.00s | BeingPushedBack, siege_ladder_8m_push_back 0.000, -28.54° | pusher | act_none (0.000) | act_none (0.667) | none |
| operator | Defender push-back, push-back 1 | Before | 0.00s | BeingPushedBack, siege_ladder_8m_push_back 0.000, -28.54° | observer | act_none (0.000) | act_none (0.000) | none |
| operator | Defender push-back, push-back 1 | Before | 0.25s | BeingPushedBack, siege_ladder_8m_push_back 0.038, -28.54° | raiser | act_none (0.000) | act_none (0.000) | none |
| operator | Defender push-back, push-back 1 | Before | 0.25s | BeingPushedBack, siege_ladder_8m_push_back 0.038, -28.54° | assistant | act_none (0.000) | act_none (0.895) | none |
| operator | Defender push-back, push-back 1 | Before | 0.25s | BeingPushedBack, siege_ladder_8m_push_back 0.038, -28.54° | pusher | act_none (0.000) | act_usage_ladder_push_back (0.044) | none |
| operator | Defender push-back, push-back 1 | Before | 0.25s | BeingPushedBack, siege_ladder_8m_push_back 0.038, -28.54° | observer | act_none (0.000) | act_none (0.000) | none |
| operator | Defender push-back, push-back 1 | Before | 0.50s | BeingPushedBack, siege_ladder_8m_push_back 0.076, -28.53° | raiser | act_none (0.000) | act_none (0.000) | none |
| operator | Defender push-back, push-back 1 | Before | 0.50s | BeingPushedBack, siege_ladder_8m_push_back 0.076, -28.53° | assistant | act_none (0.000) | act_none (1.000) | none |
| operator | Defender push-back, push-back 1 | Before | 0.50s | BeingPushedBack, siege_ladder_8m_push_back 0.076, -28.53° | pusher | act_none (0.000) | act_usage_ladder_push_back (0.077) | none |
| operator | Defender push-back, push-back 1 | Before | 0.50s | BeingPushedBack, siege_ladder_8m_push_back 0.076, -28.53° | observer | act_none (0.000) | act_none (0.000) | none |
| operator | Defender push-back, push-back 1 | Before | 1.00s | BeingPushedBack, siege_ladder_8m_push_back 0.143, -28.53° | raiser | act_none (0.000) | act_none (0.000) | none |
| operator | Defender push-back, push-back 1 | Before | 1.00s | BeingPushedBack, siege_ladder_8m_push_back 0.143, -28.53° | assistant | act_none (0.000) | act_none (0.000) | none |
| operator | Defender push-back, push-back 1 | Before | 1.00s | BeingPushedBack, siege_ladder_8m_push_back 0.143, -28.53° | pusher | act_none (0.000) | act_usage_ladder_push_back (0.149) | none |
| operator | Defender push-back, push-back 1 | Before | 1.00s | BeingPushedBack, siege_ladder_8m_push_back 0.143, -28.53° | observer | act_none (0.000) | act_none (0.000) | none |
| operator | Defender push-back, ground landing 1 | Before | 0.00s | OnLand, siege_ladder_8m_stop_ground_heavy 0.000, 89.86° | raiser | act_none (0.000) | act_none (0.000) | none |
| operator | Defender push-back, ground landing 1 | Before | 0.00s | OnLand, siege_ladder_8m_stop_ground_heavy 0.000, 89.86° | assistant | act_none (0.000) | act_none (0.000) | none |
| operator | Defender push-back, ground landing 1 | Before | 0.00s | OnLand, siege_ladder_8m_stop_ground_heavy 0.000, 89.86° | pusher | act_none (0.000) | act_reload_bow_right (0.670) | none |
| operator | Defender push-back, ground landing 1 | Before | 0.00s | OnLand, siege_ladder_8m_stop_ground_heavy 0.000, 89.86° | observer | act_none (0.000) | act_none (0.000) | none |
| operator | Defender push-back, ground landing 1 | Before | 0.25s | OnLand, siege_ladder_8m_stop_ground_heavy 0.267, 89.40° | raiser | act_none (0.000) | act_none (0.000) | none |
| operator | Defender push-back, ground landing 1 | Before | 0.25s | OnLand, siege_ladder_8m_stop_ground_heavy 0.267, 89.40° | assistant | act_none (0.000) | act_none (0.000) | none |
| operator | Defender push-back, ground landing 1 | Before | 0.25s | OnLand, siege_ladder_8m_stop_ground_heavy 0.267, 89.40° | pusher | act_none (0.000) | act_reload_bow_right (0.861) | none |
| operator | Defender push-back, ground landing 1 | Before | 0.25s | OnLand, siege_ladder_8m_stop_ground_heavy 0.267, 89.40° | observer | act_none (0.000) | act_none (0.000) | none |
| operator | Defender push-back, ground landing 1 | Before | 0.50s | OnLand, siege_ladder_8m_stop_ground_heavy 0.533, 89.69° | raiser | act_none (0.000) | act_none (0.000) | none |
| operator | Defender push-back, ground landing 1 | Before | 0.50s | OnLand, siege_ladder_8m_stop_ground_heavy 0.533, 89.69° | assistant | act_none (0.000) | act_none (0.000) | none |
| operator | Defender push-back, ground landing 1 | Before | 0.50s | OnLand, siege_ladder_8m_stop_ground_heavy 0.533, 89.69° | pusher | act_none (0.000) | act_none (1.000) | none |
| operator | Defender push-back, ground landing 1 | Before | 0.50s | OnLand, siege_ladder_8m_stop_ground_heavy 0.533, 89.69° | observer | act_none (0.000) | act_none (0.000) | none |
| operator | Defender push-back, ground landing 1 | Before | 1.00s | OnLand, siege_ladder_8m_stop_ground_heavy 1.000, 89.88° | raiser | act_none (0.000) | act_none (0.000) | none |
| operator | Defender push-back, ground landing 1 | Before | 1.00s | OnLand, siege_ladder_8m_stop_ground_heavy 1.000, 89.88° | assistant | act_none (0.000) | act_none (0.000) | none |
| operator | Defender push-back, ground landing 1 | Before | 1.00s | OnLand, siege_ladder_8m_stop_ground_heavy 1.000, 89.88° | pusher | act_none (0.000) | act_none (0.000) | none |
| operator | Defender push-back, ground landing 1 | Before | 1.00s | OnLand, siege_ladder_8m_stop_ground_heavy 1.000, 89.88° | observer | act_none (0.000) | act_none (0.000) | none |
| operator | Interrupted raise, raise 1 | Before | 0.00s | BeingRaised, siege_ladder_8m_rise 0.000, 89.88° | raiser | act_none (0.000) | act_none (0.000) | none |
| operator | Interrupted raise, raise 1 | Before | 0.00s | BeingRaised, siege_ladder_8m_rise 0.000, 89.88° | assistant | act_none (0.000) | act_none (0.000) | none |
| operator | Interrupted raise, raise 1 | Before | 0.00s | BeingRaised, siege_ladder_8m_rise 0.000, 89.88° | pusher | act_none (0.000) | act_none (0.000) | none |
| operator | Interrupted raise, raise 1 | Before | 0.00s | BeingRaised, siege_ladder_8m_rise 0.000, 89.88° | observer | act_none (0.000) | act_none (0.000) | none |
| operator | Interrupted raise, raise 1 | Before | 0.25s | BeingRaised, siege_ladder_8m_rise 0.045, 88.89° | raiser | act_none (0.000) | act_usage_ladder_lift_from_right_1_start (0.066) | none |
| operator | Interrupted raise, raise 1 | Before | 0.25s | BeingRaised, siege_ladder_8m_rise 0.045, 88.89° | assistant | act_none (0.000) | act_usage_ladder_lift_from_left_1_start (0.007) | none |
| operator | Interrupted raise, raise 1 | Before | 0.25s | BeingRaised, siege_ladder_8m_rise 0.045, 88.89° | pusher | act_none (0.000) | act_none (0.000) | none |
| operator | Interrupted raise, raise 1 | Before | 0.25s | BeingRaised, siege_ladder_8m_rise 0.045, 88.89° | observer | act_none (0.000) | act_none (0.000) | none |
| operator | Interrupted raise, raise 1 | Before | 0.50s | BeingRaised, siege_ladder_8m_rise 0.092, 85.85° | raiser | act_none (0.000) | act_usage_ladder_lift_from_right_1_start (0.139) | none |
| operator | Interrupted raise, raise 1 | Before | 0.50s | BeingRaised, siege_ladder_8m_rise 0.092, 85.85° | assistant | act_none (0.000) | act_equip_bow_left_hip (0.034) | none |
| operator | Interrupted raise, raise 1 | Before | 0.50s | BeingRaised, siege_ladder_8m_rise 0.092, 85.85° | pusher | act_none (0.000) | act_none (0.000) | none |
| operator | Interrupted raise, raise 1 | Before | 0.50s | BeingRaised, siege_ladder_8m_rise 0.092, 85.85° | observer | act_none (0.000) | act_none (0.000) | none |
| operator | Interrupted raise, raise 1 | Before | 1.00s | BeingPushedBack, siege_ladder_8m_idle 0.368, 85.24° | raiser | act_none (0.000) | act_equip_sword (0.387) | none |
| operator | Interrupted raise, raise 1 | Before | 1.00s | BeingPushedBack, siege_ladder_8m_idle 0.368, 85.24° | assistant | act_none (0.000) | act_equip_bow_left_hip (0.535) | none |
| operator | Interrupted raise, raise 1 | Before | 1.00s | BeingPushedBack, siege_ladder_8m_idle 0.368, 85.24° | pusher | act_none (0.000) | act_none (0.000) | none |
| operator | Interrupted raise, raise 1 | Before | 1.00s | BeingPushedBack, siege_ladder_8m_idle 0.368, 85.24° | observer | act_none (0.000) | act_none (0.000) | none |
| operator | Interrupted raise, ground landing 1 | Before | 0.00s | OnLand, siege_ladder_8m_stop_ground_heavy 0.000, 89.86° | raiser | act_none (0.000) | act_equip_sword (0.597) | none |
| operator | Interrupted raise, ground landing 1 | Before | 0.00s | OnLand, siege_ladder_8m_stop_ground_heavy 0.000, 89.86° | assistant | act_none (0.000) | act_reload_bow_right (0.119) | none |
| operator | Interrupted raise, ground landing 1 | Before | 0.00s | OnLand, siege_ladder_8m_stop_ground_heavy 0.000, 89.86° | pusher | act_none (0.000) | act_none (0.000) | none |
| operator | Interrupted raise, ground landing 1 | Before | 0.00s | OnLand, siege_ladder_8m_stop_ground_heavy 0.000, 89.86° | observer | act_none (0.000) | act_none (0.000) | none |
| operator | Interrupted raise, ground landing 1 | Before | 0.25s | OnLand, siege_ladder_8m_stop_ground_heavy 0.267, 89.40° | raiser | act_none (0.000) | act_none (0.878) | none |
| operator | Interrupted raise, ground landing 1 | Before | 0.25s | OnLand, siege_ladder_8m_stop_ground_heavy 0.267, 89.40° | assistant | act_none (0.000) | act_reload_bow_right (0.358) | none |
| operator | Interrupted raise, ground landing 1 | Before | 0.25s | OnLand, siege_ladder_8m_stop_ground_heavy 0.267, 89.40° | pusher | act_none (0.000) | act_none (0.000) | none |
| operator | Interrupted raise, ground landing 1 | Before | 0.25s | OnLand, siege_ladder_8m_stop_ground_heavy 0.267, 89.40° | observer | act_none (0.000) | act_none (0.000) | none |
| operator | Interrupted raise, ground landing 1 | Before | 0.50s | OnLand, siege_ladder_8m_stop_ground_heavy 0.467, 89.62° | raiser | act_none (0.000) | act_none (0.000) | none |
| operator | Interrupted raise, ground landing 1 | Before | 0.50s | OnLand, siege_ladder_8m_stop_ground_heavy 0.467, 89.62° | assistant | act_none (0.000) | act_reload_bow_right (0.567) | none |
| operator | Interrupted raise, ground landing 1 | Before | 0.50s | OnLand, siege_ladder_8m_stop_ground_heavy 0.467, 89.62° | pusher | act_none (0.000) | act_none (0.000) | none |
| operator | Interrupted raise, ground landing 1 | Before | 0.50s | OnLand, siege_ladder_8m_stop_ground_heavy 0.467, 89.62° | observer | act_none (0.000) | act_none (0.000) | none |
| operator | Interrupted raise, ground landing 1 | Before | 1.00s | BeingRaised, siege_ladder_8m_rise 0.072, 87.23° | raiser | act_none (0.000) | act_none (0.000) | none |
| operator | Interrupted raise, ground landing 1 | Before | 1.00s | BeingRaised, siege_ladder_8m_rise 0.072, 87.23° | assistant | act_none (0.000) | act_usage_ladder_lift_from_right_1_start (0.103) | none |
| operator | Interrupted raise, ground landing 1 | Before | 1.00s | BeingRaised, siege_ladder_8m_rise 0.072, 87.23° | pusher | act_none (0.000) | act_none (0.000) | none |
| operator | Interrupted raise, ground landing 1 | Before | 1.00s | BeingRaised, siege_ladder_8m_rise 0.072, 87.23° | observer | act_none (0.000) | act_none (0.000) | none |
| operator | Handoff, raise 1 | Before | 0.00s | BeingRaised, siege_ladder_8m_rise 0.006, 89.91° | raiser | act_none (0.000) | act_none (0.000) | none |
| operator | Handoff, raise 1 | Before | 0.00s | BeingRaised, siege_ladder_8m_rise 0.006, 89.91° | assistant | act_none (0.000) | act_usage_ladder_lift_from_right_1_start (0.007) | none |
| operator | Handoff, raise 1 | Before | 0.00s | BeingRaised, siege_ladder_8m_rise 0.006, 89.91° | pusher | act_none (0.000) | act_none (0.000) | none |
| operator | Handoff, raise 1 | Before | 0.00s | BeingRaised, siege_ladder_8m_rise 0.006, 89.91° | observer | act_none (0.000) | act_none (0.000) | none |
| operator | Handoff, raise 1 | Before | 0.25s | BeingRaised, siege_ladder_8m_rise 0.050, 88.61° | raiser | act_none (0.000) | act_none (0.000) | none |
| operator | Handoff, raise 1 | Before | 0.25s | BeingRaised, siege_ladder_8m_rise 0.050, 88.61° | assistant | act_none (0.000) | act_usage_ladder_lift_from_right_1_start (0.073) | none |
| operator | Handoff, raise 1 | Before | 0.25s | BeingRaised, siege_ladder_8m_rise 0.050, 88.61° | pusher | act_none (0.000) | act_none (0.000) | none |
| operator | Handoff, raise 1 | Before | 0.25s | BeingRaised, siege_ladder_8m_rise 0.050, 88.61° | observer | act_none (0.000) | act_none (0.000) | none |
| operator | Handoff, raise 1 | Before | 0.50s | BeingRaised, siege_ladder_8m_rise 0.083, 86.44° | raiser | act_none (0.000) | act_none (0.000) | none |
| operator | Handoff, raise 1 | Before | 0.50s | BeingRaised, siege_ladder_8m_rise 0.083, 86.44° | assistant | act_none (0.000) | act_usage_ladder_lift_from_right_1_start (0.125) | none |
| operator | Handoff, raise 1 | Before | 0.50s | BeingRaised, siege_ladder_8m_rise 0.083, 86.44° | pusher | act_none (0.000) | act_none (0.000) | none |
| operator | Handoff, raise 1 | Before | 0.50s | BeingRaised, siege_ladder_8m_rise 0.083, 86.44° | observer | act_none (0.000) | act_none (0.000) | none |
| operator | Handoff, raise 1 | Before | 1.00s | BeingRaised, siege_ladder_8m_rise 0.167, 80.81° | raiser | act_none (0.000) | act_none (0.000) | none |
| operator | Handoff, raise 1 | Before | 1.00s | BeingRaised, siege_ladder_8m_rise 0.167, 80.81° | assistant | act_none (0.000) | act_equip_bow_left_hip (0.100) | none |
| operator | Handoff, raise 1 | Before | 1.00s | BeingRaised, siege_ladder_8m_rise 0.167, 80.81° | pusher | act_none (0.000) | act_none (0.000) | none |
| operator | Handoff, raise 1 | Before | 1.00s | BeingRaised, siege_ladder_8m_rise 0.167, 80.81° | observer | act_none (0.000) | act_none (0.000) | none |
| operator | Handoff, wall landing 1 | Before | 0.00s | BeingRaised, siege_ladder_8m_stop_wall_heavy 0.000, -28.54° | raiser | act_none (0.000) | act_none (0.000) | none |
| operator | Handoff, wall landing 1 | Before | 0.00s | BeingRaised, siege_ladder_8m_stop_wall_heavy 0.000, -28.54° | assistant | act_none (0.000) | act_none (0.000) | none |
| operator | Handoff, wall landing 1 | Before | 0.00s | BeingRaised, siege_ladder_8m_stop_wall_heavy 0.000, -28.54° | pusher | act_none (0.000) | act_none (0.000) | none |
| operator | Handoff, wall landing 1 | Before | 0.00s | BeingRaised, siege_ladder_8m_stop_wall_heavy 0.000, -28.54° | observer | act_none (0.000) | act_usage_ladder_lift_from_right_1_end (0.752) | none |
| operator | Handoff, wall landing 1 | Before | 0.25s | OnWall, siege_ladder_8m_stop_wall_heavy 0.155, -28.55° | raiser | act_none (0.000) | act_none (0.000) | none |
| operator | Handoff, wall landing 1 | Before | 0.25s | OnWall, siege_ladder_8m_stop_wall_heavy 0.155, -28.55° | assistant | act_none (0.000) | act_none (0.000) | none |
| operator | Handoff, wall landing 1 | Before | 0.25s | OnWall, siege_ladder_8m_stop_wall_heavy 0.155, -28.55° | pusher | act_none (0.000) | act_none (0.000) | none |
| operator | Handoff, wall landing 1 | Before | 0.25s | OnWall, siege_ladder_8m_stop_wall_heavy 0.155, -28.55° | observer | act_none (0.000) | act_none (0.936) | none |
| operator | Handoff, wall landing 1 | Before | 0.50s | OnWall, siege_ladder_8m_stop_wall_heavy 0.308, -28.02° | raiser | act_none (0.000) | act_none (0.000) | none |
| operator | Handoff, wall landing 1 | Before | 0.50s | OnWall, siege_ladder_8m_stop_wall_heavy 0.308, -28.02° | assistant | act_none (0.000) | act_none (0.000) | none |
| operator | Handoff, wall landing 1 | Before | 0.50s | OnWall, siege_ladder_8m_stop_wall_heavy 0.308, -28.02° | pusher | act_none (0.000) | act_none (0.000) | none |
| operator | Handoff, wall landing 1 | Before | 0.50s | OnWall, siege_ladder_8m_stop_wall_heavy 0.308, -28.02° | observer | act_none (0.000) | act_none (0.000) | none |
| operator | Mid-motion join, raise 1 | After | 0.00s | BeingRaised, siege_ladder_8m_rise 0.000, 89.88° | raiser | act_none (0.000) | act_none (0.000) | none |
| operator | Mid-motion join, raise 1 | After | 0.00s | BeingRaised, siege_ladder_8m_rise 0.000, 89.88° | assistant | act_none (0.000) | act_none (0.000) | none |
| operator | Mid-motion join, raise 1 | After | 0.00s | BeingRaised, siege_ladder_8m_rise 0.000, 89.88° | pusher | act_none (0.000) | act_ready_continue_bow (0.125) | none |
| operator | Mid-motion join, raise 1 | After | 0.25s | BeingRaised, siege_ladder_8m_rise 0.046, 88.82° | raiser | act_none (0.000) | act_usage_ladder_lift_from_right_1_start (0.068) | none |
| operator | Mid-motion join, raise 1 | After | 0.25s | BeingRaised, siege_ladder_8m_rise 0.046, 88.82° | assistant | act_none (0.000) | act_ready_bow (0.370) | none |
| operator | Mid-motion join, raise 1 | After | 0.25s | BeingRaised, siege_ladder_8m_rise 0.046, 88.82° | pusher | act_none (0.000) | act_ready_continue_bow (0.198) | none |
| operator | Mid-motion join, raise 1 | After | 0.50s | BeingRaised, siege_ladder_8m_rise 0.079, 86.73° | raiser | act_none (0.000) | act_usage_ladder_lift_from_right_1_start (0.119) | none |
| operator | Mid-motion join, raise 1 | After | 0.50s | BeingRaised, siege_ladder_8m_rise 0.079, 86.73° | assistant | act_none (0.000) | act_ready_bow (0.728) | none |
| operator | Mid-motion join, raise 1 | After | 0.50s | BeingRaised, siege_ladder_8m_rise 0.079, 86.73° | pusher | act_none (0.000) | act_ready_continue_bow (0.259) | none |
| operator | Mid-motion join, raise 1 | After | 1.00s | BeingRaised, siege_ladder_8m_rise 0.157, 81.31° | raiser | act_none (0.000) | act_usage_ladder_lift_from_right_1_start (0.215) | none |
| operator | Mid-motion join, raise 1 | After | 1.00s | BeingRaised, siege_ladder_8m_rise 0.157, 81.31° | assistant | act_none (0.000) | act_ready_continue_bow (0.061) | none |
| operator | Mid-motion join, raise 1 | After | 1.00s | BeingRaised, siege_ladder_8m_rise 0.157, 81.31° | pusher | act_none (0.000) | act_ready_continue_bow (0.374) | none |
| operator | Mid-motion join, raise 1 | After | 1.00s | BeingRaised, siege_ladder_8m_rise 0.157, 81.31° | observer | act_none (0.000) | act_none (0.000) | none |
| operator | Mid-motion join, wall landing 1 | After | 0.00s | OnWall, siege_ladder_8m_stop_wall_heavy 0.000, -28.54° | raiser | act_none (0.000) | act_usage_ladder_lift_from_right_1_end (0.740) | none |
| operator | Mid-motion join, wall landing 1 | After | 0.00s | OnWall, siege_ladder_8m_stop_wall_heavy 0.000, -28.54° | assistant | act_none (0.000) | act_reload_bow_right (0.657) | none |
| operator | Mid-motion join, wall landing 1 | After | 0.00s | OnWall, siege_ladder_8m_stop_wall_heavy 0.000, -28.54° | pusher | act_none (0.000) | act_none (0.000) | none |
| operator | Mid-motion join, wall landing 1 | After | 0.00s | OnWall, siege_ladder_8m_stop_wall_heavy 0.000, -28.54° | observer | act_none (0.000) | act_none (0.000) | none |
| operator | Mid-motion join, wall landing 1 | After | 0.25s | OnWall, siege_ladder_8m_stop_wall_heavy 0.178, -28.19° | raiser | act_none (0.000) | act_none (0.925) | none |
| operator | Mid-motion join, wall landing 1 | After | 0.25s | OnWall, siege_ladder_8m_stop_wall_heavy 0.178, -28.19° | assistant | act_none (0.000) | act_none (0.896) | none |
| operator | Mid-motion join, wall landing 1 | After | 0.25s | OnWall, siege_ladder_8m_stop_wall_heavy 0.178, -28.19° | pusher | act_none (0.000) | act_none (0.000) | none |
| operator | Mid-motion join, wall landing 1 | After | 0.25s | OnWall, siege_ladder_8m_stop_wall_heavy 0.178, -28.19° | observer | act_none (0.000) | act_none (0.000) | none |
| operator | Mid-motion join, wall landing 1 | After | 0.50s | OnWall, siege_ladder_8m_stop_wall_heavy 0.312, -28.06° | raiser | act_none (0.000) | act_none (0.000) | none |
| operator | Mid-motion join, wall landing 1 | After | 0.50s | OnWall, siege_ladder_8m_stop_wall_heavy 0.312, -28.06° | assistant | act_none (0.000) | act_ready_bow (0.307) | none |
| operator | Mid-motion join, wall landing 1 | After | 0.50s | OnWall, siege_ladder_8m_stop_wall_heavy 0.312, -28.06° | pusher | act_none (0.000) | act_none (0.000) | none |
| operator | Mid-motion join, wall landing 1 | After | 0.50s | OnWall, siege_ladder_8m_stop_wall_heavy 0.312, -28.06° | observer | act_none (0.000) | act_none (0.000) | none |
| operator | Mid-motion join, wall landing 1 | After | 1.00s | OnWall, siege_ladder_8m_stop_wall_heavy 0.658, -28.39° | raiser | act_none (0.000) | act_none (0.000) | none |
| operator | Mid-motion join, wall landing 1 | After | 1.00s | OnWall, siege_ladder_8m_stop_wall_heavy 0.658, -28.39° | assistant | act_none (0.000) | act_ready_continue_bow (0.009) | none |
| operator | Mid-motion join, wall landing 1 | After | 1.00s | OnWall, siege_ladder_8m_stop_wall_heavy 0.658, -28.39° | pusher | act_none (0.000) | act_usage_ladder_pick_up_fork_begin (0.179) | none |
| operator | Mid-motion join, wall landing 1 | After | 1.00s | OnWall, siege_ladder_8m_stop_wall_heavy 0.658, -28.39° | observer | act_none (0.000) | act_none (0.000) | none |
| operator | Defender push-back, push-back 1 | After | 0.00s | BeingPushedBack, siege_ladder_8m_push_back 0.005, -28.54° | raiser | act_none (0.000) | act_none (0.000) | none |
| operator | Defender push-back, push-back 1 | After | 0.00s | BeingPushedBack, siege_ladder_8m_push_back 0.005, -28.54° | assistant | act_none (0.000) | act_ready_continue_bow (0.211) | none |
| operator | Defender push-back, push-back 1 | After | 0.00s | BeingPushedBack, siege_ladder_8m_push_back 0.005, -28.54° | pusher | act_none (0.000) | act_usage_ladder_pick_up_fork_end (0.600) | none |
| operator | Defender push-back, push-back 1 | After | 0.00s | BeingPushedBack, siege_ladder_8m_push_back 0.005, -28.54° | observer | act_none (0.000) | act_none (0.000) | none |
| operator | Defender push-back, push-back 1 | After | 0.25s | BeingPushedBack, siege_ladder_8m_push_back 0.043, -28.54° | raiser | act_none (0.000) | act_none (0.000) | none |
| operator | Defender push-back, push-back 1 | After | 0.25s | BeingPushedBack, siege_ladder_8m_push_back 0.043, -28.54° | assistant | act_none (0.000) | act_reload_bow_right (0.119) | none |
| operator | Defender push-back, push-back 1 | After | 0.25s | BeingPushedBack, siege_ladder_8m_push_back 0.043, -28.54° | pusher | act_none (0.000) | act_usage_ladder_push_back (0.048) | none |
| operator | Defender push-back, push-back 1 | After | 0.25s | BeingPushedBack, siege_ladder_8m_push_back 0.043, -28.54° | observer | act_none (0.000) | act_none (0.000) | none |
| operator | Defender push-back, push-back 1 | After | 0.50s | BeingPushedBack, siege_ladder_8m_push_back 0.081, -28.53° | raiser | act_none (0.000) | act_none (0.000) | none |
| operator | Defender push-back, push-back 1 | After | 0.50s | BeingPushedBack, siege_ladder_8m_push_back 0.081, -28.53° | assistant | act_none (0.000) | act_reload_bow_right (0.328) | none |
| operator | Defender push-back, push-back 1 | After | 0.50s | BeingPushedBack, siege_ladder_8m_push_back 0.081, -28.53° | pusher | act_none (0.000) | act_usage_ladder_push_back (0.082) | none |
| operator | Defender push-back, push-back 1 | After | 0.50s | BeingPushedBack, siege_ladder_8m_push_back 0.081, -28.53° | observer | act_none (0.000) | act_none (0.000) | none |
| operator | Defender push-back, push-back 1 | After | 1.00s | BeingPushedBack, siege_ladder_8m_push_back 0.148, -28.53° | raiser | act_none (0.000) | act_none (0.000) | none |
| operator | Defender push-back, push-back 1 | After | 1.00s | BeingPushedBack, siege_ladder_8m_push_back 0.148, -28.53° | assistant | act_none (0.000) | act_reload_bow_right (0.775) | none |
| operator | Defender push-back, push-back 1 | After | 1.00s | BeingPushedBack, siege_ladder_8m_push_back 0.148, -28.53° | pusher | act_none (0.000) | act_usage_ladder_push_back (0.153) | none |
| operator | Defender push-back, push-back 1 | After | 1.00s | BeingPushedBack, siege_ladder_8m_push_back 0.148, -28.53° | observer | act_none (0.000) | act_none (0.000) | none |
| operator | Defender push-back, ground landing 1 | After | 0.00s | OnLand, siege_ladder_8m_stop_ground_heavy 0.000, 89.86° | raiser | act_none (0.000) | act_none (0.000) | none |
| operator | Defender push-back, ground landing 1 | After | 0.00s | OnLand, siege_ladder_8m_stop_ground_heavy 0.000, 89.86° | assistant | act_none (0.000) | act_release_bow (0.202) | none |
| operator | Defender push-back, ground landing 1 | After | 0.00s | OnLand, siege_ladder_8m_stop_ground_heavy 0.000, 89.86° | pusher | act_none (0.000) | act_reload_bow_right (0.670) | none |
| operator | Defender push-back, ground landing 1 | After | 0.00s | OnLand, siege_ladder_8m_stop_ground_heavy 0.000, 89.86° | observer | act_none (0.000) | act_none (0.000) | none |
| operator | Defender push-back, ground landing 1 | After | 0.25s | OnLand, siege_ladder_8m_stop_ground_heavy 0.267, 89.40° | raiser | act_none (0.000) | act_none (0.000) | none |
| operator | Defender push-back, ground landing 1 | After | 0.25s | OnLand, siege_ladder_8m_stop_ground_heavy 0.267, 89.40° | assistant | act_none (0.000) | act_reload_bow_right (0.179) | none |
| operator | Defender push-back, ground landing 1 | After | 0.25s | OnLand, siege_ladder_8m_stop_ground_heavy 0.267, 89.40° | pusher | act_none (0.000) | act_reload_bow_right (0.861) | none |
| operator | Defender push-back, ground landing 1 | After | 0.25s | OnLand, siege_ladder_8m_stop_ground_heavy 0.267, 89.40° | observer | act_none (0.000) | act_none (0.000) | none |
| operator | Defender push-back, ground landing 1 | After | 0.50s | OnLand, siege_ladder_8m_stop_ground_heavy 0.467, 89.62° | raiser | act_none (0.000) | act_none (0.000) | none |
| operator | Defender push-back, ground landing 1 | After | 0.50s | OnLand, siege_ladder_8m_stop_ground_heavy 0.467, 89.62° | assistant | act_none (0.000) | act_reload_bow_right (0.388) | none |
| operator | Defender push-back, ground landing 1 | After | 0.50s | OnLand, siege_ladder_8m_stop_ground_heavy 0.467, 89.62° | pusher | act_none (0.000) | act_none (1.000) | none |
| operator | Defender push-back, ground landing 1 | After | 0.50s | OnLand, siege_ladder_8m_stop_ground_heavy 0.467, 89.62° | observer | act_none (0.000) | act_none (0.000) | none |
| operator | Defender push-back, ground landing 1 | After | 1.00s | OnLand, siege_ladder_8m_stop_ground_heavy 1.000, 89.88° | raiser | act_none (0.000) | act_none (0.000) | none |
| operator | Defender push-back, ground landing 1 | After | 1.00s | OnLand, siege_ladder_8m_stop_ground_heavy 1.000, 89.88° | assistant | act_none (0.000) | act_reload_bow_right (0.835) | none |
| operator | Defender push-back, ground landing 1 | After | 1.00s | OnLand, siege_ladder_8m_stop_ground_heavy 1.000, 89.88° | pusher | act_none (0.000) | act_none (0.000) | none |
| operator | Defender push-back, ground landing 1 | After | 1.00s | OnLand, siege_ladder_8m_stop_ground_heavy 1.000, 89.88° | observer | act_none (0.000) | act_none (0.000) | none |
| operator | Interrupted raise, raise 1 | After | 0.00s | BeingRaised, siege_ladder_8m_rise 0.000, 89.88° | raiser | act_none (0.000) | act_none (0.000) | none |
| operator | Interrupted raise, raise 1 | After | 0.00s | BeingRaised, siege_ladder_8m_rise 0.000, 89.88° | assistant | act_none (0.000) | act_none (0.000) | none |
| operator | Interrupted raise, raise 1 | After | 0.00s | BeingRaised, siege_ladder_8m_rise 0.000, 89.88° | pusher | act_none (0.000) | act_none (0.000) | none |
| operator | Interrupted raise, raise 1 | After | 0.00s | BeingRaised, siege_ladder_8m_rise 0.000, 89.88° | observer | act_none (0.000) | act_none (0.000) | none |
| operator | Interrupted raise, raise 1 | After | 0.25s | BeingRaised, siege_ladder_8m_rise 0.044, 88.90° | raiser | act_none (0.000) | act_usage_ladder_lift_from_right_1_start (0.066) | none |
| operator | Interrupted raise, raise 1 | After | 0.25s | BeingRaised, siege_ladder_8m_rise 0.044, 88.90° | assistant | act_none (0.000) | act_usage_ladder_lift_from_left_1_start (0.007) | none |
| operator | Interrupted raise, raise 1 | After | 0.25s | BeingRaised, siege_ladder_8m_rise 0.044, 88.90° | pusher | act_none (0.000) | act_none (0.000) | none |
| operator | Interrupted raise, raise 1 | After | 0.25s | BeingRaised, siege_ladder_8m_rise 0.044, 88.90° | observer | act_none (0.000) | act_none (0.000) | none |
| operator | Interrupted raise, raise 1 | After | 0.50s | BeingRaised, siege_ladder_8m_rise 0.087, 86.19° | raiser | act_none (0.000) | act_usage_ladder_lift_from_right_1_start (0.129) | none |
| operator | Interrupted raise, raise 1 | After | 0.50s | BeingRaised, siege_ladder_8m_rise 0.087, 86.19° | assistant | act_none (0.000) | act_equip_bow_left_hip (0.133) | none |
| operator | Interrupted raise, raise 1 | After | 0.50s | BeingRaised, siege_ladder_8m_rise 0.087, 86.19° | pusher | act_none (0.000) | act_none (0.000) | none |
| operator | Interrupted raise, raise 1 | After | 0.50s | BeingRaised, siege_ladder_8m_rise 0.087, 86.19° | observer | act_none (0.000) | act_none (0.000) | none |
| operator | Interrupted raise, raise 1 | After | 1.00s | BeingPushedBack, siege_ladder_8m_idle 0.467, 89.67° | raiser | act_none (0.000) | act_equip_sword (0.491) | none |
| operator | Interrupted raise, raise 1 | After | 1.00s | BeingPushedBack, siege_ladder_8m_idle 0.467, 89.67° | assistant | act_none (0.000) | act_reload_bow_right (0.030) | none |
| operator | Interrupted raise, raise 1 | After | 1.00s | BeingPushedBack, siege_ladder_8m_idle 0.467, 89.67° | pusher | act_none (0.000) | act_none (0.000) | none |
| operator | Interrupted raise, raise 1 | After | 1.00s | BeingPushedBack, siege_ladder_8m_idle 0.467, 89.67° | observer | act_none (0.000) | act_none (0.000) | none |
| operator | Interrupted raise, ground landing 1 | After | 0.00s | OnLand, siege_ladder_8m_stop_ground_heavy 0.000, 89.86° | raiser | act_none (0.000) | act_equip_sword (0.526) | none |
| operator | Interrupted raise, ground landing 1 | After | 0.00s | OnLand, siege_ladder_8m_stop_ground_heavy 0.000, 89.86° | assistant | act_none (0.000) | act_reload_bow_right (0.060) | none |
| operator | Interrupted raise, ground landing 1 | After | 0.00s | OnLand, siege_ladder_8m_stop_ground_heavy 0.000, 89.86° | pusher | act_none (0.000) | act_none (0.000) | none |
| operator | Interrupted raise, ground landing 1 | After | 0.00s | OnLand, siege_ladder_8m_stop_ground_heavy 0.000, 89.86° | observer | act_none (0.000) | act_none (0.000) | none |
| operator | Interrupted raise, ground landing 1 | After | 0.25s | OnLand, siege_ladder_8m_stop_ground_heavy 0.267, 89.40° | raiser | act_none (0.000) | act_none (0.807) | none |
| operator | Interrupted raise, ground landing 1 | After | 0.25s | OnLand, siege_ladder_8m_stop_ground_heavy 0.267, 89.40° | assistant | act_none (0.000) | act_reload_bow_right (0.298) | none |
| operator | Interrupted raise, ground landing 1 | After | 0.25s | OnLand, siege_ladder_8m_stop_ground_heavy 0.267, 89.40° | pusher | act_none (0.000) | act_none (0.000) | none |
| operator | Interrupted raise, ground landing 1 | After | 0.25s | OnLand, siege_ladder_8m_stop_ground_heavy 0.267, 89.40° | observer | act_none (0.000) | act_none (0.000) | none |
| operator | Interrupted raise, ground landing 1 | After | 0.50s | OnLand, siege_ladder_8m_stop_ground_heavy 0.533, 89.69° | raiser | act_none (0.000) | act_none (1.000) | none |
| operator | Interrupted raise, ground landing 1 | After | 0.50s | OnLand, siege_ladder_8m_stop_ground_heavy 0.533, 89.69° | assistant | act_none (0.000) | act_reload_bow_right (0.537) | none |
| operator | Interrupted raise, ground landing 1 | After | 0.50s | OnLand, siege_ladder_8m_stop_ground_heavy 0.533, 89.69° | pusher | act_none (0.000) | act_none (0.000) | none |
| operator | Interrupted raise, ground landing 1 | After | 0.50s | OnLand, siege_ladder_8m_stop_ground_heavy 0.533, 89.69° | observer | act_none (0.000) | act_none (0.000) | none |
| operator | Interrupted raise, ground landing 1 | After | 1.00s | BeingRaised, siege_ladder_8m_rise 0.039, 89.16° | raiser | act_none (0.000) | act_none (0.000) | none |
| operator | Interrupted raise, ground landing 1 | After | 1.00s | BeingRaised, siege_ladder_8m_rise 0.039, 89.16° | assistant | act_none (0.000) | act_usage_ladder_lift_from_right_1_start (0.066) | none |
| operator | Interrupted raise, ground landing 1 | After | 1.00s | BeingRaised, siege_ladder_8m_rise 0.039, 89.16° | pusher | act_none (0.000) | act_none (0.000) | none |
| operator | Interrupted raise, ground landing 1 | After | 1.00s | BeingRaised, siege_ladder_8m_rise 0.039, 89.16° | observer | act_none (0.000) | act_none (0.000) | none |
| operator | Handoff, raise 1 | After | 0.00s | BeingRaised, siege_ladder_8m_rise 0.006, 89.91° | raiser | act_none (0.000) | act_none (0.000) | none |
| operator | Handoff, raise 1 | After | 0.00s | BeingRaised, siege_ladder_8m_rise 0.006, 89.91° | assistant | act_none (0.000) | act_usage_ladder_lift_from_right_1_start (0.007) | none |
| operator | Handoff, raise 1 | After | 0.00s | BeingRaised, siege_ladder_8m_rise 0.006, 89.91° | pusher | act_none (0.000) | act_none (0.000) | none |
| operator | Handoff, raise 1 | After | 0.00s | BeingRaised, siege_ladder_8m_rise 0.006, 89.91° | observer | act_none (0.000) | act_none (0.000) | none |
| operator | Handoff, raise 1 | After | 0.25s | BeingRaised, siege_ladder_8m_rise 0.050, 88.61° | raiser | act_none (0.000) | act_none (0.000) | none |
| operator | Handoff, raise 1 | After | 0.25s | BeingRaised, siege_ladder_8m_rise 0.050, 88.61° | assistant | act_none (0.000) | act_usage_ladder_lift_from_right_1_start (0.073) | none |
| operator | Handoff, raise 1 | After | 0.25s | BeingRaised, siege_ladder_8m_rise 0.050, 88.61° | pusher | act_none (0.000) | act_none (0.000) | none |
| operator | Handoff, raise 1 | After | 0.25s | BeingRaised, siege_ladder_8m_rise 0.050, 88.61° | observer | act_none (0.000) | act_none (0.000) | none |
| operator | Handoff, raise 1 | After | 0.50s | BeingRaised, siege_ladder_8m_rise 0.095, 85.65° | raiser | act_none (0.000) | act_none (0.000) | none |
| operator | Handoff, raise 1 | After | 0.50s | BeingRaised, siege_ladder_8m_rise 0.095, 85.65° | assistant | act_none (0.000) | act_usage_ladder_lift_from_right_1_start (0.125) | none |
| operator | Handoff, raise 1 | After | 0.50s | BeingRaised, siege_ladder_8m_rise 0.095, 85.65° | pusher | act_none (0.000) | act_none (0.000) | none |
| operator | Handoff, raise 1 | After | 0.50s | BeingRaised, siege_ladder_8m_rise 0.095, 85.65° | observer | act_none (0.000) | act_none (0.000) | none |
| operator | Handoff, raise 1 | After | 1.00s | BeingRaised, siege_ladder_8m_rise 0.172, 80.55° | raiser | act_none (0.000) | act_none (0.000) | none |
| operator | Handoff, raise 1 | After | 1.00s | BeingRaised, siege_ladder_8m_rise 0.172, 80.55° | assistant | act_none (0.000) | act_equip_bow_left_hip (0.133) | none |
| operator | Handoff, raise 1 | After | 1.00s | BeingRaised, siege_ladder_8m_rise 0.172, 80.55° | pusher | act_none (0.000) | act_none (0.000) | none |
| operator | Handoff, raise 1 | After | 1.00s | BeingRaised, siege_ladder_8m_rise 0.172, 80.55° | observer | act_none (0.000) | act_usage_ladder_lift_from_right_1_start (0.015) | none |
| operator | Handoff, wall landing 1 | After | 0.00s | BeingRaised, siege_ladder_8m_stop_wall_heavy 0.022, -28.75° | raiser | act_none (0.000) | act_none (0.000) | none |
| operator | Handoff, wall landing 1 | After | 0.00s | BeingRaised, siege_ladder_8m_stop_wall_heavy 0.022, -28.75° | assistant | act_none (0.000) | act_none (0.000) | none |
| operator | Handoff, wall landing 1 | After | 0.00s | BeingRaised, siege_ladder_8m_stop_wall_heavy 0.022, -28.75° | pusher | act_none (0.000) | act_none (0.000) | none |
| operator | Handoff, wall landing 1 | After | 0.00s | BeingRaised, siege_ladder_8m_stop_wall_heavy 0.022, -28.75° | observer | act_none (0.000) | act_usage_ladder_lift_from_right_1_end (0.764) | none |
| operator | Handoff, wall landing 1 | After | 0.25s | OnWall, siege_ladder_8m_stop_wall_heavy 0.200, -27.89° | raiser | act_none (0.000) | act_none (0.000) | none |
| operator | Handoff, wall landing 1 | After | 0.25s | OnWall, siege_ladder_8m_stop_wall_heavy 0.200, -27.89° | assistant | act_none (0.000) | act_none (0.000) | none |
| operator | Handoff, wall landing 1 | After | 0.25s | OnWall, siege_ladder_8m_stop_wall_heavy 0.200, -27.89° | pusher | act_none (0.000) | act_none (0.000) | none |
| operator | Handoff, wall landing 1 | After | 0.25s | OnWall, siege_ladder_8m_stop_wall_heavy 0.200, -27.89° | observer | act_none (0.000) | act_none (0.948) | none |
| operator | Handoff, wall landing 1 | After | 0.50s | OnWall, siege_ladder_8m_stop_wall_heavy 0.378, -28.74° | raiser | act_none (0.000) | act_none (0.000) | none |
| operator | Handoff, wall landing 1 | After | 0.50s | OnWall, siege_ladder_8m_stop_wall_heavy 0.378, -28.74° | assistant | act_none (0.000) | act_none (0.000) | none |
| operator | Handoff, wall landing 1 | After | 0.50s | OnWall, siege_ladder_8m_stop_wall_heavy 0.378, -28.74° | pusher | act_none (0.000) | act_none (0.000) | none |
| operator | Handoff, wall landing 1 | After | 0.50s | OnWall, siege_ladder_8m_stop_wall_heavy 0.378, -28.74° | observer | act_none (0.000) | act_none (0.000) | none |
| operator | Handoff, wall landing 1 | After | 1.00s | OnWall, siege_ladder_8m_stop_wall_heavy 0.511, -28.45° | raiser | act_none (0.000) | act_none (0.000) | none |
| operator | Handoff, wall landing 1 | After | 1.00s | OnWall, siege_ladder_8m_stop_wall_heavy 0.511, -28.45° | assistant | act_none (0.000) | act_none (0.000) | none |
| operator | Handoff, wall landing 1 | After | 1.00s | OnWall, siege_ladder_8m_stop_wall_heavy 0.511, -28.45° | pusher | act_none (0.000) | act_none (0.000) | none |
| operator | Handoff, wall landing 1 | After | 1.00s | OnWall, siege_ladder_8m_stop_wall_heavy 0.511, -28.45° | observer | act_none (0.000) | act_none (0.000) | none |
| observer | Mid-motion join, raise 1 | Before | 0.00s | BeingRaised, siege_ladder_8m_rise 0.269, 81.11° | raiser | act_none (0.000) | act_usage_ladder_lift_from_right_1_start (0.294) | none |
| observer | Mid-motion join, raise 1 | Before | 0.00s | BeingRaised, siege_ladder_8m_rise 0.269, 81.11° | assistant | act_none (0.000) | act_reload_bow_right (0.048) | none |
| observer | Mid-motion join, raise 1 | Before | 0.00s | BeingRaised, siege_ladder_8m_rise 0.269, 81.11° | pusher | act_none (0.000) | act_reload_bow_right (0.095) | none |
| observer | Mid-motion join, raise 1 | Before | 0.00s | BeingRaised, siege_ladder_8m_rise 0.269, 81.11° | observer | act_none (0.000) | act_none (0.000) | none |
| observer | Mid-motion join, raise 1 | Before | 0.25s | BeingRaised, siege_ladder_8m_rise 0.421, 74.13° | raiser | act_none (0.000) | act_usage_ladder_lift_from_right_1_start (0.347) | none |
| observer | Mid-motion join, raise 1 | Before | 0.25s | BeingRaised, siege_ladder_8m_rise 0.421, 74.13° | assistant | act_none (0.000) | act_reload_bow_right (0.221) | none |
| observer | Mid-motion join, raise 1 | Before | 0.25s | BeingRaised, siege_ladder_8m_rise 0.421, 74.13° | pusher | act_none (0.000) | act_reload_bow_right (0.269) | none |
| observer | Mid-motion join, raise 1 | Before | 0.25s | BeingRaised, siege_ladder_8m_rise 0.421, 74.13° | observer | act_none (0.000) | act_none (0.000) | none |
| observer | Mid-motion join, raise 1 | Before | 0.50s | BeingRaised, siege_ladder_8m_rise 0.459, 70.12° | raiser | act_none (0.000) | act_usage_ladder_lift_from_right_1_start (0.377) | none |
| observer | Mid-motion join, raise 1 | Before | 0.50s | BeingRaised, siege_ladder_8m_rise 0.459, 70.12° | assistant | act_none (0.000) | act_reload_bow_right (0.320) | none |
| observer | Mid-motion join, raise 1 | Before | 0.50s | BeingRaised, siege_ladder_8m_rise 0.459, 70.12° | pusher | act_none (0.000) | act_reload_bow_right (0.367) | none |
| observer | Mid-motion join, raise 1 | Before | 0.50s | BeingRaised, siege_ladder_8m_rise 0.459, 70.12° | observer | act_none (0.000) | act_none (0.000) | none |
| observer | Mid-motion join, raise 1 | Before | 1.00s | BeingRaised, siege_ladder_8m_rise 0.548, 58.13° | raiser | act_none (0.000) | act_usage_ladder_lift_from_right_1_start (0.472) | none |
| observer | Mid-motion join, raise 1 | Before | 1.00s | BeingRaised, siege_ladder_8m_rise 0.548, 58.13° | assistant | act_none (0.000) | act_reload_bow_right (0.627) | none |
| observer | Mid-motion join, raise 1 | Before | 1.00s | BeingRaised, siege_ladder_8m_rise 0.548, 58.13° | pusher | act_none (0.000) | act_reload_bow_right (0.675) | none |
| observer | Mid-motion join, raise 1 | Before | 1.00s | BeingRaised, siege_ladder_8m_rise 0.548, 58.13° | observer | act_none (0.000) | act_none (0.000) | none |
| observer | Mid-motion join, wall landing 1 | Before | 0.00s | BeingRaised, siege_ladder_8m_stop_wall_heavy 0.000, -28.54° | raiser | act_none (0.000) | act_none (0.731) | none |
| observer | Mid-motion join, wall landing 1 | Before | 0.00s | BeingRaised, siege_ladder_8m_stop_wall_heavy 0.000, -28.54° | assistant | act_none (0.000) | act_ready_continue_bow (0.320) | none |
| observer | Mid-motion join, wall landing 1 | Before | 0.00s | BeingRaised, siege_ladder_8m_stop_wall_heavy 0.000, -28.54° | pusher | act_none (0.000) | act_none (0.000) | none |
| observer | Mid-motion join, wall landing 1 | Before | 0.00s | BeingRaised, siege_ladder_8m_stop_wall_heavy 0.000, -28.54° | observer | act_none (0.000) | act_none (0.000) | none |
| observer | Mid-motion join, wall landing 1 | Before | 0.25s | OnWall, siege_ladder_8m_stop_wall_heavy 0.206, -27.83° | raiser | act_none (0.000) | act_none (0.899) | none |
| observer | Mid-motion join, wall landing 1 | Before | 0.25s | OnWall, siege_ladder_8m_stop_wall_heavy 0.206, -27.83° | assistant | act_none (0.000) | act_ready_continue_bow (0.384) | none |
| observer | Mid-motion join, wall landing 1 | Before | 0.25s | OnWall, siege_ladder_8m_stop_wall_heavy 0.206, -27.83° | pusher | act_none (0.000) | act_reload_bow_right (0.072) | none |
| observer | Mid-motion join, wall landing 1 | Before | 0.25s | OnWall, siege_ladder_8m_stop_wall_heavy 0.206, -27.83° | observer | act_none (0.000) | act_none (0.000) | none |
| observer | Mid-motion join, wall landing 1 | Before | 0.50s | OnWall, siege_ladder_8m_stop_wall_heavy 0.317, -28.11° | raiser | act_none (0.000) | act_none (0.000) | none |
| observer | Mid-motion join, wall landing 1 | Before | 0.50s | OnWall, siege_ladder_8m_stop_wall_heavy 0.317, -28.11° | assistant | act_none (0.000) | act_ready_continue_bow (0.428) | none |
| observer | Mid-motion join, wall landing 1 | Before | 0.50s | OnWall, siege_ladder_8m_stop_wall_heavy 0.317, -28.11° | pusher | act_none (0.000) | act_reload_bow_right (0.191) | none |
| observer | Mid-motion join, wall landing 1 | Before | 0.50s | OnWall, siege_ladder_8m_stop_wall_heavy 0.317, -28.11° | observer | act_none (0.000) | act_none (0.000) | none |
| observer | Mid-motion join, wall landing 1 | Before | 1.00s | OnWall, siege_ladder_8m_stop_wall_heavy 0.720, -28.54° | raiser | act_none (0.000) | act_none (0.000) | none |
| observer | Mid-motion join, wall landing 1 | Before | 1.00s | OnWall, siege_ladder_8m_stop_wall_heavy 0.720, -28.54° | assistant | act_none (0.000) | act_ready_continue_bow (0.542) | none |
| observer | Mid-motion join, wall landing 1 | Before | 1.00s | OnWall, siege_ladder_8m_stop_wall_heavy 0.720, -28.54° | pusher | act_none (0.000) | act_reload_bow_right (0.501) | none |
| observer | Mid-motion join, wall landing 1 | Before | 1.00s | OnWall, siege_ladder_8m_stop_wall_heavy 0.720, -28.54° | observer | act_none (0.000) | act_none (0.000) | none |
| observer | Defender push-back, push-back 1 | Before | 0.00s | BeingPushedBack, siege_ladder_8m_push_back 0.043, -28.54° | raiser | act_none (0.000) | act_none (0.000) | none |
| observer | Defender push-back, push-back 1 | Before | 0.00s | BeingPushedBack, siege_ladder_8m_push_back 0.043, -28.54° | assistant | act_none (0.000) | act_none (0.000) | none |
| observer | Defender push-back, push-back 1 | Before | 0.00s | BeingPushedBack, siege_ladder_8m_push_back 0.043, -28.54° | pusher | act_none (0.000) | act_none (1.000) | none |
| observer | Defender push-back, push-back 1 | Before | 0.00s | BeingPushedBack, siege_ladder_8m_push_back 0.043, -28.54° | observer | act_none (0.000) | act_none (0.000) | none |
| observer | Defender push-back, push-back 1 | Before | 0.25s | BeingPushedBack, siege_ladder_8m_push_back 0.081, -28.53° | raiser | act_none (0.000) | act_none (0.000) | none |
| observer | Defender push-back, push-back 1 | Before | 0.25s | BeingPushedBack, siege_ladder_8m_push_back 0.081, -28.53° | assistant | act_none (0.000) | act_none (0.000) | none |
| observer | Defender push-back, push-back 1 | Before | 0.25s | BeingPushedBack, siege_ladder_8m_push_back 0.081, -28.53° | pusher | act_none (0.000) | act_none (0.000) | none |
| observer | Defender push-back, push-back 1 | Before | 0.25s | BeingPushedBack, siege_ladder_8m_push_back 0.081, -28.53° | observer | act_none (0.000) | act_none (0.000) | none |
| observer | Defender push-back, push-back 1 | Before | 0.50s | BeingPushedBack, siege_ladder_8m_push_back 0.114, -28.53° | raiser | act_none (0.000) | act_none (0.000) | none |
| observer | Defender push-back, push-back 1 | Before | 0.50s | BeingPushedBack, siege_ladder_8m_push_back 0.114, -28.53° | assistant | act_none (0.000) | act_none (0.000) | none |
| observer | Defender push-back, push-back 1 | Before | 0.50s | BeingPushedBack, siege_ladder_8m_push_back 0.114, -28.53° | pusher | act_none (0.000) | act_none (0.000) | none |
| observer | Defender push-back, push-back 1 | Before | 0.50s | BeingPushedBack, siege_ladder_8m_push_back 0.114, -28.53° | observer | act_none (0.000) | act_none (0.000) | none |
| observer | Defender push-back, push-back 1 | Before | 1.00s | BeingPushedBack, siege_ladder_8m_push_back 0.181, -28.52° | raiser | act_none (0.000) | act_none (0.000) | none |
| observer | Defender push-back, push-back 1 | Before | 1.00s | BeingPushedBack, siege_ladder_8m_push_back 0.181, -28.52° | assistant | act_none (0.000) | act_none (0.000) | none |
| observer | Defender push-back, push-back 1 | Before | 1.00s | BeingPushedBack, siege_ladder_8m_push_back 0.181, -28.52° | pusher | act_none (0.000) | act_none (0.000) | none |
| observer | Defender push-back, push-back 1 | Before | 1.00s | BeingPushedBack, siege_ladder_8m_push_back 0.181, -28.52° | observer | act_none (0.000) | act_none (0.000) | none |
| observer | Defender push-back, ground landing 1 | Before | 0.00s | BeingPushedBack, siege_ladder_8m_stop_ground_heavy 0.033, 89.77° | raiser | act_none (0.000) | act_none (0.000) | none |
| observer | Defender push-back, ground landing 1 | Before | 0.00s | BeingPushedBack, siege_ladder_8m_stop_ground_heavy 0.033, 89.77° | assistant | act_none (0.000) | act_none (0.000) | none |
| observer | Defender push-back, ground landing 1 | Before | 0.00s | BeingPushedBack, siege_ladder_8m_stop_ground_heavy 0.033, 89.77° | pusher | act_none (0.000) | act_reload_bow_right (0.640) | none |
| observer | Defender push-back, ground landing 1 | Before | 0.00s | BeingPushedBack, siege_ladder_8m_stop_ground_heavy 0.033, 89.77° | observer | act_none (0.000) | act_none (0.000) | none |
| observer | Defender push-back, ground landing 1 | Before | 0.25s | OnLand, siege_ladder_8m_stop_ground_heavy 0.296, 89.43° | raiser | act_none (0.000) | act_none (0.000) | none |
| observer | Defender push-back, ground landing 1 | Before | 0.25s | OnLand, siege_ladder_8m_stop_ground_heavy 0.296, 89.43° | assistant | act_none (0.000) | act_none (0.000) | none |
| observer | Defender push-back, ground landing 1 | Before | 0.25s | OnLand, siege_ladder_8m_stop_ground_heavy 0.296, 89.43° | pusher | act_none (0.000) | act_reload_bow_right (0.828) | none |
| observer | Defender push-back, ground landing 1 | Before | 0.25s | OnLand, siege_ladder_8m_stop_ground_heavy 0.296, 89.43° | observer | act_none (0.000) | act_none (0.000) | none |
| observer | Defender push-back, ground landing 1 | Before | 0.50s | OnLand, siege_ladder_8m_stop_ground_heavy 0.533, 89.69° | raiser | act_none (0.000) | act_none (0.000) | none |
| observer | Defender push-back, ground landing 1 | Before | 0.50s | OnLand, siege_ladder_8m_stop_ground_heavy 0.533, 89.69° | assistant | act_none (0.000) | act_none (0.000) | none |
| observer | Defender push-back, ground landing 1 | Before | 0.50s | OnLand, siege_ladder_8m_stop_ground_heavy 0.533, 89.69° | pusher | act_none (0.000) | act_none (0.994) | none |
| observer | Defender push-back, ground landing 1 | Before | 0.50s | OnLand, siege_ladder_8m_stop_ground_heavy 0.533, 89.69° | observer | act_none (0.000) | act_none (0.000) | none |
| observer | Defender push-back, ground landing 1 | Before | 1.00s | OnLand, siege_ladder_8m_stop_ground_heavy 1.000, 89.88° | raiser | act_none (0.000) | act_none (0.000) | none |
| observer | Defender push-back, ground landing 1 | Before | 1.00s | OnLand, siege_ladder_8m_stop_ground_heavy 1.000, 89.88° | assistant | act_none (0.000) | act_none (0.000) | none |
| observer | Defender push-back, ground landing 1 | Before | 1.00s | OnLand, siege_ladder_8m_stop_ground_heavy 1.000, 89.88° | pusher | act_none (0.000) | act_none (0.000) | none |
| observer | Defender push-back, ground landing 1 | Before | 1.00s | OnLand, siege_ladder_8m_stop_ground_heavy 1.000, 89.88° | observer | act_none (0.000) | act_none (0.000) | none |
| observer | Interrupted raise, raise 1 | Before | 0.00s | BeingRaised, siege_ladder_8m_rise 0.045, 88.90° | raiser | act_none (0.000) | act_usage_ladder_lift_from_right_1_start (0.072) | none |
| observer | Interrupted raise, raise 1 | Before | 0.00s | BeingRaised, siege_ladder_8m_rise 0.045, 88.90° | assistant | act_none (0.000) | act_usage_ladder_lift_from_left_1_start (0.022) | none |
| observer | Interrupted raise, raise 1 | Before | 0.00s | BeingRaised, siege_ladder_8m_rise 0.045, 88.90° | pusher | act_none (0.000) | act_none (0.000) | none |
| observer | Interrupted raise, raise 1 | Before | 0.00s | BeingRaised, siege_ladder_8m_rise 0.045, 88.90° | observer | act_none (0.000) | act_none (0.000) | none |
| observer | Interrupted raise, raise 1 | Before | 0.25s | BeingRaised, siege_ladder_8m_rise 0.108, 84.69° | raiser | act_none (0.000) | act_usage_ladder_lift_from_right_1_start (0.131) | none |
| observer | Interrupted raise, raise 1 | Before | 0.25s | BeingRaised, siege_ladder_8m_rise 0.108, 84.69° | assistant | act_none (0.000) | act_usage_ladder_lift_from_left_1_start (0.080) | none |
| observer | Interrupted raise, raise 1 | Before | 0.25s | BeingRaised, siege_ladder_8m_rise 0.108, 84.69° | pusher | act_jump_loop (0.167) | act_none (0.000) | none |
| observer | Interrupted raise, raise 1 | Before | 0.25s | BeingRaised, siege_ladder_8m_rise 0.108, 84.69° | observer | act_none (0.000) | act_none (0.000) | none |
| observer | Interrupted raise, raise 1 | Before | 0.50s | BeingPushedBack, siege_ladder_8m_idle 0.167, 82.56° | raiser | act_none (0.000) | act_usage_ladder_lift_from_right_1_start (0.182) | none |
| observer | Interrupted raise, raise 1 | Before | 0.50s | BeingPushedBack, siege_ladder_8m_idle 0.167, 82.56° | assistant | act_none (0.000) | act_usage_ladder_lift_from_left_1_start (0.132) | none |
| observer | Interrupted raise, raise 1 | Before | 0.50s | BeingPushedBack, siege_ladder_8m_idle 0.167, 82.56° | pusher | act_jump_loop (0.401) | act_none (0.000) | none |
| observer | Interrupted raise, raise 1 | Before | 0.50s | BeingPushedBack, siege_ladder_8m_idle 0.167, 82.56° | observer | act_none (0.000) | act_none (0.000) | none |
| observer | Interrupted raise, raise 1 | Before | 1.00s | BeingPushedBack, siege_ladder_8m_stop_ground_heavy 0.067, 89.68° | raiser | act_none (0.000) | act_usage_ladder_lift_from_right_1_start (0.293) | none |
| observer | Interrupted raise, raise 1 | Before | 1.00s | BeingPushedBack, siege_ladder_8m_stop_ground_heavy 0.067, 89.68° | assistant | act_none (0.000) | act_usage_ladder_lift_from_left_1_start (0.243) | none |
| observer | Interrupted raise, raise 1 | Before | 1.00s | BeingPushedBack, siege_ladder_8m_stop_ground_heavy 0.067, 89.68° | pusher | act_none (1.000) | act_none (0.000) | none |
| observer | Interrupted raise, raise 1 | Before | 1.00s | BeingPushedBack, siege_ladder_8m_stop_ground_heavy 0.067, 89.68° | observer | act_none (0.000) | act_none (0.000) | none |
| observer | Interrupted raise, ground landing 1 | Before | 0.00s | BeingPushedBack, siege_ladder_8m_stop_ground_heavy 0.067, 89.68° | raiser | act_none (0.000) | act_usage_ladder_lift_from_right_1_start (0.286) | none |
| observer | Interrupted raise, ground landing 1 | Before | 0.00s | BeingPushedBack, siege_ladder_8m_stop_ground_heavy 0.067, 89.68° | assistant | act_none (0.000) | act_usage_ladder_lift_from_left_1_start (0.236) | none |
| observer | Interrupted raise, ground landing 1 | Before | 0.00s | BeingPushedBack, siege_ladder_8m_stop_ground_heavy 0.067, 89.68° | pusher | act_none (1.000) | act_none (0.000) | none |
| observer | Interrupted raise, ground landing 1 | Before | 0.00s | BeingPushedBack, siege_ladder_8m_stop_ground_heavy 0.067, 89.68° | observer | act_none (0.000) | act_none (0.000) | none |
| observer | Interrupted raise, ground landing 1 | Before | 0.25s | OnLand, siege_ladder_8m_stop_ground_heavy 0.333, 89.46° | raiser | act_none (0.000) | act_none (0.345) | none |
| observer | Interrupted raise, ground landing 1 | Before | 0.25s | OnLand, siege_ladder_8m_stop_ground_heavy 0.333, 89.46° | assistant | act_none (0.000) | act_usage_ladder_lift_from_left_1_start (0.294) | none |
| observer | Interrupted raise, ground landing 1 | Before | 0.25s | OnLand, siege_ladder_8m_stop_ground_heavy 0.333, 89.46° | pusher | act_none (0.000) | act_none (0.000) | none |
| observer | Interrupted raise, ground landing 1 | Before | 0.25s | OnLand, siege_ladder_8m_stop_ground_heavy 0.333, 89.46° | observer | act_none (0.000) | act_none (0.000) | none |
| observer | Interrupted raise, ground landing 1 | Before | 0.50s | OnLand, siege_ladder_8m_stop_ground_heavy 0.533, 89.69° | raiser | act_none (0.000) | act_none (0.000) | none |
| observer | Interrupted raise, ground landing 1 | Before | 0.50s | OnLand, siege_ladder_8m_stop_ground_heavy 0.533, 89.69° | assistant | act_none (0.000) | act_usage_ladder_lift_from_right_1_start (0.015) | none |
| observer | Interrupted raise, ground landing 1 | Before | 0.50s | OnLand, siege_ladder_8m_stop_ground_heavy 0.533, 89.69° | pusher | act_none (0.000) | act_none (0.000) | none |
| observer | Interrupted raise, ground landing 1 | Before | 0.50s | OnLand, siege_ladder_8m_stop_ground_heavy 0.533, 89.69° | observer | act_none (0.000) | act_none (0.000) | none |
| observer | Interrupted raise, ground landing 1 | Before | 1.00s | BeingRaised, siege_ladder_8m_rise 0.089, 86.05° | raiser | act_none (0.000) | act_none (0.000) | none |
| observer | Interrupted raise, ground landing 1 | Before | 1.00s | BeingRaised, siege_ladder_8m_rise 0.089, 86.05° | assistant | act_none (0.000) | act_usage_ladder_lift_from_right_1_start (0.123) | none |
| observer | Interrupted raise, ground landing 1 | Before | 1.00s | BeingRaised, siege_ladder_8m_rise 0.089, 86.05° | pusher | act_none (0.000) | act_none (0.000) | none |
| observer | Interrupted raise, ground landing 1 | Before | 1.00s | BeingRaised, siege_ladder_8m_rise 0.089, 86.05° | observer | act_none (0.000) | act_none (0.000) | none |
| observer | Handoff, raise 1 | Before | 0.00s | BeingRaised, siege_ladder_8m_rise 0.011, 89.97° | raiser | act_none (0.000) | act_none (0.000) | none |
| observer | Handoff, raise 1 | Before | 0.00s | BeingRaised, siege_ladder_8m_rise 0.011, 89.97° | assistant | act_none (0.000) | act_usage_ladder_lift_from_right_1_start (0.022) | none |
| observer | Handoff, raise 1 | Before | 0.00s | BeingRaised, siege_ladder_8m_rise 0.011, 89.97° | pusher | act_none (0.000) | act_none (0.000) | none |
| observer | Handoff, raise 1 | Before | 0.00s | BeingRaised, siege_ladder_8m_rise 0.011, 89.97° | observer | act_none (0.000) | act_none (0.000) | none |
| observer | Handoff, raise 1 | Before | 0.25s | BeingRaised, siege_ladder_8m_rise 0.049, 88.67° | raiser | act_none (0.000) | act_none (0.000) | none |
| observer | Handoff, raise 1 | Before | 0.25s | BeingRaised, siege_ladder_8m_rise 0.049, 88.67° | assistant | act_none (0.000) | act_usage_ladder_lift_from_right_1_start (0.079) | none |
| observer | Handoff, raise 1 | Before | 0.25s | BeingRaised, siege_ladder_8m_rise 0.049, 88.67° | pusher | act_none (0.000) | act_none (0.000) | none |
| observer | Handoff, raise 1 | Before | 0.25s | BeingRaised, siege_ladder_8m_rise 0.049, 88.67° | observer | act_none (0.000) | act_none (0.000) | none |
| observer | Handoff, raise 1 | Before | 0.50s | BeingRaised, siege_ladder_8m_rise 0.089, 86.05° | raiser | act_none (0.000) | act_none (0.000) | none |
| observer | Handoff, raise 1 | Before | 0.50s | BeingRaised, siege_ladder_8m_rise 0.089, 86.05° | assistant | act_none (0.000) | act_usage_ladder_lift_from_right_1_start (0.130) | none |
| observer | Handoff, raise 1 | Before | 0.50s | BeingRaised, siege_ladder_8m_rise 0.089, 86.05° | pusher | act_none (0.000) | act_none (0.000) | none |
| observer | Handoff, raise 1 | Before | 0.50s | BeingRaised, siege_ladder_8m_rise 0.089, 86.05° | observer | act_none (0.000) | act_none (0.000) | none |
| observer | Handoff, raise 1 | Before | 1.00s | BeingRaised, siege_ladder_8m_rise 0.177, 80.39° | raiser | act_none (0.000) | act_none (0.000) | none |
| observer | Handoff, raise 1 | Before | 1.00s | BeingRaised, siege_ladder_8m_rise 0.177, 80.39° | assistant | act_none (0.000) | act_usage_ladder_lift_from_right_1_start (0.244) | none |
| observer | Handoff, raise 1 | Before | 1.00s | BeingRaised, siege_ladder_8m_rise 0.177, 80.39° | pusher | act_none (0.000) | act_none (0.000) | none |
| observer | Handoff, raise 1 | Before | 1.00s | BeingRaised, siege_ladder_8m_rise 0.177, 80.39° | observer | act_none (0.000) | act_usage_ladder_lift_from_right_1_start (0.262) | none |
| observer | Handoff, wall landing 1 | Before | 0.00s | OnWall, siege_ladder_8m_stop_wall_heavy 0.000, -28.54° | raiser | act_none (0.000) | act_none (0.000) | none |
| observer | Handoff, wall landing 1 | Before | 0.00s | OnWall, siege_ladder_8m_stop_wall_heavy 0.000, -28.54° | assistant | act_none (0.000) | act_none (0.000) | none |
| observer | Handoff, wall landing 1 | Before | 0.00s | OnWall, siege_ladder_8m_stop_wall_heavy 0.000, -28.54° | pusher | act_none (0.000) | act_none (0.000) | none |
| observer | Handoff, wall landing 1 | Before | 0.00s | OnWall, siege_ladder_8m_stop_wall_heavy 0.000, -28.54° | observer | act_none (0.000) | act_usage_ladder_lift_from_right_1_end (0.754) | none |
| observer | Handoff, wall landing 1 | Before | 0.25s | OnWall, siege_ladder_8m_stop_wall_heavy 0.175, -28.24° | raiser | act_none (0.000) | act_none (0.000) | none |
| observer | Handoff, wall landing 1 | Before | 0.25s | OnWall, siege_ladder_8m_stop_wall_heavy 0.175, -28.24° | assistant | act_none (0.000) | act_none (0.000) | none |
| observer | Handoff, wall landing 1 | Before | 0.25s | OnWall, siege_ladder_8m_stop_wall_heavy 0.175, -28.24° | pusher | act_none (0.000) | act_none (0.000) | none |
| observer | Handoff, wall landing 1 | Before | 0.25s | OnWall, siege_ladder_8m_stop_wall_heavy 0.175, -28.24° | observer | act_none (0.000) | act_none (0.935) | none |
| observer | Handoff, wall landing 1 | Before | 0.50s | OnWall, siege_ladder_8m_stop_wall_heavy 0.353, -28.50° | raiser | act_none (0.000) | act_none (0.000) | none |
| observer | Handoff, wall landing 1 | Before | 0.50s | OnWall, siege_ladder_8m_stop_wall_heavy 0.353, -28.50° | assistant | act_none (0.000) | act_none (0.000) | none |
| observer | Handoff, wall landing 1 | Before | 0.50s | OnWall, siege_ladder_8m_stop_wall_heavy 0.353, -28.50° | pusher | act_none (0.000) | act_none (0.000) | none |
| observer | Handoff, wall landing 1 | Before | 0.50s | OnWall, siege_ladder_8m_stop_wall_heavy 0.353, -28.50° | observer | act_none (0.000) | act_none (0.000) | none |
| observer | Handoff, wall landing 1 | Before | 1.00s | OnWall, siege_ladder_8m_stop_wall_heavy 0.683, -28.50° | raiser | act_none (0.000) | act_none (0.000) | none |
| observer | Handoff, wall landing 1 | Before | 1.00s | OnWall, siege_ladder_8m_stop_wall_heavy 0.683, -28.50° | assistant | act_none (0.000) | act_none (0.000) | none |
| observer | Handoff, wall landing 1 | Before | 1.00s | OnWall, siege_ladder_8m_stop_wall_heavy 0.683, -28.50° | pusher | act_none (0.000) | act_none (0.000) | none |
| observer | Handoff, wall landing 1 | Before | 1.00s | OnWall, siege_ladder_8m_stop_wall_heavy 0.683, -28.50° | observer | act_none (0.000) | act_none (0.000) | none |
| observer | Mid-motion join, raise 1 | After | 0.00s | BeingRaised, siege_ladder_8m_rise 0.168, 80.74° | raiser | act_none (0.000) | act_usage_ladder_lift_from_right_1_start (0.251) | none |
| observer | Mid-motion join, raise 1 | After | 0.00s | BeingRaised, siege_ladder_8m_rise 0.168, 80.74° | assistant | act_none (0.000) | act_reload_bow_right (0.048) | none |
| observer | Mid-motion join, raise 1 | After | 0.00s | BeingRaised, siege_ladder_8m_rise 0.168, 80.74° | pusher | act_none (0.000) | act_reload_bow_right (0.095) | none |
| observer | Mid-motion join, raise 1 | After | 0.00s | BeingRaised, siege_ladder_8m_rise 0.168, 80.74° | observer | act_none (0.000) | act_none (0.000) | none |
| observer | Mid-motion join, raise 1 | After | 0.25s | BeingRaised, siege_ladder_8m_rise 0.365, 78.59° | raiser | act_none (0.000) | act_usage_ladder_lift_from_right_1_start (0.310) | none |
| observer | Mid-motion join, raise 1 | After | 0.25s | BeingRaised, siege_ladder_8m_rise 0.365, 78.59° | assistant | act_none (0.000) | act_reload_bow_right (0.119) | none |
| observer | Mid-motion join, raise 1 | After | 0.25s | BeingRaised, siege_ladder_8m_rise 0.365, 78.59° | pusher | act_none (0.000) | act_reload_bow_right (0.286) | none |
| observer | Mid-motion join, raise 1 | After | 0.25s | BeingRaised, siege_ladder_8m_rise 0.365, 78.59° | observer | act_none (0.000) | act_none (0.000) | none |
| observer | Mid-motion join, raise 1 | After | 0.50s | BeingRaised, siege_ladder_8m_rise 0.413, 74.93° | raiser | act_none (0.000) | act_usage_ladder_lift_from_right_1_start (0.366) | none |
| observer | Mid-motion join, raise 1 | After | 0.50s | BeingRaised, siege_ladder_8m_rise 0.413, 74.93° | assistant | act_none (0.000) | act_reload_bow_right (0.348) | none |
| observer | Mid-motion join, raise 1 | After | 0.50s | BeingRaised, siege_ladder_8m_rise 0.413, 74.93° | pusher | act_none (0.000) | act_reload_bow_right (0.137) | none |
| observer | Mid-motion join, raise 1 | After | 0.50s | BeingRaised, siege_ladder_8m_rise 0.413, 74.93° | observer | act_none (0.000) | act_none (0.000) | none |
| observer | Mid-motion join, raise 1 | After | 1.00s | BeingRaised, siege_ladder_8m_rise 0.487, 66.74° | raiser | act_none (0.000) | act_usage_ladder_lift_from_right_1_start (0.479) | none |
| observer | Mid-motion join, raise 1 | After | 1.00s | BeingRaised, siege_ladder_8m_rise 0.487, 66.74° | assistant | act_none (0.000) | act_none (0.806) | none |
| observer | Mid-motion join, raise 1 | After | 1.00s | BeingRaised, siege_ladder_8m_rise 0.487, 66.74° | pusher | act_none (0.000) | act_reload_bow_right (0.504) | none |
| observer | Mid-motion join, raise 1 | After | 1.00s | BeingRaised, siege_ladder_8m_rise 0.487, 66.74° | observer | act_none (0.000) | act_none (0.000) | none |
| observer | Mid-motion join, wall landing 1 | After | 0.00s | OnWall, siege_ladder_8m_stop_wall_heavy 0.044, -29.11° | raiser | act_none (0.000) | act_none (0.794) | none |
| observer | Mid-motion join, wall landing 1 | After | 0.00s | OnWall, siege_ladder_8m_stop_wall_heavy 0.044, -29.11° | assistant | act_none (0.000) | act_reload_bow_right (0.690) | none |
| observer | Mid-motion join, wall landing 1 | After | 0.00s | OnWall, siege_ladder_8m_stop_wall_heavy 0.044, -29.11° | pusher | act_none (0.000) | act_none (0.000) | none |
| observer | Mid-motion join, wall landing 1 | After | 0.00s | OnWall, siege_ladder_8m_stop_wall_heavy 0.044, -29.11° | observer | act_none (0.000) | act_none (0.000) | none |
| observer | Mid-motion join, wall landing 1 | After | 0.25s | OnWall, siege_ladder_8m_stop_wall_heavy 0.193, -27.98° | raiser | act_none (0.000) | act_none (0.948) | none |
| observer | Mid-motion join, wall landing 1 | After | 0.25s | OnWall, siege_ladder_8m_stop_wall_heavy 0.193, -27.98° | assistant | act_none (0.000) | act_none (0.890) | none |
| observer | Mid-motion join, wall landing 1 | After | 0.25s | OnWall, siege_ladder_8m_stop_wall_heavy 0.193, -27.98° | pusher | act_none (0.000) | act_none (0.000) | none |
| observer | Mid-motion join, wall landing 1 | After | 0.25s | OnWall, siege_ladder_8m_stop_wall_heavy 0.193, -27.98° | observer | act_none (0.000) | act_none (0.000) | none |
| observer | Mid-motion join, wall landing 1 | After | 0.50s | OnWall, siege_ladder_8m_stop_wall_heavy 0.365, -28.62° | raiser | act_none (0.000) | act_none (0.000) | none |
| observer | Mid-motion join, wall landing 1 | After | 0.50s | OnWall, siege_ladder_8m_stop_wall_heavy 0.365, -28.62° | assistant | act_none (0.000) | act_ready_bow (0.394) | none |
| observer | Mid-motion join, wall landing 1 | After | 0.50s | OnWall, siege_ladder_8m_stop_wall_heavy 0.365, -28.62° | pusher | act_none (0.000) | act_none (0.000) | none |
| observer | Mid-motion join, wall landing 1 | After | 0.50s | OnWall, siege_ladder_8m_stop_wall_heavy 0.365, -28.62° | observer | act_none (0.000) | act_none (0.000) | none |
| observer | Mid-motion join, wall landing 1 | After | 1.00s | OnWall, siege_ladder_8m_stop_wall_heavy 0.700, -28.54° | raiser | act_none (0.000) | act_none (0.000) | none |
| observer | Mid-motion join, wall landing 1 | After | 1.00s | OnWall, siege_ladder_8m_stop_wall_heavy 0.700, -28.54° | assistant | act_none (0.000) | act_ready_continue_bow (0.024) | none |
| observer | Mid-motion join, wall landing 1 | After | 1.00s | OnWall, siege_ladder_8m_stop_wall_heavy 0.700, -28.54° | pusher | act_none (0.000) | act_none (0.000) | none |
| observer | Mid-motion join, wall landing 1 | After | 1.00s | OnWall, siege_ladder_8m_stop_wall_heavy 0.700, -28.54° | observer | act_none (0.000) | act_none (0.000) | none |
| observer | Defender push-back, push-back 1 | After | 0.00s | BeingPushedBack, siege_ladder_8m_push_back 0.013, -28.54° | raiser | act_none (0.000) | act_none (0.000) | none |
| observer | Defender push-back, push-back 1 | After | 0.00s | BeingPushedBack, siege_ladder_8m_push_back 0.013, -28.54° | assistant | act_none (0.000) | act_ready_continue_bow (0.221) | none |
| observer | Defender push-back, push-back 1 | After | 0.00s | BeingPushedBack, siege_ladder_8m_push_back 0.013, -28.54° | pusher | act_none (0.000) | act_usage_ladder_pick_up_fork_end (0.633) | none |
| observer | Defender push-back, push-back 1 | After | 0.00s | BeingPushedBack, siege_ladder_8m_push_back 0.013, -28.54° | observer | act_none (0.000) | act_none (0.000) | none |
| observer | Defender push-back, push-back 1 | After | 0.25s | BeingPushedBack, siege_ladder_8m_push_back 0.045, -28.54° | raiser | act_none (0.000) | act_none (0.000) | none |
| observer | Defender push-back, push-back 1 | After | 0.25s | BeingPushedBack, siege_ladder_8m_push_back 0.045, -28.54° | assistant | act_none (0.000) | act_none (0.874) | none |
| observer | Defender push-back, push-back 1 | After | 0.25s | BeingPushedBack, siege_ladder_8m_push_back 0.045, -28.54° | pusher | act_none (0.000) | act_none (1.000) | none |
| observer | Defender push-back, push-back 1 | After | 0.25s | BeingPushedBack, siege_ladder_8m_push_back 0.045, -28.54° | observer | act_none (0.000) | act_none (0.000) | none |
| observer | Defender push-back, push-back 1 | After | 0.50s | BeingPushedBack, siege_ladder_8m_push_back 0.089, -28.53° | raiser | act_none (0.000) | act_none (0.000) | none |
| observer | Defender push-back, push-back 1 | After | 0.50s | BeingPushedBack, siege_ladder_8m_push_back 0.089, -28.53° | assistant | act_none (0.000) | act_none (0.000) | none |
| observer | Defender push-back, push-back 1 | After | 0.50s | BeingPushedBack, siege_ladder_8m_push_back 0.089, -28.53° | pusher | act_none (0.000) | act_none (0.000) | none |
| observer | Defender push-back, push-back 1 | After | 0.50s | BeingPushedBack, siege_ladder_8m_push_back 0.089, -28.53° | observer | act_none (0.000) | act_none (0.000) | none |
| observer | Defender push-back, push-back 1 | After | 1.00s | BeingPushedBack, siege_ladder_8m_push_back 0.156, -28.53° | raiser | act_none (0.000) | act_none (0.000) | none |
| observer | Defender push-back, push-back 1 | After | 1.00s | BeingPushedBack, siege_ladder_8m_push_back 0.156, -28.53° | assistant | act_none (0.000) | act_none (0.000) | none |
| observer | Defender push-back, push-back 1 | After | 1.00s | BeingPushedBack, siege_ladder_8m_push_back 0.156, -28.53° | pusher | act_none (0.000) | act_none (0.000) | none |
| observer | Defender push-back, push-back 1 | After | 1.00s | BeingPushedBack, siege_ladder_8m_push_back 0.156, -28.53° | observer | act_none (0.000) | act_none (0.000) | none |
| observer | Defender push-back, ground landing 1 | After | 0.00s | OnLand, siege_ladder_8m_stop_ground_heavy 0.098, 89.59° | raiser | act_none (0.000) | act_none (0.000) | none |
| observer | Defender push-back, ground landing 1 | After | 0.00s | OnLand, siege_ladder_8m_stop_ground_heavy 0.098, 89.59° | assistant | act_none (0.000) | act_release_bow (0.397) | none |
| observer | Defender push-back, ground landing 1 | After | 0.00s | OnLand, siege_ladder_8m_stop_ground_heavy 0.098, 89.59° | pusher | act_none (0.000) | act_reload_bow_right (0.691) | none |
| observer | Defender push-back, ground landing 1 | After | 0.00s | OnLand, siege_ladder_8m_stop_ground_heavy 0.098, 89.59° | observer | act_none (0.000) | act_none (0.000) | none |
| observer | Defender push-back, ground landing 1 | After | 0.25s | OnLand, siege_ladder_8m_stop_ground_heavy 0.329, 89.46° | raiser | act_none (0.000) | act_none (0.000) | none |
| observer | Defender push-back, ground landing 1 | After | 0.25s | OnLand, siege_ladder_8m_stop_ground_heavy 0.329, 89.46° | assistant | act_none (0.000) | act_reload_bow_right (0.237) | none |
| observer | Defender push-back, ground landing 1 | After | 0.25s | OnLand, siege_ladder_8m_stop_ground_heavy 0.329, 89.46° | pusher | act_none (0.000) | act_none (0.881) | none |
| observer | Defender push-back, ground landing 1 | After | 0.25s | OnLand, siege_ladder_8m_stop_ground_heavy 0.329, 89.46° | observer | act_none (0.000) | act_none (0.000) | none |
| observer | Defender push-back, ground landing 1 | After | 0.50s | OnLand, siege_ladder_8m_stop_ground_heavy 0.595, 89.72° | raiser | act_none (0.000) | act_none (0.000) | none |
| observer | Defender push-back, ground landing 1 | After | 0.50s | OnLand, siege_ladder_8m_stop_ground_heavy 0.595, 89.72° | assistant | act_none (0.000) | act_reload_bow_right (0.444) | none |
| observer | Defender push-back, ground landing 1 | After | 0.50s | OnLand, siege_ladder_8m_stop_ground_heavy 0.595, 89.72° | pusher | act_none (0.000) | act_none (1.000) | none |
| observer | Defender push-back, ground landing 1 | After | 0.50s | OnLand, siege_ladder_8m_stop_ground_heavy 0.595, 89.72° | observer | act_none (0.000) | act_none (0.000) | none |
| observer | Defender push-back, ground landing 1 | After | 1.00s | OnLand, siege_ladder_8m_stop_ground_heavy 1.000, 89.88° | raiser | act_none (0.000) | act_none (0.000) | none |
| observer | Defender push-back, ground landing 1 | After | 1.00s | OnLand, siege_ladder_8m_stop_ground_heavy 1.000, 89.88° | assistant | act_none (0.000) | act_reload_bow_right (0.896) | none |
| observer | Defender push-back, ground landing 1 | After | 1.00s | OnLand, siege_ladder_8m_stop_ground_heavy 1.000, 89.88° | pusher | act_none (0.000) | act_none (0.000) | none |
| observer | Defender push-back, ground landing 1 | After | 1.00s | OnLand, siege_ladder_8m_stop_ground_heavy 1.000, 89.88° | observer | act_none (0.000) | act_none (0.000) | none |
| observer | Interrupted raise, raise 1 | After | 0.00s | BeingRaised, siege_ladder_8m_rise 0.011, 89.97° | raiser | act_none (0.000) | act_usage_ladder_lift_from_right_1_start (0.015) | none |
| observer | Interrupted raise, raise 1 | After | 0.00s | BeingRaised, siege_ladder_8m_rise 0.011, 89.97° | assistant | act_none (0.000) | act_none (0.000) | none |
| observer | Interrupted raise, raise 1 | After | 0.00s | BeingRaised, siege_ladder_8m_rise 0.011, 89.97° | pusher | act_none (0.000) | act_none (0.000) | none |
| observer | Interrupted raise, raise 1 | After | 0.00s | BeingRaised, siege_ladder_8m_rise 0.011, 89.97° | observer | act_none (0.000) | act_none (0.000) | none |
| observer | Interrupted raise, raise 1 | After | 0.25s | BeingRaised, siege_ladder_8m_rise 0.048, 88.71° | raiser | act_none (0.000) | act_usage_ladder_lift_from_right_1_start (0.064) | none |
| observer | Interrupted raise, raise 1 | After | 0.25s | BeingRaised, siege_ladder_8m_rise 0.048, 88.71° | assistant | act_none (0.000) | act_none (0.000) | none |
| observer | Interrupted raise, raise 1 | After | 0.25s | BeingRaised, siege_ladder_8m_rise 0.048, 88.71° | pusher | act_none (0.000) | act_none (0.000) | none |
| observer | Interrupted raise, raise 1 | After | 0.25s | BeingRaised, siege_ladder_8m_rise 0.048, 88.71° | observer | act_none (0.000) | act_none (0.000) | none |
| observer | Interrupted raise, raise 1 | After | 0.50s | BeingRaised, siege_ladder_8m_rise 0.107, 84.75° | raiser | act_none (0.000) | act_usage_ladder_lift_from_right_1_start (0.129) | none |
| observer | Interrupted raise, raise 1 | After | 0.50s | BeingRaised, siege_ladder_8m_rise 0.107, 84.75° | assistant | act_none (0.000) | act_usage_ladder_lift_from_left_1_start (0.072) | none |
| observer | Interrupted raise, raise 1 | After | 0.50s | BeingRaised, siege_ladder_8m_rise 0.107, 84.75° | pusher | act_none (0.000) | act_none (0.000) | none |
| observer | Interrupted raise, raise 1 | After | 0.50s | BeingRaised, siege_ladder_8m_rise 0.107, 84.75° | observer | act_none (0.000) | act_none (0.000) | none |
| observer | Interrupted raise, raise 1 | After | 1.00s | BeingPushedBack, siege_ladder_8m_idle 0.483, 89.50° | raiser | act_none (0.000) | act_usage_ladder_lift_from_right_1_start (0.235) | none |
| observer | Interrupted raise, raise 1 | After | 1.00s | BeingPushedBack, siege_ladder_8m_idle 0.483, 89.50° | assistant | act_none (0.000) | act_usage_ladder_lift_from_left_1_start (0.179) | none |
| observer | Interrupted raise, raise 1 | After | 1.00s | BeingPushedBack, siege_ladder_8m_idle 0.483, 89.50° | pusher | act_none (0.000) | act_none (0.000) | none |
| observer | Interrupted raise, raise 1 | After | 1.00s | BeingPushedBack, siege_ladder_8m_idle 0.483, 89.50° | observer | act_none (0.000) | act_none (0.000) | none |
| observer | Interrupted raise, ground landing 1 | After | 0.00s | OnLand, siege_ladder_8m_stop_ground_heavy 0.093, 89.60° | raiser | act_none (0.000) | act_usage_ladder_lift_from_right_1_start (0.255) | none |
| observer | Interrupted raise, ground landing 1 | After | 0.00s | OnLand, siege_ladder_8m_stop_ground_heavy 0.093, 89.60° | assistant | act_none (0.000) | act_usage_ladder_lift_from_left_1_start (0.199) | none |
| observer | Interrupted raise, ground landing 1 | After | 0.00s | OnLand, siege_ladder_8m_stop_ground_heavy 0.093, 89.60° | pusher | act_none (0.000) | act_none (0.000) | none |
| observer | Interrupted raise, ground landing 1 | After | 0.00s | OnLand, siege_ladder_8m_stop_ground_heavy 0.093, 89.60° | observer | act_none (0.000) | act_none (0.000) | none |
| observer | Interrupted raise, ground landing 1 | After | 0.25s | OnLand, siege_ladder_8m_stop_ground_heavy 0.322, 89.45° | raiser | act_none (0.000) | act_none (0.306) | none |
| observer | Interrupted raise, ground landing 1 | After | 0.25s | OnLand, siege_ladder_8m_stop_ground_heavy 0.322, 89.45° | assistant | act_none (0.000) | act_usage_ladder_lift_from_left_1_start (0.249) | none |
| observer | Interrupted raise, ground landing 1 | After | 0.25s | OnLand, siege_ladder_8m_stop_ground_heavy 0.322, 89.45° | pusher | act_none (0.000) | act_none (0.000) | none |
| observer | Interrupted raise, ground landing 1 | After | 0.25s | OnLand, siege_ladder_8m_stop_ground_heavy 0.322, 89.45° | observer | act_none (0.000) | act_none (0.000) | none |
| observer | Interrupted raise, ground landing 1 | After | 0.50s | OnLand, siege_ladder_8m_stop_ground_heavy 0.551, 89.70° | raiser | act_none (0.000) | act_none (0.363) | none |
| observer | Interrupted raise, ground landing 1 | After | 0.50s | OnLand, siege_ladder_8m_stop_ground_heavy 0.551, 89.70° | assistant | act_none (0.000) | act_usage_ladder_lift_from_left_1_start (0.307) | none |
| observer | Interrupted raise, ground landing 1 | After | 0.50s | OnLand, siege_ladder_8m_stop_ground_heavy 0.551, 89.70° | pusher | act_none (0.000) | act_none (0.000) | none |
| observer | Interrupted raise, ground landing 1 | After | 0.50s | OnLand, siege_ladder_8m_stop_ground_heavy 0.551, 89.70° | observer | act_none (0.000) | act_none (0.000) | none |
| observer | Interrupted raise, ground landing 1 | After | 1.00s | BeingRaised, siege_ladder_8m_rise 0.054, 88.38° | raiser | act_none (0.000) | act_none (0.000) | none |
| observer | Interrupted raise, ground landing 1 | After | 1.00s | BeingRaised, siege_ladder_8m_rise 0.054, 88.38° | assistant | act_none (0.000) | act_usage_ladder_lift_from_right_1_start (0.064) | none |
| observer | Interrupted raise, ground landing 1 | After | 1.00s | BeingRaised, siege_ladder_8m_rise 0.054, 88.38° | pusher | act_none (0.000) | act_none (0.000) | none |
| observer | Interrupted raise, ground landing 1 | After | 1.00s | BeingRaised, siege_ladder_8m_rise 0.054, 88.38° | observer | act_none (0.000) | act_none (0.000) | none |
| observer | Handoff, raise 1 | After | 0.00s | BeingRaised, siege_ladder_8m_rise 0.011, 89.97° | raiser | act_none (0.000) | act_none (0.000) | none |
| observer | Handoff, raise 1 | After | 0.00s | BeingRaised, siege_ladder_8m_rise 0.011, 89.97° | assistant | act_none (0.000) | act_usage_ladder_lift_from_left_1_start (0.357) | none |
| observer | Handoff, raise 1 | After | 0.00s | BeingRaised, siege_ladder_8m_rise 0.011, 89.97° | pusher | act_none (0.000) | act_none (0.000) | none |
| observer | Handoff, raise 1 | After | 0.00s | BeingRaised, siege_ladder_8m_rise 0.011, 89.97° | observer | act_none (0.000) | act_none (0.000) | none |
| observer | Handoff, raise 1 | After | 0.25s | BeingRaised, siege_ladder_8m_rise 0.054, 88.38° | raiser | act_none (0.000) | act_none (0.000) | none |
| observer | Handoff, raise 1 | After | 0.25s | BeingRaised, siege_ladder_8m_rise 0.054, 88.38° | assistant | act_none (0.000) | act_usage_ladder_lift_from_right_1_start (0.064) | none |
| observer | Handoff, raise 1 | After | 0.25s | BeingRaised, siege_ladder_8m_rise 0.054, 88.38° | pusher | act_none (0.000) | act_none (0.000) | none |
| observer | Handoff, raise 1 | After | 0.25s | BeingRaised, siege_ladder_8m_rise 0.054, 88.38° | observer | act_none (0.000) | act_none (0.000) | none |
| observer | Handoff, raise 1 | After | 0.50s | BeingRaised, siege_ladder_8m_rise 0.096, 85.52° | raiser | act_none (0.000) | act_none (0.000) | none |
| observer | Handoff, raise 1 | After | 0.50s | BeingRaised, siege_ladder_8m_rise 0.096, 85.52° | assistant | act_none (0.000) | act_usage_ladder_lift_from_right_1_start (0.120) | none |
| observer | Handoff, raise 1 | After | 0.50s | BeingRaised, siege_ladder_8m_rise 0.096, 85.52° | pusher | act_none (0.000) | act_none (0.000) | none |
| observer | Handoff, raise 1 | After | 0.50s | BeingRaised, siege_ladder_8m_rise 0.096, 85.52° | observer | act_none (0.000) | act_none (0.000) | none |
| observer | Handoff, raise 1 | After | 1.00s | BeingRaised, siege_ladder_8m_rise 0.172, 80.56° | raiser | act_none (0.000) | act_none (0.000) | none |
| observer | Handoff, raise 1 | After | 1.00s | BeingRaised, siege_ladder_8m_rise 0.172, 80.56° | assistant | act_none (0.000) | act_usage_ladder_lift_from_right_1_start (0.226) | none |
| observer | Handoff, raise 1 | After | 1.00s | BeingRaised, siege_ladder_8m_rise 0.172, 80.56° | pusher | act_none (0.000) | act_none (0.000) | none |
| observer | Handoff, raise 1 | After | 1.00s | BeingRaised, siege_ladder_8m_rise 0.172, 80.56° | observer | act_none (0.000) | act_usage_ladder_lift_from_right_1_start (0.242) | none |
| observer | Handoff, wall landing 1 | After | 0.00s | OnWall, siege_ladder_8m_stop_wall_heavy 0.022, -28.75° | raiser | act_none (0.000) | act_none (0.000) | none |
| observer | Handoff, wall landing 1 | After | 0.00s | OnWall, siege_ladder_8m_stop_wall_heavy 0.022, -28.75° | assistant | act_none (0.000) | act_none (0.000) | none |
| observer | Handoff, wall landing 1 | After | 0.00s | OnWall, siege_ladder_8m_stop_wall_heavy 0.022, -28.75° | pusher | act_none (0.000) | act_none (0.000) | none |
| observer | Handoff, wall landing 1 | After | 0.00s | OnWall, siege_ladder_8m_stop_wall_heavy 0.022, -28.75° | observer | act_none (0.000) | act_none (0.783) | none |
| observer | Handoff, wall landing 1 | After | 0.25s | OnWall, siege_ladder_8m_stop_wall_heavy 0.178, -28.19° | raiser | act_none (0.000) | act_none (0.000) | none |
| observer | Handoff, wall landing 1 | After | 0.25s | OnWall, siege_ladder_8m_stop_wall_heavy 0.178, -28.19° | assistant | act_none (0.000) | act_none (0.000) | none |
| observer | Handoff, wall landing 1 | After | 0.25s | OnWall, siege_ladder_8m_stop_wall_heavy 0.178, -28.19° | pusher | act_none (0.000) | act_none (0.000) | none |
| observer | Handoff, wall landing 1 | After | 0.25s | OnWall, siege_ladder_8m_stop_wall_heavy 0.178, -28.19° | observer | act_none (0.000) | act_none (0.968) | none |
| observer | Handoff, wall landing 1 | After | 0.50s | OnWall, siege_ladder_8m_stop_wall_heavy 0.354, -28.50° | raiser | act_none (0.000) | act_none (0.000) | none |
| observer | Handoff, wall landing 1 | After | 0.50s | OnWall, siege_ladder_8m_stop_wall_heavy 0.354, -28.50° | assistant | act_none (0.000) | act_none (0.000) | none |
| observer | Handoff, wall landing 1 | After | 0.50s | OnWall, siege_ladder_8m_stop_wall_heavy 0.354, -28.50° | pusher | act_none (0.000) | act_none (0.000) | none |
| observer | Handoff, wall landing 1 | After | 0.50s | OnWall, siege_ladder_8m_stop_wall_heavy 0.354, -28.50° | observer | act_none (0.000) | act_none (0.000) | none |
| observer | Handoff, wall landing 1 | After | 1.00s | OnWall, siege_ladder_8m_stop_wall_heavy 0.682, -28.50° | raiser | act_none (0.000) | act_none (0.000) | none |
| observer | Handoff, wall landing 1 | After | 1.00s | OnWall, siege_ladder_8m_stop_wall_heavy 0.682, -28.50° | assistant | act_none (0.000) | act_none (0.000) | none |
| observer | Handoff, wall landing 1 | After | 1.00s | OnWall, siege_ladder_8m_stop_wall_heavy 0.682, -28.50° | pusher | act_none (0.000) | act_none (0.000) | none |
| observer | Handoff, wall landing 1 | After | 1.00s | OnWall, siege_ladder_8m_stop_wall_heavy 0.682, -28.50° | observer | act_none (0.000) | act_none (0.000) | none |
