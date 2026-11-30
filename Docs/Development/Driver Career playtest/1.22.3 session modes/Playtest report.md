# Borough Drive 1.22.3 Windows playtest

**Esc → World → Session mode** switches between Missions and Explore / Sandbox for the session. The host or solo player chooses. On the guest's World screen the row displays the selected mode with the hint “The host controls this setting.” Sandbox pauses accepted jobs, the shift clock and career police. Players can keep driving and set a map waypoint. Returning to Missions restores the jobs and their routes.

[Host in Missions](Host%20missions.jpg) · [Host in Sandbox](Host%20sandbox.jpg) · [Guest in Sandbox](Guest%20sandbox.jpg)

## Compact navigation

The previous compact map was 112 × 112 pixels during a job at 1440 × 810. The revised map is 192 × 130. The panel takes 528 × 164 pixels in the lower left with a job and 208 × 144 between jobs. Press F2 for the extended display or M for the full map. At 1024 × 576 the map scales to about 137 × 92. The route and upcoming turn are legible there, though the distance scale and secondary labels are small.

[Native 1440 × 810 route](Compact%20map.jpg) · [Native 1024 × 576 route](Compact%20map%201024.jpg) · [Full map](Full%20map.jpg) · [Between jobs](Compact%20between%20jobs.jpg)

## Host and guest

- 21.94s  Sandbox clocks unchanged True: host 4.84s, guest 2.15s, shift minute 542.65. Mission GPS and patrol cleared True. Manual GPS True.
- 23.73s  Resumed original jobs 2/8: True, clocks 5.74s/3.04s, balances unchanged True, peers connected True.
- 13.12s  Guest resumed job 8, GPS Pick up at Truth & Beauty

The first candidate’s guest passed and exited before the host finished checking the guest account. The first host verdict was FAIL. The final replay keeps the guest connected until the host acknowledges the check. Each client used its own test profile. [First host record](First%20mode%20run-host.txt) · [First guest record](First%20mode%20run-guest.txt)

## Downtown encounter

- 18.43s  Release Warning · Drive safely · Route restored. Order 5 elapsed 16.02 allowed 14.00, eligible 2.02. Second allowed 14.00.
- 11.04s  Final warning: Final warning · Clear road · Pull over now position (-242.50, 10.79, -242.30) speed 5.069781
- 13.56s  Transition Pursuit · Failed to stop, speed 11.8 m/s, 21.4 m past warning, eligible 7.53, allowance 3.47
- After the final warning the driver must have at least 2.5 seconds of clear-road opportunity, still be moving faster than 3 m/s, and travel more than 7 m beyond the warning point. When pursuit starts, the caption changes to “Pursuit · Failed to stop” and the job clocks run.
- The host received $13.57 and 5 stars on the independent fare. The guest received $0.74 and 2 stars for the shortened ride and a $65.00 citation. The guest's police encounter left the host clear.

[Yield and finish both deliveries](Yield%20and%20finish%20both%20deliveries.mp4) · [Final warning to pursuit](Final%20warning%20to%20pursuit.mp4) · [Day report](Day%20report.jpg)

In the refusal video, the final warning is still visible at 12.00 seconds. The next encoded frame, at 12.04 seconds, reads “Pursuit · Failed to stop” and shows heat 2. The event log starts earlier than the recording.

## Packaged player results

| Scenario | Result and event record |
|---|---|
| Host and guest switch an in-progress shift | [host PASS](Modes-host.txt), [guest PASS](Modes-guest.txt) |
| Generated Manhattan shift at 1024 × 576 | [solo PASS](Small-solo.txt) |
| Generated Manhattan shift at 1440 × 810 | [solo PASS](Normal-solo.txt) |
| Leave the 5 AM report, explore, resume and start the next day | [solo PASS](Day-solo.txt) |
| Cold-load a closed shift and settle the next morning once | [solo PASS](Reload-solo.txt) |
| Two food orders, stop in the queue and deliver both | [solo PASS](Yield-solo.txt) |
| Two food orders, ignore the warning and enter pursuit | [solo PASS](Flight-solo.txt) |
| Passenger aboard through a compliant stop | [solo PASS](RiderStop-solo.txt) |
| Passenger requests a safe early exit in pursuit | [solo PASS](RiderFlight-solo.txt) |
| Guest passenger pursuit and independent host fare | [host PASS](GuestRideFlight-host.txt), [guest PASS](GuestRideFlight-guest.txt) |
| Guest passenger through a compliant stop | [host PASS](GuestRideStop-host.txt), [guest PASS](GuestRideStop-guest.txt) |
| Guest delivers both orders through a warning | [host PASS](GuestOrdersStop-host.txt), [guest PASS](GuestOrdersStop-guest.txt) |
| Guest refuses the stop with both orders | [host PASS](GuestOrdersFlight-host.txt), [guest PASS](GuestOrdersFlight-guest.txt) |
| Guest hands off the host’s order | [host PASS](Shared-host.txt), [guest PASS](Shared-guest.txt) |
| Queue, clear-road opportunity, stop timing and partial fares | [solo PASS](Fair-solo.txt) |
| Offer quality, local audio, witness identification, search and rollover | [solo PASS](Matrix-solo.txt) |
| Witnessed contact and responsibility for a rear-end collision | [solo PASS](Contacts-solo.txt) |
| Muted police stop and both doorstep handoffs | [solo PASS](MutedDoors-solo.txt) |

The standalone tests ran from the extracted Windows ZIP with disposable profiles. Multiplayer used two processes on one PC over loopback. The replay seeds the downtown incident, injects driver inputs and uses positioning helpers for some handoffs. First-time driver comprehension, gamepad or TV viewing distance, and Internet latency were outside this run. The build came from the shared Unity project during concurrent generated-world, traffic and vehicle-panel work. These replays cover their interactions with the career scenarios listed above.

ZIP SHA-256 `d0947eccb14cad994bfd47f5b68b26327b172a31925529bad6d468e6a866c240`
