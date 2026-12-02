# Parked cars you can drive (ALPHA 1.23.7)

Branch `claude/parked-cars-0d0b5b`, base `main` 518a47d (ALPHA 1.23.5). Multiplayer protocol 34 to 35.

## What was found

- Cars in lots, on driveways, at pumps and along the kerb come only from the generator. `MapSource/bake_district.py` bakes `parkingLayout` into `Streets.json` in its generated-area branch, and `MapSource/parking_sites.py` places up to 600 cars with model, paint, pose and a role.
- **The shipped Downtown Frederick and Lower Manhattan districts have no parked cars at all.** Their `Streets.json` has no `parkingLayout` and the packed district has no car layer. So the dense-lot measurements below use a copy of Wade's generated Downtown Frederick area (600 cars, 2,836 stalls), not the shipped map.
- At runtime `ParkedFleetSites.Build/Rebind` made one GameObject per car: the fleet's combined mesh, a box collider, an LOD group, no rigidbody. Nothing could board them. Kerb cars of the fleet were static too. The parked cars that could be boarded were `StreetTraffic` slots holding a parked car (an abandoned NPC car, or the car a player left behind).
- Lot cars never counted toward the road traffic target, because they were not traffic slots. The work was to keep that true once they became vehicles.

## What changed

A lot car is now a record in `ParkedFleetResources`. It stays the same cheap static proxy until a player is near. Then `StreetTraffic` swaps it into a lot slot: an ordinary parked traffic vehicle with doors, wheels, wear, collisions, boarding, a passenger seat and replication. Lot slots are ids 112 to 126, after the 112 road slots, so they cannot take a road slot.

- Host and solo: every 0.1 s, the nearest four cars to each walking player (6 m) or driving player (5 m plus 0.4 m per m/s, at most 11 m) get a lot slot. A slot is released again when nobody is within 8 m more, it is stopped and nobody rides in it.
- Taking a lot car swaps the player's old car into the same slot, at the place it was left. A taken car leaves its stall empty. Release writes the car's pose, model, paint and wear back to the record and shows the proxy again.
- A car the player left behind follows the abandoned-car rule: once damaged and out of sight (255 m) it is removed. A car that was never taken keeps its damage and stays.
- Stalls: `ParkedFleetSites.Stalls(map)` returns every stall with lot id, name, kind, ground position, heading, width and length. A dealership can place display cars from it.
- Areas saved before parking was generated, and the shipped districts, have no `parkingLayout`: no records, no promotion, no wire section beyond one zero byte.

## Files

New: `Assets/Drive/TrafficLotCars.cs` (+ meta).
Changed: `ParkedFleetSites.cs` (records, wire section, stall list), `StreetTraffic.cs`, `StreetTraffic.Motion.cs`, `TrafficSeats.cs`, `DriveLink.cs`, `DriverPresence.cs`, `DistrictSession.cs`, `Assets/StreamingAssets/VersionLog.json`.

### Changes to `StreetTraffic*` (for the merge with the traffic work)

All are small and none touch driving, turns, stop lines or signals:

- `StreetTraffic.cs`: `cars` has `Slots` entries (`Capacity` plus 15); `Populate` measures the road span with `RoadCount` instead of `Count`; `FixedUpdate` calls `UpdateLots()`; `Read` accepts `Slots` slots, takes no route for lot slots, and accepts reply codes up to `Slots`.
- `StreetTraffic.Motion.cs`: parked height uses `Lift(c)` (road cars keep -0.025 m); a guest holds a parked lot car at its grade through `ParkedRotation`.
- `TrafficSeats.cs`: `Resolve` calls `LotTaken`; `Retire` calls `ReleaseLot` and only asks for a road refill when the slot is a road slot; `Park` places with `ParkedRotation`.

### Protocol 35

- `DriveLink.Version` 34 to 35.
- `MaxFrame` counts `Slots` slots and `ParkedFleetResources.RecordBytes` (305 bytes).
- `StreetTraffic` writes and accepts up to 127 slots (was 112). Lot slots carry no route.
- `DriverPresence.ValidIn` accepts `ride` and `request` up to `Slots`.
- `ParkedFleetResources.Write/Read` append one byte `count` (0 to 8) then per car: ushort record id, byte phase (Live, Parked, Gone), then a slot byte, or a 35-byte `ParkedCar`. Changed cars go first, then two touched cars per packet cycle for late joiners.

## Checks

Method: `harness/` (a probe, a Roslyn compile of main and branch sources, launch scripts). Runs used a Development Windows player built from main, `-batchmode -noaudio`, an explicit 1,920 x 1,080 render, and copies of the generated Downtown Frederick area. Wade's saved areas were only copied. Unity compiled the branch with 0 errors and the same warning count as main (190).

| | main | branch |
|---|---|---|
| Lot cars in the area | 600 static proxies | 600 records, 600 proxies |
| Road traffic, active / target (6 samples over 25 s) | 56 / 56 | 56 / 56 |
| Road traffic active, before and after taking a car | n/a | 56 and 56, with 3 to 5 lot slots live |
| Dense lot (25 cars within 20 m), driving, frame median | 11.8 to 13.9 ms (6 runs) | 12.0 to 14.7 ms (6 runs) |
| Same, draw calls / set-pass calls | 8,331 / 1,673 | 8,363 to 8,366 / 1,680 (1 lot car live) |
| Dense lot, on foot, frame median | 15.2 to 19.7 ms (3 runs) | 14.4 to 17.1 ms (3 runs) |
| Same, draw calls / set-pass calls | 10,296 / 1,906 | 10,345 / 1,920 (2 lot cars live) |

Timing was noisy because other sessions ran players during these runs. The steady figure is about +0.3 ms and +32 to +49 draw calls, roughly 20 to 25 draw calls per live lot car. At most 15 can be live.

Single player, branch build (all passed):
- Walk up, enter the lot car: model and paint as parked; its proxy hidden.
- The car I left stays where I left it (a live slot at the same spot).
- Drove 7.3 m out of the stall; the stall stays empty.
- Rammed a neighbour: it dented (wear 0x00400020), moved 4 m; my car lost 4%.
- Sat in a lot car's passenger seat.
- Left cars: a pristine one is still there with everybody 368 m away; a dented one is gone.

Two clients on loopback, branch build: both see the same 600 proxies at the start (identical digest); the guest takes a car and the host sees it gone; the host takes one and the guest sees it gone; each sees the other's left car; at the end both agree (595 proxies, same digest) and road traffic is 56 active.

[Captures: on foot at a door](captures/foot-at-door.jpg), [driver's seat in the lot](captures/driver-seat-in-lot.jpg), [after backing out](captures/driven-out.jpg), [passenger seat](captures/passenger.jpg).

## Regression checks (added in the revision)

Run muted on a private, never-shown desktop (`harness/hidden_run.ps1`), so nothing reached the screen. Release QA players: one Unity release build of the branch under its own product name (profile `Borough Drive ParkedQA`, no real saves or prefs), and a copy of it with `main`'s recompiled `Assembly-CSharp` swapped in as the baseline. A Development player is no use for these, because `DriverCareer` throws on `main` there (a `NavMeshPath` field initializer).

| Career scenario | Map | main | branch |
|---|---|---|---|
| `fairness` | shipped Downtown Frederick | PASS | PASS |
| `police-reach` (9 of 9 trials reached) | shipped Downtown Frederick | PASS (median 7.2 s) | PASS (median 10.4 s) |
| `police-bailout` | shipped Downtown Frederick | PASS | PASS |
| `fairness` | generated Downtown Frederick (600 lot cars) | PASS | PASS |
| `police-reach` (9 of 9) | generated Downtown Frederick | PASS (median 6.5 s) | PASS (median 6.5 s) |
| `police-bailout` | generated Downtown Frederick | PASS | PASS |

The `police-reach` median differs by 3 s on the shipped map (7.2 s vs 10.4 s) while all 9 trials reach the player in both; the generated-map runs are identical. I did not repeat the shipped-map run to see its run-to-run spread.

Old area (Saint Paul's Chapel, saved without `parkingLayout`, copy): loads in about 17 s on both builds with no exception, 0 parked proxies, 0 stalls, road traffic 56 active / 56 target through 25 s.

Controller: entering a lot car as driver and as passenger uses the existing bindings, so it works on a pad. `FootDriver.Update` calls `Interact()` on F or the West button, which falls through to `RequestTraffic(false)`, and `PassengerInteract()` on G or D-pad up, which calls `RequestTraffic(true)`. Lot slots are ordinary traffic slots to both.

## Not verified

- A crowded spot (many cars within 6 m) was not measured: the probe found no free spot. The ceiling is 15 live lot cars.
- The two-client run and the performance numbers were taken earlier with a normal windowless launch, not on the private desktop. They were not repeated.
- No sound was checked, and nothing was run with the editor or a windowed game.

## Limitations

- Records live for one visit to an area. Leaving and returning rebuilds the original lot.
- A taken car's old car can be nudged up to about 2.3 m when the guest takes it, because the guest's remote car still overlaps for a moment. Road cars already behave this way.
- A car boxed in by neighbours can leave the door linecast blocked, as for any parked car; the player walks around to a free door.
- Blood and mud marks on a car (`spatter`) are kept in the record but not drawn on the static proxy.
- `StreetTraffic.Count` now includes live lot slots, so tools that compare it (the town check) can see it change near a lot.
