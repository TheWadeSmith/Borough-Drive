# Create Area for Windows

## Street Architecture Windows edition

The [Street Architecture Windows ZIP](<Borough Drive - Street Architecture Windows.zip>) is a separate playable build. Its Create Area generator includes the regional building kits, lot structures and ballfield assemblies. The [street architecture gallery](<Street architecture review/Gallery/Street architecture.html>) contains the matched Spruce Street images, two garage corrections, a Canton loading dock and both packaged park walks. The [editable Blender kits](<Borough Drive - Regional Art Kits.zip>) and [portable evidence gallery](<Borough Drive - Street architecture evidence.zip>) accompany this edition.

## Original Create Area Windows package

The current Windows package includes the street architecture, planting and park generator. The [street and park field report](<Park field verification/Street and park field report.html>) contains the packaged walks, source maps, frontage comparisons and frame times. The [package receipt](<Park field verification/Package verification.json>) identifies the current ZIP.

## Earlier Create Area release

Open **Borough Drive - Create Area Windows → Borough Drive → Borough Drive.exe**. Saint Paul’s Chapel is installed in the local Saved Areas library. Choose **Create Area → Saved areas** on a fresh launch. The corrected build also generates new places from the title screen.

## Saint Paul’s Chapel

The original detailed 1,500 × 1,500 m request failed at 59% after reporting 313 of 1,249 buildings. A surveyed roof had usable fallback LiDAR returns. Its projection pass still read the empty primary sample set. The generator now passes the samples that produced the accepted roof fit.

The next run wrote a 324.33 MiB district mesh and the Windows player rejected it at 99%. Landmark meshes had been added after the size calculation. The generator now budgets the complete landmark and street geometry before filling its remaining space with upper-window details nearest spawn. The same request passed the 320 MiB reader limit with a 318.99 MiB mesh. A fresh launch of the distributed executable opened the file from the player’s actual save folder.

The Chapel has a mapped landmark icon at **209 Broadway**. The area contains 804 road fragments, 36 traffic circuits and 15,926 pedestrian anchors. The first drive began on Fulton Street. The church’s stone material and mapped parts are present, but its façade uses procedural windows and its exterior still needs visual verification.

## Ordinary street comparison

Port Street in Easton exposed three recognition problems. Missing houses left gaps through a residential block. Breaks between curbs and frontages interrupted walking routes. The courthouse lacked its prominent roof projection. The field release brought the footprint count from 39 to 246, added frontage walks with their inference recorded, and recovered the courthouse projection from LiDAR. The real block’s mature canopy, porch steps, brick paving and the courthouse cupola still differ. The neighborhood field report includes the source photograph, aerial reference and same-position driver captures.

## Places and performance

The boundary preview, driving minimap and full map show small category icons for mapped landmarks, civic buildings, medical services, transit, parks and businesses. Hovering a full-map icon reveals its identity and mapped address where available. Zoom and proximity control marker density. Whole-town Oxford and a previously saved Easton map were checked in the icon release.

Four alternating bakes with frozen Easton inputs averaged 65.60 s before optimization and 53.99 s after, a 17.7% reduction. A creation-screen pair with reusable downloads took 69.01 s and 58.23 s. All 246 building records matched and the pedestrian data, traffic routes, map image and storefront atlas matched byte for byte. In the dense Philadelphia test, 4,096 address queries over 977 records took 71.59 ms by full scan and 1.80 ms using the index.

The Chapel fix also reuses fixed road and building clearance shapes when placing signs and barriers. Profiling the 1.5 km district found the sign loop repeatedly buffering the entire road network. The building-part lookup now queries a spatial index and preserves source ordering. A sample of 105 Chapel building outlines produced the same 107 ordered matches among 1,786 parts.

## Player checks

| Area | Generation (s) | Drive (m) | Walk (m) | Driving p99 (ms) | Worst driving frame (ms) | Reboarded and cold-reloaded |
|---|---:|---:|---:|---:|---:|:---:|
| Easton | 49.2 | 121.0 | 49.7 | 16.7 | 18.5 | Yes |
| Old City | 43.7 | 142.7 | 39.5 | 16.7 | 16.8 | Yes |
| Gravelbourg | 32.0 | 152.0 | 36.4 | 16.7 | 18.0 | Yes |
| Saint Paul's Chapel | 758.9 | 164.4 | 66.2 | 20.6 | 30.1 | Yes |
| Yackandandah | 511.4 | 132.4 | 69.8 | 16.8 | 38.2 | Yes |
| Lewisburg | 174.0 | 117.2 | 70.7 | 16.7 | 39.2 | Yes |

Generation was timed from the first build-progress entry to the ready-screen capture. The runs could reuse completed downloads. Driving and walking values are displacement. Each recorded route passed all its driving and walking waypoints. Frame times cover driving with virtual controls at 1280 × 720 and exclude generation and loading. Other players or builds could be active on this workstation. The Chapel row uses a repeat after the other test players had exited. An earlier final-player run that overlapped another player starting recorded a 44.4 ms p99 and a 636.4 ms worst frame. Its drive and walk also completed. The first High Street drive in Yackandandah recorded a 120.5 ms worst frame. The frozen-input Easton series is the controlled generation comparison.

The current Unity build compiled with zero errors and 80 warnings. During final verification three UI methods changed to keep the completion summary inside the scrollable activity history. The Easton and Philadelphia road runs straddled those UI builds. The final player completed fresh Create Area generation and rendered the full three-line Easton completion summary. Gravelbourg, Chapel, and the held-out Lewisburg checks used the same final generator. The original field report includes independent Downtown Frederick and Financial District benchmarks, five cold reloads, bridge testing, and a failed-regeneration test.

## Recovery, holdouts and limitations

A water-only Philadelphia regeneration displayed a recovery action and retained the previous saved file and catalog key. The build log displays complete entries, including wrapped messages. The boundary screen displays the multiplication sign, separator and copyright credit correctly.

Yackandandah’s town-name search initially placed the boundary outside the town centre and failed the connected-road check. Searching for High Street in the same town produced a playable left-driving area. Market Street in Lewisburg was first requested after the final code changes, using the packaged place-search screen. No location-specific edits followed. The Lewisburg test drove Market Street to South Front Street, walked to a block destination and returned to the car. On cold reload the map identified Culture Coffee at 326 Market Street.

Sparse regions can still have generic buildings and incomplete sidewalks. On a separate Easton courthouse curb the earlier field test stalled on foot and recorded a 133.7 ms driving spike. Full-detail builds can spend minutes in street geometry, source requests and pedestrian navigation. The early time estimate can be optimistic on a dense district.

## Multiplayer travel

Two local Windows players travelled to generated Easton using the existing host and guest flow.

Arrived True in Easton courthouse blocks, visit 1, received 87 frames, separation 10.5 m

Arrived True in Easton courthouse blocks, visit 1, received 92 frames, separation 10.5 m

## Captures and original records

- [Complete activity text](<Saint Pauls Chapel verification/Complete activity text.png>)
- [Chapel boundary and map icons](<Saint Pauls Chapel verification/Boundary review.png>)
- [Chapel driver view on Fulton Street](<Saint Pauls Chapel verification/Saint Paul's Chapel approach.jpg>)
- [Field comparison gallery and real-world references](<Neighborhood field test/Field report/Field report.html>)
- [Port Street before and after](<Neighborhood field test/Field report/Images/Port Street before and after.jpg>)
- [Washington Street intersection](<Neighborhood field test/Field report/Images/Washington Street intersection.jpg>)
- [Road test measurements](<Saint Pauls Chapel verification/Road test measurements.csv>)
- [Windowed player and generator measurements from the icon pass](<Generated map icons/Generation measurements.json>)
- [Final Windows archive verification](<Saint Pauls Chapel verification/Windows build verification.txt>)
