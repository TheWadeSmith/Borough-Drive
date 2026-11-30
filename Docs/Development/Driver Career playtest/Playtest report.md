# Borough Drive 1.22.0 — Windows driver career

Choose **Driver career** on the title screen. **J** opens dispatch, **N** switches the tracked order, **M** opens the atlas, **F** enters or exits the car, and **Y** handles a pickup or handoff. A stopped driver can press **K** to surrender. Multiplayer uses two copies of this release.

## The same block, two decisions

Two food orders from Tsunami and Sumittra Thai Cusine were already aboard. The destinations were 139 and 131 West All Saints Street. Each run began with the same downtown queue and a reported collision. The driver could read the target, reason, next action and both clocks from the cockpit.

| Driver action | Packaged-player result |
|---|---|
| Yield and stop in the queue | Both orders received **14.00 seconds** of cooperation. After 16.02 elapsed seconds, the first order had used 2.02 eligible seconds. The officer issued a warning. The driver parked at each destination, got out and walked each bag to its entrance. The two door handoffs were 0.7 m and 0.1 m from their targets. |
| Deliver both orders | The receipt recorded $14.40 base pay, $7.82 speed bonus and $4.32 tips, for **$26.54 net**. The citation total was $0.00. |
| Wait for the queue to clear, then accelerate after the final warning | The final warning appeared at **11.25 s**. At **12.27 s in the event log**, the car had passed the warning position by **7.1 m** at **9.0 m/s**. The HUD switched to **Pursuit · Failed to stop**. The first recorded pursuit frame is about **10.6 s into the video**. The first timer showed 6.05 eligible seconds at escalation. Both orders showed 7.12 eligible seconds, 10.85 elapsed and 3.73 allowed, by the next recorded receipt. At the recorded cutoff the driver had earned $0 on those open orders. |

[Yield and deliver both orders](01%20-%20Yield%20and%20deliver%20both%20orders.mp4) · [Ignore the final warning](02%20-%20Ignore%20the%20final%20warning.mp4) · [Guest driver with passenger](03%20-%20Guest%20driver%20with%20passenger.mp4)

## Passenger and multiplayer accounting

In the separate-fare pursuit run, the host earned **$13.55** and a **5-star** review for their completed ride. The guest’s frightened rider paid **$0.31** for the completed portion, with **$0 speed bonus**, **$0 tip** and **2 stars**. A separate entry charged the guest **$65.00** for failing to stop. The guest and host agreed on the police outcome. In the shared-car handoff, the guest delivered the host’s bag, the owner received one $13.53 payment and the helper received $0.

A real physics impact from behind reduced the stopped car’s condition without giving the driver heat or a rough-ride flag. Driving into the obstruction triggered a witnessed incident and a comfort penalty. Under identical offer seeds, a history of rough rides produced six higher-tip offers. Following good rides and a day transition, the same draw produced sixteen.

## Dispatch, GPS and daily accounts

The board shows the named endpoints, base pay, ETA and deadline before acceptance. GPS tracks the current job, shows a maneuver and distance, and switches to a walkable route at the door. On the generated Chapel district the packaged player displayed **Turn right in 30 m** onto Broadway with **884 m** remaining. The on-road HUD keeps police instructions apart from the active jobs. Each job owner retains their own account.

The day runs from 9 AM to 5 AM in 40 real minutes. The closing report shows opening funds, base pay, speed bonuses, tips, citations, net and closing balance. Unfinished work and an unresolved pursuit can carry into morning. The Frederick dispatch run closed at **$49.50**. The negative-day test also reconciled. All 26 locally packaged ElevenLabs clips loaded with playable durations.

[Dispatch board](Dispatch%20board.jpg) · [Turn-by-turn GPS](Turn-by-turn%20GPS.jpg) · [Daily earnings](Day%20report.jpg) · [Daily loss](Loss%20report.jpg) · [Night shift](Night%20shift.jpg)

## Verification

Unity 6000.6.7f1 built the Windows x64 player with zero reported errors. The 15 scenarios in this table used a fresh extraction of the initial career package. The final GPS package was then built from the active project and checked separately below. Each test used an isolated career save. Host and guest ran as separate Windows processes over loopback.

| Scenario | Result | Player event record |
|---|---|---|
| Downtown queue, two deliveries, walking handoffs and day close | solo PASS | [solo](Player%20evidence/Final-Yield-solo-events.txt) |
| Identical food encounter, clear road, final warning and pursuit | solo PASS | [solo](Player%20evidence/Final-Flight-solo-events.txt) |
| Passenger stays aboard during a muted stop and gives a review | solo PASS | [solo](Player%20evidence/Final-RiderYield-solo-events.txt) |
| Frightened passenger requests and receives an early exit | solo PASS | [solo](Player%20evidence/Final-RiderFlight-solo-events.txt) |
| Dispatch board, paid food and passenger jobs in the same Frederick shift | solo PASS | [solo](Player%20evidence/Final-Board-solo-events.txt) |
| Both dispatch job types and turn-by-turn GPS on generated Saint Paul’s Chapel | solo PASS | [solo](Player%20evidence/Release-Generated-solo-events.txt) |
| In-lane warning on generated Gold Street and two residential handoffs | solo PASS | [solo](Player%20evidence/Release-GeneratedStop-solo-events.txt) |
| Physics rear-end, driver-caused collision and witnesses | solo PASS | [solo](Player%20evidence/Release-Contacts-solo-events.txt) |
| Location-only and merged reports, review history, search, backup, surrender, serious capture and negative day | solo PASS | [solo](Player%20evidence/Final-Matrix-solo-events.txt) |
| Guest delivers two bags after a warning while the host completes a fare | guest PASS / host PASS | [guest](Player%20evidence/Release-PeerOrders-guest-events.txt) · [host](Player%20evidence/Release-PeerOrders-host-events.txt) |
| Guest drives away with a rider, drops off early and surrenders while host earns a fare | guest PASS / host PASS | [guest](Player%20evidence/Release-PeerChase-guest-events.txt) · [host](Player%20evidence/Release-PeerChase-host-events.txt) |
| Guest completes a passenger fare after a compliant stop | guest PASS / host PASS | [guest](Player%20evidence/Release-PeerPassenger-guest-events.txt) · [host](Player%20evidence/Release-PeerPassenger-host-events.txt) |
| Guest with food drives on after the warning and receives the citation | guest PASS / host PASS | [guest](Player%20evidence/Release-PeerRefusal-guest-events.txt) · [host](Player%20evidence/Release-PeerRefusal-host-events.txt) |
| Guest in the host’s car carries a bag to the door and the owner receives the payment | guest PASS / host PASS | [guest](Player%20evidence/Final-Shared-guest-events.txt) · [host](Player%20evidence/Final-Shared-host-events.txt) |
| Fresh process reopens the closed day and settles morning exactly once | solo PASS | [solo](Player%20evidence/Release-Reload-solo-events.txt) |

## Evidence limits

The matched downtown runs begin from a seeded collision report and use virtual driving and walking controls. The separate collision test exercises physical impacts and live witnesses. Selected accounting and generated-map cases reposition the test vehicle or walker at surveyed endpoints. The state-transition checks seed selected incident, day-clock and contact conditions. The videos contain gameplay-camera renders, the career HUD and the player’s mixed audio. The full-window screenshots below show the shipped atlas and minimap.

The test set covers one machine and two local clients. First-time human comprehension and internet play under latency remain unverified. Seven concurrently launched QA players produced crash-handler reports during a low-free-memory stress run. Those attempts were excluded from the pass totals and their requested cases were repeated in isolation. The cause of the crashes was not isolated.

## Final Windows package

The current build draws one outlined turquoise route from the player along the street network. The minimap clips the route at its edge. The atlas shows the rest of the route, the stop marker and the active destination name. **N** switches between stacked orders.

[Minimap in the player](GPS%20-%20minimap.png) · [Full map in the player](GPS%20-%20full%20map.png) · [Second order on the full map](GPS%20-%20second%20order.png)

| Final package check | Result | Player evidence |
|---|---|---|
| Stop in the travel lane on generated Gold Street. Its surveyed carriageway is 3.96 m wide with one lane and no parking on either side. See the [survey cross-section](Player%20evidence/Gold%20Street%20cross-section.txt). | solo PASS | [solo](Player%20evidence/GPS-Narrow-solo-events.txt) |
| Approach the cruiser signal in motion on an open Frederick street, brake, receive the warning and settle both orders. | solo PASS | [solo](Player%20evidence/GPS-Open-solo-events.txt) |
| Host finishes a separate passenger fare while the guest driver enters pursuit, drops off a frightened passenger and surrenders. | host PASS / guest PASS | [host](Player%20evidence/GPS-Passenger-host-events.txt) · [guest](Player%20evidence/GPS-Passenger-guest-events.txt) |

**Final Windows ZIP** weighs 613,412,859 bytes. SHA-256 `805aa18ad37ef199e2615597617c89de2ae745c3c3bcc78267c75e92ca7a451b`.
