# Borough Drive driver career review · Windows 1.22.1

The strongest decision in a shift is what to do when the cruiser signals with paid work aboard. The warning, job clocks and receipts give that decision consequences the driver can see. The weakest part of 1.22.0 was the transition between objectives. Dispatch, the passenger and GPS could give three different answers about the next stop.

## Changes in this build

| Finding | What the player now experiences |
|---|---|
| A cruiser responding to a reported collision could enter the stopped car. A release screenshot showed police lettering across the windshield. | Patrol movement keeps eight metres of clearance from host and guest vehicles. The replay measures separation at the stop signal and release and captures the cockpit at release. |
| A frightened rider requested a safe exit while both maps pointed to the original destination. A sidewalk test alone also accepted curbs without enough room for a car. | GPS, the street marker and the job list switch to a reachable curb with sidewalk access and vehicle clearance. The host rechecks clearance every three seconds and suggests another curb if it becomes obstructed. The rider can also leave at another suitable curb while the vehicle is stopped. |
| The refusal timer already contained the time leading up to the final warning. Slow movement after a stop could also keep the bonus clock frozen on a clear street. | The final caption starts a fresh 2.5-second response window. Pursuit additionally requires speed above 3 m/s and movement more than 7 m beyond the warning. Recognized cooperation withdraws the warning. Unimpeded driving resumes job timing. |
| An open police case suppressed later hard impacts from the passenger’s review. A slightly late order could still be described as on time. | Driver-caused hard impacts count toward comfort during a stop or chase. An innocent impact leaves comfort alone. A modestly late order gets four stars, an overdue explanation and zero speed bonus. |
| The partial fare counted every metre driven, including loops. The early-exit receipt named the booked destination even if the rider left somewhere else. | Distance travelled and progress toward the original destination both cap the payout. The ride receipt identifies the actual exit street and itemizes base pay, speed bonus and tip. Any citation appears on a separate ledger entry. |
| Two active jobs looked equally selected. Pickup confirmations repeated information already on the driving HUD. | The tracked row carries a GPS label. Dispatch shows the rider’s preference before accepting. Repeated acceptance and pickup confirmations leave the driving HUD. |

[Dispatch offers and rider preferences](Dispatch%20preferences.jpg) · [Cockpit before the spacing fix](Before%20-%20cruiser%20at%20release.jpg) · [Cockpit after the fix](After%20-%20cruiser%20at%20release.jpg) · [Passenger early-exit replay](Passenger%20early%20exit.mp4)

## Packaged-player evidence

All eight scenarios used the extracted Windows ZIP and isolated saves. The package was built from the active shared Unity project, which also included concurrent parking work. This review covers the driver career. The two multiplayer scenarios ran separate host and guest processes over loopback.

| Scenario | Result | Event records |
|---|---|---|
| Warning, cooperation timer, curb clearance and receipt regressions | solo PASS | [solo](Fair-solo.txt) |
| Solo rider requests an early exit during pursuit | solo PASS | [solo](Flight-solo.txt) |
| Guest drives the pursued rider while host completes a separate fare | guest PASS / host PASS | [guest](Peer-guest.txt) · [host](Peer-host.txt) |
| Two deliveries through the compliant downtown stop | solo PASS | [solo](Yield-solo.txt) |
| Restaurant and passenger jobs on generated Saint Paul’s Chapel | solo PASS | [solo](Shift-solo.txt) |
| Guest hands off the host’s food order | guest PASS / host PASS | [guest](Shared-guest.txt) · [host](Shared-host.txt) |
| Rating recovery, search, surrender, capture and day settlement | solo PASS | [solo](Matrix-solo.txt) |
| Open a 1.22.0 closed-day save and settle the next morning once | solo PASS | [solo](Reload-solo.txt) |

The queue replay recorded `18.38s  Cruiser clearance at signal 8.06 m, at release 8.06 m`. Both allowances and eligible times appear in the delivery log.

The solo replay recorded `10.71s  Final warning: Final warning · Clear road · Pull over now`. Its pursuit transition was `13.22s  Transition Pursuit · Failed to stop, speed 11.9 m/s, 21.5 m past warning, eligible 7.54, allowance 3.47`. The early-exit check recorded `15.60s  Exit position (-215.3, 10.1, -237.6), speed 0.00, safe True, driving True`.

The host earned **$13.55** and **5 stars**. The guest’s early exit earned **$0.47**, **2 stars**, and a separate **$65.00 citation**. The guest received the suggested curb from the host. The two deliveries through the warning paid $26.51; each received 13.99 seconds of police allowance. The downtown delivery log records both clock allowances and the individual door handoffs.

## Next priorities

1. **Give career routing legal direction and turn restrictions.** The career graph currently inserts edges both ways for every segment. The generated Chapel area includes 509 distinct ways explicitly tagged one-way among 804 surveyed way IDs. Preserve segment direction from the map bake, reuse the traffic builder’s turn restrictions, and test a reverse trip on Gold Street against a legal route around the block. The count measures how much of this district carries explicit direction data.
2. **Show the cost of a second order.** Dispatch quotes pay and a deadline. Add the estimated extra drive time and the first order’s projected remaining margin, so the driver can judge whether the add-on is worth accepting.
3. **Test first-time comprehension through an uncoached shift.** The automated replays control the starting incident. Some accounting cases place the car or walker at a surveyed target. The UI images here are packaged-player camera and canvas captures. A separate desktop capture could not obtain foreground focus while other game sessions were running. A new player should be able to collect an order, name the reason for the stop, and explain why pursuit began without reading the controls sheet. Internet latency and first-time human usability remain unverified.

An intermediate 1.22.1 candidate failed the solo early-exit handoff. It passed in the final package after checking vehicle clearance and aligning the test vehicle with the street. Two experiments that combined a newly compiled assembly with old test-player data crashed on resource deserialization. The pass table uses matching Unity-built assemblies and data.

Build SHA-256 `dbab51248a1f773d6c0b8dbc1fe1f48c391141ac372c3dce137d8d5760de2af6`.
