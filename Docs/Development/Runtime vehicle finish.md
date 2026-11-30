# Borough Drive ALPHA 1.23.0 · runtime vehicle finish

[Launch the Windows player](<../Player/Borough Drive/Borough Drive.exe>) · [Compare the Sedan at native pixel size](<Sedan comparison.png>) · [Watch the drive on North Market Street](<North Market drive.mp4>)

In Downtown Frederick, the Carmine Sedan now reflects the brick storefronts across its hood, fenders and front doors. The headlight lenses, grille and wheel spokes retain their own colors. The sidewalls stay dark. A yellow traffic vehicle follows the Sedan in the same shot. Near the end of the drive a brighter highlight crosses the front bodywork as the car reaches sunlight. [Complete before frame](<Before - North Market.png>) · [Complete after frame](<After - North Market.png>)

## What changed in play

The previous body shader multiplied unpainted atlas pixels by the vendor's base paint. On this Sedan that tinted the lights and wheel spokes dark green. The shader now applies the selected paint only within its alpha mask. The clearcoat uses the mesh normals, a directional highlight, shadow attenuation and a street reflection shared by nearby cars. The single 128-pixel cubemap refreshes one face at a time and publishes completed captures. Position correction gives the reflection motion along a straight street. Distant cars use the game's existing day or night cubemap. Rubber, rough trim, scuffs and panel backs receive little or no clearcoat. Burning sets the coat contribution to zero. Glass retains its transparent material.

All nine road-body materials previously used point filtering and one mip level. The Sedan, Phantom and police car also used 1024-pixel atlases despite the collection containing 2048-pixel originals. Each now uses its native 2048-pixel atlas with a 12-level mip chain, BC7, trilinear filtering and 4× anisotropy. The existing wheel, door and body normals are retained. The combined traffic bodies use the same materials. Player and peer cars, police and detached pieces also reuse those finishes. Detached panels retain their wear, burn, paint and spatter properties. [Packed materials](<Fleet paths.json>) · [Texture formats and hashes](<Textures.json>)

## Downtown Frederick check

The matched captures used the generated Downtown Frederick save, North Market Street, the same car, paint, position and directional sunlight. The game camera rendered through the normal driving image effects at 1024×576, 100% render scale, 2× MSAA, City film, subtle depth of field and soft shadows. For the comparison its viewing offset was fixed 3.3 m left, 1.35 m up and 4.65 m ahead of the car, at 47° vertical field of view. Driving input was an in-process W key applied to the ordinary vehicle controller. The updated run covered 34.76 m and reached 52.5 km/h in 4.41 s. The MP4 contains native-size samples captured about ten times per second and has no audio track. [Source area used for the drive](<L:/Borough Drive QA/Frederick Downtown/final-material/Saved areas/area-downtown-frederick-9a24386301.borougharea>)

| Frame interval on this short pass | Before | After |
| --- | ---: | ---: |
| Median | 16.70 ms | 16.75 ms |
| 95th percentile | 18.82 ms | 18.73 ms |
| Maximum | 21.69 ms | 23.63 ms |

These are wall-clock intervals including capture overhead, from one pair of short runs on this machine. [Timing samples](<Frame times.json>) · [After-run CSV](<After frames.csv>)

Both comparisons ran offscreen on the same private Windows desktop with disabled Unity audio and zero master volume. An initial attempt to read the hidden window's backbuffer returned black. Direct readback of the offscreen game camera supplied the delivered images. With audio disabled, the stock RES2 engine attempted to fill unavailable clips in that first attempt. The paired capture builds skipped the road-engine audio call identically. Three clip-initialization warnings remained in each completed run. The retail player retains the baseline audio methods, normal audio settings and RES2 bank. The only Unity data file that differs between the final capture build and the retail player is the global settings file used for test isolation. [Isolation record](<After isolation.json>) · [After player log](<After player.log>)

## Release and integration

The canonical deliverable is the playable folder linked above. Its exact parent ZIP is `L:/Borough Drive QA/Frederick Downtown/Borough Drive ALPHA 1.23.0 - Frederick Street Materials Windows.zip`, SHA-256 `1b383e251e28443181c0c6e4a69e620486cfee84992e34686136909263944141`. The parent manifest traces gameplay to the RES2 Engines release `eace9b1287f6352998f8356e3e6b6014d1e635c2f851fc62db5901130ff0c879`. The unchanged-file check covers 1,616 files, including the packaged RES2 bank, private lobby relay and AreaBuilder. The release retains version 1.23.0.

The retail data changed one existing shader and nine existing atlas objects, retaining their serialized references. Of 5,140 compared gameplay methods, only the district initialization method changed, to attach the shared reflection capture. The added VehicleStreetFinish.dll supplies that component. The release manifest identifies all three changed or added files by hash. [Release manifest](<Release verification.json>) · [Packed object changes](<Packed changes.json>) · [Managed comparison](<Managed changes.txt>)

For the combined project, the active source changes are in the collection body shader, road atlas importer metadata, the three fleet material texture references, FleetMeshBaker, VehicleStreetReflection and its call in DriveExtras.Initialize. Merge this call with concurrent work on DriveExtras. The verified release derives from the Frederick parent and does not incorporate later police or Dispatch changes. The normal Unity source build compiles the reflection component directly.

The moving Sedan and ordinary traffic were visually checked. Parked vehicles, remote players, the police model, nighttime, detached panels and scorched vehicles were checked through their material and code paths only. This pass did not test those cases separately, speaker playback, multiplayer connectivity or sustained performance.
