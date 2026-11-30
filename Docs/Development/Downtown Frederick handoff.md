# Downtown Frederick street materials

[Windows build](<L:/Borough Drive QA/Frederick Downtown/Borough Drive ALPHA 1.23.0 - Frederick Street Materials Windows.zip>) · [Street comparison](<L:/Borough Drive QA/Frederick Downtown/North Market street comparison.jpg>) · [Sidewalk texture comparison](<L:/Borough Drive QA/Frederick Downtown/North Market sidewalk texture.jpg>)

## What the player sees

137 North Market Street now has five aligned sash windows on each upper floor. The earlier player had three per floor. Within a row the revised sashes share head height, sill height and width. The lower row is 2.26 m tall and the upper row is 1.94 m in the generated model. The two rows share their five bay axes. All ten openings are above the storefront and mutually clear. The photograph establishes the count, relative sizes and alignment. The generator fits absolute heights to the existing shell.

The game applies a pale paint film to the upper street brickwork. Eight separate pier samples showed horizontal joints repeating at an estimated 7.6 cm. A Maryland assessment independently identifies commercial brick. The paint sample is RGB 212, 210, 203. The material uses repeating mortar relief and suppresses clipped highlights under the player's sun. The neighboring red-brick fronts keep their own finish. The weakest matches are the windows' shallow segmental heads, the crown and the ground-floor shop. The game gives the windows square heads and simplified glass. The storefront still uses inferred joinery.

The photograph's title and description say 117. Its fascia reads AGAVE 137. At generation time the native Windows text reader returned two partial readings of the same distinctive business word. The mapped tenant and municipal address agree on 137, and the camera faces that frontage from across the street. The generator saved the catalogued address, corrected assignment, date, author and confidence. No evaluation labels were supplied. No. 117 received none of the photographed windows. This check established one corrected front. Where a contradictory caption cannot be resolved, the frontage keeps its existing evidence or fallback. Windows OCR availability depends on the installed language support. [Photograph by Acroterion, 12 December 2023](https://commons.wikimedia.org/wiki/File:117_N_Market_St_Frederick_MD1.jpg) · [Crop license, CC BY-SA 4.0](https://creativecommons.org/licenses/by-sa/4.0) · [Maryland assessment source](https://opendata.maryland.gov/resource/gx8c-a963.json)

The earlier stained-wood fix is also in this ZIP. The photograph and saved player frame show grain running along the rails and down the stiles. The game finish is still paler, and the middle shop recess remains filled. These are existing Strasbourg images. [Wood reference](<L:/Borough Drive QA/Serruriers/reference-2.jpg>) · [Wood in the player](<L:/Borough Drive QA/Serruriers/wood-reopen/Unlettered-2.jpg>)

## Measured wait to movement

| Frederick, same 1,200 × 960 m request | Before | Revised |
|---|---:|---:|
| Create Area confirmation to 10 cm of movement | 444.03 s | 390.14 s |
| Sources and setup before terrain and geometry baking | 79.49 s | 78.10 s |
| District bake including street-photo work and navigation | 354.59 s | 302.40 s |
| Area packing and writing | 3.81 s | 3.65 s |
| Map written to controls ready | 5.89 s | 5.73 s |
| Controls ready to confirmed movement | 0.26 s | 0.26 s |
| Saved district selection to movement | 4.78 s | 4.42 s |
| ↳ Read and scene preparation before mesh construction | 0.43 s | 0.44 s |
| ↳ Unity mesh construction | 1.84 s | 1.68 s |
| ↳ Remaining setup, activation and movement | 2.50 s | 2.29 s |

Parking generation fell from 59.64 s to 8.00 s inside the bake. It now computes a candidate's clearance buffer once, searches neighboring grid cells and reuses the trimmed vegetation mask. GEOS still decides exact intersections. The 1,490 stall records and 600 parked-car records were identical. Four of 59 lot boundaries differed on the final live-source run. The largest difference was 14.27 m² and its inferred entry moved about 6.2 m on the same road. The earlier optimized run reproduced all 59 baseline lots. The cause of the final boundary differences is unresolved.

Address-captioned photo discovery and the business-name check took 2.29 s. Face registration, surface interpretation and emission took 0.26 s. Existing photo setup took 0.53 s. These measurements are included in the bake. New progress messages report paving, photo registration and address checks. The optimization removes generation work before the district is written. Post-start frame times were not sampled.

## Test and package

The test used the packaged Create Area form with its request fields filled by the harness, ordinary confirmation and normal map publication. It exercised the existing downtown Frederick rectangle centered at latitude 39.414176, longitude −77.4109832. West, south, east and north bounds were −77.417960, 39.409854, −77.404007, 39.418498. The normal startup grounded four wheels and drove 6.21 m on North Market Street. Saved-area timing began at the same selection handler used by Drive. The capture harness bypassed the literal saved-area menu click. The built-in Frederick Resources map was outside this timing comparison.

Each timed first generation started with an empty area download cache and four residents per zone. These are individual live-network runs on the same machine with Python profiling enabled. OSM entity IDs and versions, aerial imagery, the surveyed roof raster and the ground control matched. The revised district contained one extra USA Structures footprint and 27 extra walk anchors. The save grew from 66,371,213 to 66,581,525 bytes. Archive verification briefly shared disk I/O with the revised bake. A single saved reopen cannot establish a repeatable 0.36 s gain. The final stock-renderer capture followed a paint brightness adjustment on the same generated save. The timings precede that adjustment.

The ZIP uses the ALPHA 1.23.0 RES2 Engines gameplay parent and Registered Street Walls generator lineage. Compared with RES2, two of 5,140 managed methods changed, both in district material rendering. This preserves the code for engines, five-character invites, controller support and 4K menus by inspection. Those gameplay features were not rerun. All checks used an isolated Windows desktop, private preferences, disabled test audio and internal input. The final screenshot used the release gameplay DLL. The files used to render that save matched the ZIP apart from the QA identity and audio configuration. The timed builds also used two instrumented generation scripts. The ZIP retains normal gameplay audio. Existing generated districts need regeneration for new evidence and window geometry.

SHA-256: `1b383e251e28443181c0c6e4a69e620486cfee84992e34686136909263944141`

[Measurements and observed openings](<L:/Borough Drive QA/Frederick Downtown/Frederick measurements.json>) · [Release verification](<L:/Borough Drive QA/Frederick Downtown/Release verification.json>) · [Player file comparison](<L:/Borough Drive QA/Frederick Downtown/final-material/package-comparison.json>) · [Same-position full release frame](<L:/Borough Drive QA/Frederick Downtown/final-material/Unlettered-1.jpg>)
