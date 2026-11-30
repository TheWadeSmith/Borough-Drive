# Borough Drive

[Developer setup, project layout and Windows build instructions](Docs/Working%20on%20Borough%20Drive.md) | [Windows release](https://github.com/TheWadeSmith/Borough-Drive/releases/tag/alpha-1.23.0-frederick)

A rear-wheel-drive simulator with two built-in OpenStreetMap districts and installable location packs. The Windows ZIP includes State Circle in Annapolis as a third drive. Manhattan starts on Water Street. Downtown Frederick, Maryland, starts on North Market Street at Patrick Street. The player launches in borderless fullscreen at desktop resolution. Striped barriers mark the ends of the playable roads.

## Play

Crashes crease the struck panels. Heavy front-end damage or low vehicle condition produces engine smoke. Each tire can go flat independently when hit by an in-game pistol round. A flat reduces grip at that corner and slows traffic. Taking another car carries its damage with it. Repair while driving with **R** or **Y / Triangle** to restore the body, engine, and tires.

On Windows, launch **Borough Drive.exe** from the player folder. Keep the executable beside its data folder and DLLs. Choose **Singleplayer** for an offline drive or **Multiplayer** to open the connection menu. The loading screen prepares the car, sidewalks and the district's local pedestrian population before handing over the controls.

| Action | Keyboard | Controller |
| --- | --- | --- |
| Steer | A / D | Left stick |
| Accelerate | W | Right trigger |
| Brake, then reverse | Hold S | Hold left trigger |
| Driver door or take an NPC car | F | X / Square |
| Passenger door, exit or request an NPC stop | G | D-pad up |
| On-foot sprint | Shift | Left stick click |
| Draw or holster Glock | H | D-pad down |
| Fire Glock (one shot per press) | Left mouse | Right trigger |
| Shoulder aim | Right mouse | Left trigger |
| Reload magazine | R | Y / Triangle |
| Start or replay Pulse Circuit at the marked line | E | A / Cross |
| Revive in place | R | Y / Triangle |
| Horn | B | Left stick click |
| Unstuck | U | Drive → Unstuck |
| Handbrake | Space | A / Cross |
| Cycle chase / cockpit / hood camera | C | B / Circle |
| Look around in any camera | Hold right mouse and move, or Q / E | Right stick |
| Open or close the full district map | M | View / Share |
| Headlights | H | D-pad right |
| Pause menu tabs | Tab | LB / RB |
| Repair the vehicle in place | R | Y / Triangle |
| Pause / resume | Esc | Menu / Options |
| Navigate pause menu | W / S or arrow keys, Enter | D-pad, A / Cross |

Braking from speed brings the car to a stop before reverse engages. A hard hit reduces condition and available engine torque. At zero condition the engine stops. Repair restores condition and removes car spatters while preserving position, heading and speed. The minimap is north-up and the arrow shows your heading.

## Passengers and traffic

Stop and use the driver door to get out. On foot, approach the right-hand front door and use the passenger control. You can ride with a friend or an NPC. Change the passenger view with C / B and look around with the right stick or right mouse. Ask a traffic driver to stop with the passenger control, then press it again to step out. Approach a stopped traffic car's left front door and use the driver control to take it. The departing driver rejoins the crowd and your previous vehicle stays parked. The host resolves competing requests.

You step out of the car with your Glock holstered. Press **H** or **D-pad down** to draw it. Press the same control again to put it away and return to a relaxed walking or running pose.

In a solo Financial District session, find **Pulse Circuit** on the full map. Walk to the teal start line, face the signal rack, and press **E** or **A / Cross**. Starting draws the pistol. Hit ten amber signals within 45 seconds. A correct hit flashes mint-white before the next signal lights. The arcade magazine holds eight rounds, so each run includes a reload. The scoreboard counts every shot and shows the percentage that hit the lit signal. Your fastest finish is saved locally. Step away from the line to end a run.

On foot, hold **Tab** or **LB** to open the weapon wheel. Point with the mouse or right stick and release to equip. The wheel includes the Glock, katana, and all seven Animated FPS Weapons Part 1 models. Click or press **RT** to slash with the katana. Each press advances to the next of four swings. Each landed slash can detach another limb. The SMG, assault rifle, and machine gun support held fire. Each gun keeps its magazine when you switch. Bullets stop at the first solid surface or target. A headshot drops a pedestrian in one hit. Aim at the head during a katana swing to sever it. A hard vehicle impact knocks out a traffic light. Traffic stops before crossing the affected approach. A rocket blast throws exposed pedestrians within nine metres and tears off their limbs. Solid walls shield pedestrians. Rockets can wreck vehicles. A burning traffic car stops on its route. Repair your car in the driver seat to extinguish the fire.

Feedback strength in the Drive pause menu cycles through Off, Reduced and Normal. More Mountains Feel adds spring motion to movement, boarding, landings and nearby impacts, plus interface feedback for selections and map pins. Compatible controllers also receive brief vibration cues.

The traffic fleet includes eight Fantastic City Generator models: Vesta, Fiat 147, Tempra, City delivery truck, Furgao van, Gran Fury, Soul and City compact. Each has rear-wheel drive and its own dimensions and handling. Taking a vehicle preserves its body and paint. **Esc → Vehicle** opens the fleet selector. **Esc → Drive** includes fast sprint. On foot you can fire, revive at the same spot with brief protection, or use Unstuck to find nearby open ground.

## Create a location

Choose **Create area** on the title screen to generate a U.S. neighborhood from its center coordinates, dimensions and population. Generating an area requires internet access. Saved areas work offline. You can also open **Borough Drive → Location Builder** in Unity. See **Location Builder.md** for pack creation and sharing.

## Personal car tuning

Open **Esc → Vehicle → Tuning**. Mouse buttons, arrow keys and the controller D-pad adjust engine torque, steering lock, rear tire grip, brake force and suspension stiffness. Each control spans 80% to 120% in ten-point steps. Each driver saves a separate setup for each model on their PC. Selecting or taking over a model recalls that driver’s setup. **Restore stock tuning** resets the current model to 100%. Lower rear tire grip one step for an easier slide.

## Choose a district

On the title screen, select **Map** to cycle through installed districts, then start a drive. During a drive, open **Esc → World → Travel together** to browse installed districts. Select a district, then confirm the trip. Guests can suggest a destination. The host can accept it or choose another district that both players have. Both players load the new district over the existing connection. A new visit starts with a fresh crowd and upright fixtures. Joining a friend already in Frederick loads their district automatically.

Frederick measures 1,200 × 960 metres. The road and minimap share an origin at OSM node 103019857 at Market and Patrick. The guest starts nine metres behind the host. Frederick’s twenty 240-metre pedestrian zones each target 80 residents at 1×, for 1,600 across the map. The host activates neighborhoods near either driver and retires distant agents and physics bodies. Returning to a zone restores its residents for that visit.

## Drive together

Both players extract the same Windows ZIP. Choose **Multiplayer** on the title screen or in the pause menu.

1. The host selects **Host an internet drive**, then **Copy internet IP**. Send this public IPv4 address to your friend. On the same LAN choose **Host on local network** and copy the local address.
2. Your friend selects **Paste friend’s IP** or types it into **Friend’s IPv4**, then selects **Join drive**.
3. Resume with Esc or Menu. A cyan dot marks the other driver on the minimap. Both drivers see the paint and accumulated spatters on each car.

Internet hosting uses Mono.Nat to request a temporary TCP 47778 port forward from a UPnP router and looks up the public IPv4 using ipify. Manual forwarding to the host PC's LAN IPv4 also works. Allow the game through Windows Firewall on the host. Upstream NAT requires forwarding at each router or a public IPv4 from the ISP. The guest enters the host's reachable IP directly. The host can stop hosting at any time. A player who disconnects can rejoin the same host. A menu brakes the local car while the other driver can continue.

## Drive options

Open **Esc → Vehicle** for super speed, super handling, damage immunity and headlights. Open **Esc → World** for night lighting and jump ramps. World also lets the solo driver or multiplayer host set separate pedestrian (Off through 2×) and NPC car (Off through 4×) multipliers. Select a row and press Left or Right on the keyboard or D-pad, or click its minus and plus buttons. The targets adapt to the selected district. Changes apply during the drive and synchronize to the guest. Reducing traffic preserves occupied and player-parked cars. Manhattan has three ramps and Frederick has four. One is in the northbound lane about 55 metres ahead of the Market and Patrick spawn. Night lighting adds a moon, pools of warm light under streetlights, lit windows, and low beams that follow each car. Turning on immunity repairs the current car in place. Each driver chooses their own assists and headlights. The host controls night lighting and ramps for both players. Ramp markers are amber on the minimap.

The camera button cycles chase, driver-seat cockpit with live gauges and steering wheel, and hood views. Hold the right mouse button to look around in any view. Release it to recenter. The right stick looks around and Q / E looks sideways. M expands the live map in the center of the screen, with the driving camera visible on both sides. You can keep driving while both cars move on the same north-up projection as the minimap. Scroll or press + / − to zoom. Drag or use the arrow keys to pan, and press F to follow your car. On a controller, use the shoulders to zoom, the right stick to pan and R3 to follow. Street names adjust to the view, and pedestrians appear as small dots when zoomed in.

Choose **Paint** under **Vehicle** to cycle through nine finishes. The selection is saved on this PC. **World → Ambient volume** controls the wind. The cabin muffles exterior sound.

## Graphics

Open **Graphics** in the pause menu. Choose Performance, Balanced or High, then tune color grading, bloom, depth of field, vignette, sun rays, shadows, chromatic aberration and crowd draw distance individually. The cinematic chase camera looks into corners. Choose Classic for the original chase framing. Driving HUD can show all controls, instruments only or a clean view. Graphics settings are saved locally.

## Pedestrians

At 1×, Manhattan targets 200 pedestrians and five NPC cars. Frederick uses the larger zoned population described above. Four rigged outfits come from the supplied npc_casual_set_00 pack. A baked Unity NavMesh covers the pavements, gardens and mapped crossings. Building footprints, fences, walls, bollards and tree trunks cut holes in it. Ordinary walks stay on these surfaces. A separate road area lets a pedestrian returning from a fall reach the curb.

Walking uses distance-driven steps with planted feet, leg inverse kinematics and shoe-to-ground calibration. Vehicle contact activates a jointed ragdoll, briefly slows the car and preserves its condition. Spray lands on nearby surfaces. Marks dry and fade over about three minutes, with up to 2,048 marks retained. Spatters on the car remain until repair or reset. Surviving pedestrians stand where they landed once there is clearance, then continue on the sidewalk or walk back from the road. Impact damage accumulates. At zero health, the pedestrian remains down for the session.

The host schedules route choices and simulates falls. Guests interpolate walking snapshots, animate nearby models and receive compressed bone poses for nearby active falls. Distant characters update less frequently. The supplied art is included in the local Unity project. Share the compiled Windows player with your friend.

## Unity project

Open the extracted **BoroughDrive** folder in Unity Hub with Unity **6000.6.7f1**. Open **Assets/Scenes/FinancialDistrict.unity** and press Play. The scene includes the district, camera, and lighting. The session constructs the coupe, suspension, intersection signs, sound, and HUD at startup. The editor project includes the Coplay Unity MCP bridge. Package restoration on a fresh machine requires internet access.

After changing the map source, use **Borough Drive → Bake pedestrian navigation** to regenerate the walking NavMesh. The **Borough Drive → Rebuild district scene** editor menu reconstructs the scene from the included map and meshes. File → Build Profiles can build the enabled scene as a Windows x86-64 player.

## Map and physics

Manhattan’s playable rectangle measures 620 × 400 metres. A narrow ring of buildings outside the perimeter provides a skyline. Street positions, building footprints, mapped trees and several barrier types come from OpenStreetMap. The importer converts local latitude and longitude to metres. It joins road strips into continuous junctions, cuts sidewalks around the carriageway, and extrudes building footprints. It uses mapped dimensions and tower setbacks where available. USGS terrain supplies the grade. NPC traffic follows directed OSM road circuits with mapped signals, stop and yield controls. Street furniture is baked from feature tags. Shelters, bus stops, sculptures, hydrants and benches have separate geometry, and fixed objects contribute collision and pedestrian exclusions. Missing measurements, storefront lettering and sculpture detail are approximated.

A 1,360 kg rigid body rides on four sprung WheelColliders. Only the two rear wheels receive engine torque. Under throttle the rear tires lose a little cornering grip, which returns as you lift. Steering decreases with speed. Service brakes act on all four wheels, the handbrake on the rear axle. The impact calculation uses contact-normal speed and the collision impulse per unit mass to estimate absorbed energy. Damage, tire response, and engine torque are tuned for this prototype.

Signs release at about 14 mph of closing speed into the shaft and streetlights at about 24 mph. Shallow scrapes can leave a pole standing. Breaking the mount costs forward momentum. Fallen streetlights go dark. The host shares falling and settled fixture poses with the guest. Nearby pedestrians can brace or raise an arm when a driver's path passes close to them. Guests receive the gesture in the existing pedestrian snapshot. Short positional reaction and impact sounds use three reusable voices. Mono.Nat is included under the MIT license in Assets/Plugins/MonoNat.

## Map source and credits

Map data © OpenStreetMap contributors, available under the Open Database License 1.0. The bundled source snapshot and derived map geometry and locator map are provided under the same license. Attribution and license details are available at [OpenStreetMap copyright](https://www.openstreetmap.org/copyright) and [Open Database License](https://opendatacommons.org/licenses/odbl/1-0/).

The source archive contains the November 28, 2026 download in **MapSource/district.osm.gz** and the reproducible conversion in **MapSource/bake_district.py**. The extract was downloaded from the [OSM API](https://api.openstreetmap.org/api/0.6/map?bbox=-74.0162,40.7024,-74.0066,40.7083). To regenerate the derived assets, install Python with NumPy, Shapely 2.1+, mapbox-earcut, and Pillow, then run the converter. Unity reimports the geometry, street metadata and locator texture. Normal play and editing use the baked files.

The Frederick snapshot is in **MapSource/frederick.osm.gz**. Its [OSM API extract](https://api.openstreetmap.org/api/0.6/map?bbox=-77.4193,39.4085,-77.4027,39.4201) includes Carroll Creek and the Market–Patrick junction. Run the same converter with **--frederick**, then use **Borough Drive → Bake Frederick navigation**. Both districts use their baked data offline.

The coupe, procedural materials, and sound effects were created for Borough Drive. Barlow and Barlow Condensed are licensed under the SIL Open Font License. See the included font license files. The editor bridge includes its own license.

## Surveyed terrain and building addresses

USGS 3DEP rasters and request URLs are in MapSource. The baker reads WGS84 GeoTIFF pixel centers against the same projection used by the OSM district. Terrain triangles, collision and pedestrian decks use the same interpolator. Heights in the player are relative to the district datum in Streets.json. Water comes from mapped shoreline direction, water areas and above-ground channels. The compact Manhattan shore supplement continues the coast beyond the original extract.

Each district's Streets.json contains a building register (OSM ID, use, mapped name, material, coordinates and matched address sources), address and POI positions, and baked sign layouts. The full map shows nearby records at 1.8× and closer. Business and institution names are source snapshots. Geometries and signage are street-scale approximations.

To regenerate the geography, run MapSource/bake_district.py for Manhattan and again with --frederick. Then run both pedestrian navigation bake commands in Unity before building. The checked-in scans and atlas resources work offline. MapSource/bake_surface_detail.py refreshes both photographic material atlases from Poly Haven. MapSource/SurfaceSources.json records scan dimensions, original files, authors and license. MapSource/fetch_addresses.py refreshes public address points in the map bounds.

Version 1.13 adds recessed shop and lobby bays, georeferenced building parts, sourced storefront marks and sidewalk newsstands. Generated areas use the bundled brand library in MapSource/BrandMarks. New York City areas also fetch NYC Parks Properties and PLUTO parcel attributes. Water Street and Hanover Square frontage references are listed in Map sources and materials.txt.

Pedestrian reaction audio includes synthesized English performances. Indian English voices were generated with Indic Tiny TTS: Indian English by Sulabh Katiyar (CC BY 4.0), trained on the LIMMITS 2024 corpus from the SYSPIN project (© Indian Institute of Science, Bangalore, SPIRE Lab). The takes were edited and mixed for the game. https://huggingface.co/sulabhkatiyar/indic-tiny-tts-english | https://creativecommons.org/licenses/by/4.0/ . Additional short English reactions were generated with Kokoro-82M (Apache 2.0).
