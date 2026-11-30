# Borough Drive ALPHA v1.22.3 for Windows

[Launch the tested player](<C:/Users/Wade/OneDrive/Documents/ChatGPT/City Sim/Borough Drive ALPHA 1.22.3/Borough Drive/Borough Drive.exe>) · [Windows ZIP](<C:/Users/Wade/OneDrive/Documents/ChatGPT/City Sim/Borough Drive ALPHA 1.22.3.zip>)

ZIP SHA-256 `d123ccedee8d252c69a9b5027d70405eb7dd716756bd8873add277790b91ed2c`. Unity 6000.6.7f1 built the Windows player with zero build errors. The extraction matched all 1,603 ZIP entries before and after the player tests. Windows FileVersion, ProductVersion and the displayed Application.version all read 1.22.3. The City Sim folder contains several historical builds of this version. Use the ZIP above to reproduce these results.

## Breakaway panels, wrecks and blood

A white Sedan ran into a fixed wall in Manhattan. The course launched its rigidbody toward the wall at 10 m/s (36 km/h), then 14 m/s (50.4 km/h). The first frontal contact loosened the hood and front bumper. The hood moved on its hinge while driving. The second frontal contact released both pieces as physical debris. Reversing into the wall at the same two speeds loosened and released the rear bumper. Repair put all three pieces back. The speeds describe this sequence of accumulated damage. Each model has its own pieces cut from the collection mesh. The course checked all nine panel kits, wreck and repair on all eight selectable cars, and a rear-only impact on a combined AI traffic body. [Six collision frames](<Sedan collision and repair.jpg>) · [Collision log](<Run logs/Collision/panels-log.txt>)

Both peers saw each player's hood and bumper hang, detach and return on repair while the rear stayed attached. This separate replication test applied wear events directly. Each client simulates short-lived flying debris locally. A direct rocket hit exploded a damage-enabled car, left it burning and disabled its engine. A traffic driver evacuated during both burning and non-burning failures, including while a human guest stayed seated. A career fare left the disabled player's car and settled once. The protected-car setting and solid cover also passed the launcher check. [Host panel log](<Run logs/PanelPeers/host-log.txt>) · [Guest evacuation log](<Run logs/Evac/guest-log.txt>) · [Launcher test](<Run logs/Rocket/solo.log>)

A pedestrian collision left visible specks on the Phantom's hood. Repair cleared the coating. The detached-hood test also checked the renderer's copy of a known contact mark, so swapping cars or repairing the source car cannot change the mark data copied to that piece. [Contact and repair photos](<Vehicle blood and repair.jpg>) · [Collision results](<Damage/walk.json>)

To repeat the physical course, open PowerShell in the extracted folder containing the executable and run:

```powershell
$proof = Join-Path $env:TEMP ("Borough-panels-" + [guid]::NewGuid())
& '.\Borough Drive.exe' -collectionCheck $proof -collectionRole panels -screen-fullscreen 0 -logFile "$proof-player.log"
```

## Fleet and handling

All eight slots were selected through the pause menu after entering single-player from the title. Each moved under throttle and its mounted mesh matched the expected collection shell. The dedicated career cruiser rendered `Collection-PoliceCar-Body`. The handling measurements used the same level course and 30 km/h reference speed for every selectable car. Turning diameter follows the vehicle centerline. [Recorded handling measurements](<Run logs/Handling/handling-log.txt>) · [Driven cars](<Cars>)

| Saved slot | Previous fleet model | Collection model | 0–30 km/h | Stop from 30 km/h | Turning diameter |
| --- | --- | --- | ---: | ---: | ---: |
| 0 | Vesta | Sedan | 2.27 s | 3.79 m | 9.81 m |
| 1 | Fiat 147 | Minari | 2.25 s | 3.59 m | 7.77 m |
| 2 | Tempra | LuxSport | 1.48 s | 3.23 m | 10.34 m |
| 3 | Truck-01 | Stepvan | 5.10 s | 8.84 m | 14.72 m |
| 4 | Furgao | Van | 3.52 s | 6.21 m | 12.25 m |
| 5 | Gran Fury | Phantom | 2.33 s | 4.50 m | 11.42 m |
| 6 | Soul | SUV | 2.82 s | 4.90 m | 10.42 m |
| 7 | Car_06 | Roadster | 1.02 s | 2.78 m | 7.81 m |
| Career patrol | Police cruiser | PoliceCar | | | |

The legacy selection key `Borough.Car.Type` still supplies the numeric slot. A copied day-two Frederick career save loaded at its recorded parking position with $49.50 and the previously selected slot 6 SUV. The career file stores the parked district and pose. The selection lives in player preferences. Both an old Market blocks save and a freshly generated North Market area resolved all 169 parked cars and 40 active traffic cars to collection meshes at the time sampled. Their parking layouts store numeric model IDs. Scanning the district geometry found no named car-body layer in either file. [Save reload](<Run logs/Save/save-log.txt>) · [Old district](<Run logs/Legacy/area-log.txt>) · [Fresh district](<Run logs/Fresh/area-log.txt>) · [Saved geometry](<Fresh and legacy area geometry.json>)

## Players, NPCs and aircraft

Single-player and host use Tommy. The guest uses Megan. Both sides of the local two-player session checked the human rigs alongside original pedestrians and occupied traffic in Manhattan, after revive, as driver and passenger in an SUV, on exiting, and after travelling to St. Paul's Chapel. The guest took over a Roadster. The displaced AI driver retained the original `npc_hmn_01f_arms2_lod0` mesh. Both players saw the human pilots in flight. [Host street screenshot](<Multiplayer/host-street.jpg>) · [Guest street screenshot](<Multiplayer/guest-street.jpg>) · [Both peers driving and riding](<Host and guest.jpg>)

Open **Esc → Vehicle → Spawn car or aircraft…** while on foot or stopped. Choose **BlueJayStriped**, **Gyrocopter**, **Ultralight** or **Paramotor**. The game finds clearance and sets up a strip sized to the aircraft. Press **F** beside it to board. **W/S** control throttle, **↑/↓** pitch, **A/D** bank or steer on the ground, and **Q/E** control yaw. **A/D** turn the paramotor canopy. **Space** cuts power and brakes. Land, stop and press **F** to get out. **B** beside the aircraft returns you to the street. The in-flight display shows the bindings.

All four spawned, took off, turned, landed and returned the pilot to on-foot play. The guest observed the host piloting all four, and the host observed the guest flying the gyrocopter. [Solo flight log](<Run logs/Flight/flight-log.txt>) · [Host](<Run logs/Peers/host-log.txt>) · [Guest](<Run logs/Peers/guest-log.txt>)

## Menu and text

Manhattan features the Roadster on Water Street. Frederick features the Minari in front of Citizens National Bank. Both scenes were photographed in-game. Saved Market blocks retained its own map preview, and returning to the title from driving restored the menu. The single **ALPHA v1.22.3** label was legible and inset at 1920×1080, 800×600 and 1920×810. [Native Manhattan](<Menu/title-Manhattan.png>) · [Native Frederick](<Menu/menu-Frederick.png>) · [Menu versus playable cars](<Menu and playable cars.jpg>) · [Window sizes](<Window sizes.jpg>)

Visually reviewed the title, location picker, saved-area preview, place search, long multilingual form, size-validation error, boundary, build activity, ready screen, loading, all seven pause tabs, vehicle and aircraft selection, HUD, map, dispatch, and the host's Missions and Sandbox controls. The multilingual form preserved Japanese, Portuguese, French and German text. A long name uses an ellipsis in a space-constrained field. A newly generated district with accented French and Japanese metadata loaded and drove on East Patrick Street. [Text and mode screenshots](<Create Area and session modes.jpg>) · [Return to title](<Menu/road-Returning-player.png>) · [Generated area](<Generation/result.txt>)

The source and worker encoding scan covered 365 files. Its one replacement-character hit is the PDF library's internal character-map default. The packed and saved data scan checked 98,114 decoded text values, including nested street JSON, for malformed text, known raw markup and unresolved placeholders. It returned zero matches. [Source scan](<Source and worker text.json>) · [Packed and saved data scan](<Packed and saved text.json>)

## Retired models and release composition

Retired 79 project asset/script files and their metadata, including the FCG bodies, doors, lamps and wheels for eight models, the eight previous combined fleet meshes, PolyDrive's Bavaria body descriptor, the former glazing and registration textures, and the old vehicle shaders. Runtime road bodies, cockpits, doors, wheels, mounted panels and combined traffic meshes now come from the collection. [Exact retired paths](<retired-files.txt>)

The previous Breakaway player still contained 74 mesh and two texture object matches. The release's packed Unity data contains zero matches for the checked legacy object/resource names, 117 collection and breakaway mesh names, and 5,519 mesh objects in total. Unity's detailed build report listed 4,652 unique source paths and contained none of the retired asset paths or old vehicle-vendor paths. A separate archive check covered the distribution, AreaBuilder and nested ZIP filenames. [Earlier packed data](<previous-packed.json>) · [Release packed data](<Packed fleet.json>) · [Unity source dependencies](<release-packed.txt>) · [Archive check](<Archive and dependencies.json>)

Editor-only vendor originals still exist in the authoring project under `Assets/PolyDrive - FREE` and `Assets/Fantastic City Generator/Traffic System/Vehicles`. Examples include `Bavaria_Sport-3.fbx`, `Bavaria_Sport-3.prefab` and the FCG drivable and parked Vesta prefabs. They are absent from this distributable. The project retains unrelated Fantastic City components and scenery such as cones, bins and traffic signals. [Vendor source inventory](<Editor vendor library inventory.txt>)

This build includes the shared driver-career mission/sandbox controls, city generation, human avatars, collection fleet, flight and vehicle damage. The packaged AreaBuilder files agree with the World Districts Street Frontages release except for corrected character encoding in `bake_district.py`, `preservation_records.py` and `street_carpentry.py`. The difference changes two activity messages, a range-matching expression and a source comment. The new-area check used the worker inside the ZIP.

## Verification limits

All final checks described above passed. An earlier candidate missed hood movement in its short sample and emitted a material warning when a clean panel detached. The shipped collision course observed the moving hood and checked the mark copied to a detached hood. The final release logs had no recurrence of the coating warning.

The multiplayer sessions used two Windows processes on one PC. Internet latency, physical-controller flight feel, a separate wall course and cold launch for every car, and every mission-character outfit were outside this run. The two peers sampled the Chapel traffic at different times and reported 40 and 36 cars. The checks verified collection models and pilot/occupant identity, without measuring frame-by-frame parity of every traffic actor. Screenshots and static scans cover the listed UI paths and data, rather than every possible remote place name, translated character or service failure.

