# Borough Drive 1.22.2 · Driver career

Press **F2** while driving or on foot to switch between compact and extended views. The dispatch footer offers the same action. The choice is stored locally. The compact job display occupies 448 × 144 pixels at 1440 × 810, including the minimap. Between jobs it shrinks to 208 × 144.

[Compact route](Compact%20route.jpg) · [Compact police stop](Compact%20stop.jpg) · [Compact between jobs](Compact%20between%20jobs.jpg)

Dispatch is one frosted sheet at the left edge. Select an offer by clicking its row or pressing its number. The street stays visible alongside it. While driving, the active route and job timers share the minimap surface. A police instruction takes the main text position during a stop. When the driver has no work or recent receipt, the surface contracts to the map and shift clock. Active routing reduces the density of surrounding map icons.

[Dispatch](Dispatch.jpg) · [Roadside stop](Roadside%20stop.jpg) · [Release](Warning%20released.jpg) · [Minimap](Driving%20GPS.jpg) · [Full map](Full%20map.jpg) · [On foot](On%20foot.jpg) · [Between jobs](Between%20jobs.jpg) · [Day report](End%20of%20day.jpg)

[Earlier dispatch](../1.22.1%20review/Dispatch%20preferences.jpg) · [Earlier cockpit](../1.22.1%20review/After%20-%20cruiser%20at%20release.jpg)

## Downtown replay

[Yield and finish both orders](Yield%20and%20finish%20both%20orders.mp4) · [Final warning to pursuit](Final%20warning%20to%20pursuit.mp4)

The two runs start on the same Frederick block with two food orders aboard. The compliant run finishes both handoffs. The refusal run records the last warning, clears the warning window, and crosses into pursuit while the car is moving. Times below are seconds from the start of each automated replay.

- 18.23s  Release Warning · Drive safely · Route restored. Order 5 elapsed 16.03 allowed 14.00, eligible 2.03. Second allowed 14.00.
- 10.78s  Final warning: Final warning · Clear road · Pull over now position (-242.59, 10.79, -242.31) speed 5.045716
- 13.29s  Transition Pursuit · Failed to stop, speed 11.9 m/s, 21.5 m past warning, eligible 7.52, allowance 3.47

The host earned $13.55 and 5 stars on the independent fare. The guest earned $0.47 and 2 stars for the shortened ride and incurred a $65.00 citation. The host kept zero heat and received no police time allowance.

## Packaged Windows checks

| Scenario | Result and event log |
|---|---|
| Dispatch, both job types, both maps, day close | [solo PASS](Work-solo.txt) |
| Two orders, compliant stop and both handoffs | [solo PASS](Yield-solo.txt) |
| Two orders, deliberate refusal | [solo PASS](Flight-solo.txt) |
| Passenger, compliant stop | [solo PASS](RiderStop-solo.txt) |
| Passenger, pursuit and early exit | [solo PASS](RiderFlight-solo.txt) |
| Guest passenger fare and citation during an independent host fare | [host PASS](GuestRideFlight-host.txt), [guest PASS](GuestRideFlight-guest.txt) |
| Guest passenger fare through a warning | [host PASS](GuestRideStop-host.txt), [guest PASS](GuestRideStop-guest.txt) |
| Guest delivers two orders through a warning | [host PASS](GuestOrdersStop-host.txt), [guest PASS](GuestOrdersStop-guest.txt) |
| Guest pursues the refusal branch with two orders | [host PASS](GuestOrdersFlight-host.txt), [guest PASS](GuestOrdersFlight-guest.txt) |
| Stop fairness, timing and partial-fare limits | [solo PASS](Fair-solo.txt) |
| Rear-end collision and driver-caused collision, witness report | [solo PASS](Contacts-solo.txt) |
| Rating and offers, location-only investigation, heat, audio assets and rollover | [solo PASS](Matrix-solo.txt) |
| Muted voice, captioned police stop and both doorstep handoffs | [solo PASS](MutedDoors-solo.txt) |
| Guest hands off the host’s order | [host PASS](SharedRetry-host.txt), [guest PASS](SharedRetry-guest.txt) |
| 1.22.1 closed-day save and next morning | [solo PASS](Reload-solo.txt) |

The first shared-bag run in this package boarded the guest but left the order unsettled on the host. The table reports the repeat separately. [First host log](Shared-first-host.txt) · [First guest log](Shared-first-guest.txt)

A muted test on the earlier extended-HUD candidate placed the walker 7.39 m from the first door and left that order open. Its warning and both timer allowances passed. The rerun above used the driving and walking handoff sequence for both doors. [Earlier event record](Muted-initial.txt)

These were automated runs of the extracted Windows ZIP, using separate career saves. Multiplayer used two local processes over loopback. Screenshots came from the full player framebuffer at 1440 × 810. The solo passenger warning also ran at 1024 × 576. The tests seed incidents and use positioning helpers for some handoffs. First-time player comprehension, WAN latency and a subjective audio mix review are still unmeasured. The project includes concurrent vehicle and parking work.

One generated restaurant frontage showed “Return to a mapped walkway” after pickup when the game could not find a continuous walking path to the residential door. I would prioritize a return-to-car leg after collecting food, legal one-way driving routes, and showing the first order’s remaining time margin before accepting an add-on.

ZIP SHA-256 `3ca479541f7f9640f0bf1dbcbd653e68c56f03627b8884f8b6564a48cefc9ef4`.
