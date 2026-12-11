## Generate a district inside the Windows game

Choose **Create area** on the title screen. Search for a place, choose a result, and adjust its suggested footprint or enter coordinates manually. Pick a 360 m, 640 m, 1 km or 1.5 km square, or enter a custom width and depth of 240–1,500 metres per side. Set a target of 1–100 pedestrians per zone. Center the area on a connected U.S. street grid inside USGS 3DEP coverage. The builder checks the selected rectangle for a complete public street block, then checks directed traffic and two separate road spawns. Choose **Generate area** and then **Drive now**, or return to the main menu to host it.

**Open areas folder** opens the per-user Locations directory. Send the same .borougharea file to a friend and have them place it there before starting the game. The file contains the source extract, terrain, attribution and any matched survey data. Generating requires internet. Driving saved areas works offline. New places use mapped geometry, the game's street and facade materials, and the same traffic and pedestrian systems. Where four-band USDA NAIP imagery is available, its red and infrared bands locate vegetation and its visible bands supply roof colors. Maryland dwelling surveys can supply story counts. Small homes with missing roof shapes use approximate pitched profiles. Exterior surveys vary by location. Unrecorded facade details are approximations.

In supported East Coast areas, the worker saves local building observations after it finishes writing an area package. Future builds can estimate an otherwise unknown height when nearby survey examples have beaten the original fallback on geographically separate blocks. Roof-shape and wall-material comparisons currently run in the background for evaluation. Reopening a saved map uses its original geometry. Rebuilding it uses the current worker and local evidence. The learning databases stay on this PC in the area download cache and are excluded from shared area files.

The Windows build postprocessor installs the bundled CPython distribution and numerical libraries from AreaTools/runtime.zip. The project includes the archive and the worker scripts. The editor also installs the worker under Library before entering Play mode.

# Add a location to Borough Drive

The Windows game reads location packs at startup. The Unity project includes the authoring tool and an editable State Circle example. Players only need the Windows ZIP.

## Build a district

1. Open this project with **Unity 6000.6.7f1** on Windows. Install Python 3.11 or 3.12 and make sure `python` is available on PATH.
2. Select **Borough Drive → Location Builder** in the Unity menu. Enter a location name, region and pack ID, such as `annapolis`. Use a different ID for each district.
3. Enter the latitude and longitude of a public street or intersection. Choose a width and depth from 240 to 1,500 metres and a population from 1 to 100 people per zone. Centering a map on a few connected blocks gives traffic multiple routes. The terrain source is USGS 3DEP, so choose an area with US elevation coverage.
4. Click **Bake and export Windows location** and choose an output folder. The first bake downloads Python dependencies into the project's Library folder. The next steps fetch the map and elevation, construct the streetscape, bake the navigation mesh in Unity, and export the pack. The window shows progress. Detailed errors go to `Library/LocationBuilder.log`.
5. Put the `.boroughmap` file in **Locations** next to **Borough Drive.exe**. Restart the game, click **Map** on the title screen until the new district appears, and start a drive. The Editor reads packs from a **Locations** folder at the project root. Share the accompanying **.map-data.zip** when distributing your district.

For multiplayer, install the identical pack on both PCs. Open Esc > World > Travel together to browse installed districts. A guest can suggest a district, and the host confirms a destination both players have. The game matches packs by content, so the order of files on the two PCs can differ.

## What gets generated

- Roads follow the OSM centerlines, widths and lane tags. The player spawn snaps to a public road near the center. The minimap, ground mesh, building footprints, water and street names share one local coordinate system.
- Building geometry uses mapped heights, building parts, roof shapes and materials when available. Plaques and storefronts use mapped names and addresses. Street-facing sills, entrance frames and cornices add depth. Unmapped details use architectural approximations.
- Street furniture uses OSM feature tags. A bus stop has a pole and timetable, with a roof where a shelter is mapped. Statues, memorials, benches, bicycle racks, hydrants, mailboxes and other supported features have their own geometry. Fixed objects share tiled meshes, and pedestrian navigation accounts for their footprints. Models and mural panels are original interpretations of the mapped objects.
- The pedestrian grid divides the footprint into up to 25 zones. The population setting is a ceiling for each zone. Waterfront and other sparse zones use only the available walking anchors. The host streams the neighborhoods around both players and runs navigation.
- Sidewalks, accessible streetside space, grass and crossings are baked around buildings, barriers and water. A separate recovery area lets a fallen pedestrian return from the road. Directed traffic circuits honor OSM one-way tags and mapped stop, yield and signal nodes.
- The tool looks for a safe optional ramp site. If no complete traffic circuit fits, it reports the problem so you can expand or shift the bounds. OSM and USGS downloads are cached under `MapSource/Locations/<id>`. Rebaking a changed region refreshes the matching sources.

The bundled example covers **State Circle, Annapolis, Maryland**, centered at **38.9782, −76.49115**. Its footprint is 720 × 620 metres with a 3 × 3 grid and 30 people per zone. The example configuration and original geographic inputs are in `MapSource/Locations/annapolis`.

## Source and attribution

Whole City uses OpenFreeMap vector tiles for outer sections. The detailed center uses original OpenStreetMap features for road tags, entrances and building parts. OpenStreetMap permits commercial use without royalties or a revenue threshold. Credit the contributors and follow the ODbL when distributing covered databases or adaptations. The hosted OpenFreeMap service allows each user-initiated offline download up to 3,000 tiles and 50 MB. Create Area fetches these tiles sequentially and reuses the same bytes for water, roads and buildings. [OpenStreetMap copyright and license](https://www.openstreetmap.org/copyright) · [OpenFreeMap terms](https://openfreemap.org/tos/)

ESA WorldCover 2021 supplies 10 m cropland classes alongside aerial imagery, and tree, shrub and grassland classes where four-band aerial evidence is missing. The generator uses cropland to finish exposed field ground. Visible vegetation, regional surveys, roads, water and mapped uses take precedence. These cells identify broad cover and cannot locate individual trees or establish a field's crop species. [WorldCover 2021 dataset and license](https://doi.org/10.5281/zenodo.7254221)

Copernicus DEM GLO-30 supplies a roughly 30 m elevation fallback when preferred terrain sources cannot serve the area. Its digital surface model can include roofs and treetops. NASA POWER supplies optional 1991–2020 regional temperature and precipitation normals in Saved Areas. Saved maps retain source credits and can reopen offline. [Copernicus DEM](https://registry.opendata.aws/copernicus-dem/) · [NASA POWER](https://power.larc.nasa.gov/docs/services/api/)

Vegetation uses the same placement rules for built-in and generated districts. Individual OSM tree nodes and tree rows take priority. Mapped height, crown diameter and leaf type influence the model where available. Inside the Chesapeake watershed, the builder also checks regional land-cover classes for canopy and scrub. A tree sampled inside a canopy patch approximates a stem location. Parks and lawns can remain open. The builder excludes mapped paths, roads, water, hard surfaces and buildings from inferred planting. Tree trunks and hedge cores contribute to pedestrian navigation and vehicle collisions.

The generated area includes its regional survey TIFF and source URL when available. The land-cover survey represents 2017–2018 conditions. The UVM Spatial Analysis Laboratory developed it with Chesapeake Conservancy and USGS. [Chesapeake Bay land-cover service](https://cicgis.org/arcgis/rest/services/LULC/chesapeakebay_landcover_20172018_v2_tif/ImageServer)

Map data © OpenStreetMap contributors, licensed under ODbL 1.0. The data archive includes the original extract, derived map geometry, road metadata, USGS elevation raster and source URLs. The common surface scans are CC0 materials from Poly Haven, credited in the game. Public height records used for the two built-in districts come from NYC Open Data and Frederick County GIS.


## District title photography

Run the Windows player with `-districtPhotos "C:\BoroughPhotos"` to photograph the starting street of each installed district. Images are numbered in title-menu order, starting at zero. Copy the image for your location to `Assets/LocationSources/<id>/DistrictTitle.jpg`, then export the pack again. Packs without a photograph use their street map on the title screen.

Version 1.13 adds recessed shop and lobby bays, georeferenced building parts, sourced storefront marks and sidewalk newsstands. Generated areas use the bundled brand library in MapSource/BrandMarks. New York City areas also fetch NYC Parks Properties and PLUTO parcel attributes. Water Street and Hanover Square frontage references are listed in Map sources and materials.txt.

## Survey detail and saved areas

In Create area, select **Survey roofs and street photos** for detailed generation or **Standard** for the faster pass. **Saved areas** opens a library of generated location files. Select a saved area to edit its settings and rerender, or confirm Delete to remove the local copy. Rerender preserves its location ID and installs the replacement after Unity prepares it. Guests need the matching revised file for multiplayer. Included example areas can seed a new editable copy.

Detailed generation queries the USGS point-cloud catalog with the selected bounds. It checks the survey against independent terrain elevations, then fits flat, shed, gable or hip roof sections to returns inside each eligible house. The fitter also looks for secondary ridges rising out of a larger slope. It can recover a cross gable, a lower garage wing and roof valleys when there are enough measurements. A compatible mapped roof shape stays in the building record. Unclassified returns without a separate height record must also cover the footprint in vegetation-free aerial imagery. The geometry, collisions and window rows follow those sections. The building record in Streets.json contains the fitted shapes and their error against the sampled surface. A mapped entrance or the end of a mapped pedestrian approach can locate a door. Without street imagery, finishes, trim and individual window openings are estimates. Registered USDA NAIP photography supplies local roof colors where available.

FEMA and Oak Ridge National Laboratory's USA Structures service supplies additional residential footprints and occupancy matches. More detailed local footprints take precedence. Frederick County address points support street-number searches in Middletown and Frederick, and Maryland dwelling records supply floors where available.

Detailed generation also queries Panoramax and KartaView for positioned street photos. To add Mapillary coverage, set the optional MAPILLARY_ACCESS_TOKEN in your Windows user environment. Survey reads camera positions from the Mapillary Graph API and its coverage tiles. Use a Mapillary client access token. The game rebuilds supported elevations using its material library and stores the reference credits in the area file. The generator checks camera direction, viewing distance and line of sight against building footprints. Coverage and capture dates vary, and parked cars or trees may obscure a view. The remaining walls and window positions use architectural estimates. See Sources/facade-photos.json in each detailed area pack for coverage.

Sources: FEMA/ORNL USA Structures, Frederick County GIS, Maryland Department of Planning, USGS 3DEP, USDA NAIP, Panoramax and individual contributing photographers. Optional Mapillary images use the Mapillary imagery license. Each photo credit accompanies its crop.
https://fcgis.frederickcountymd.gov/server_pub/rest/services/Basemap/BuildingFootprints/MapServer/1
https://usgs-lidar-public.s3.amazonaws.com/MD_Western_2_D21/ept.json
https://imagery.geoplatform.gov/iipp/rest/services/NAIP/NAIP2023_CONUS/ImageServer
https://panoramax.fr/
https://help.mapillary.com/hc/en-us/articles/115001770409-CC-BY-SA-license-for-open-data

In Frederick County, detailed generation also reads surveyed driveways, sidewalks and parking surfaces. Their polygons determine the pavement and interrupt the lawn. A driveway that reaches an exterior wall can suggest a garage opening. Window positions, finishes and garage details remain estimates unless the wall has matched imagery. The result screen and Saved areas show how many buildings have LiDAR roofs and how many fronts have photographs. The included Walnut Pond Court district is ready to drive on both copies of the Windows game.

Frederick County GIS pavement inventory: https://fcgis.frederickcountymd.gov/server_pub/rest/services/Basemap/EdgeOfPavement/MapServer/0


### Street photo surveys

In Create Area, select **Detail · Survey**. **Photos · Local + online** combines the configured imagery services with your own capture. **Photos · Local only** uses your survey folder while the other geographic data services continue to supply the map. The **Photo folder** button opens the folder you can copy images into. Each immediate subfolder can hold a separate capture.

For ordinary JPG or PNG files, open **Building Photos** and link each picture to an address and the face it shows. You can use several pictures at the same address. Include a straight-on photo of each wall you want to reference. For an oblique photo, select the same wall and turn on **Corner view**. After you generate or rerender the area, the gallery shows which pictures contributed. You can edit or unlink each picture independently.

Walk along a public sidewalk taking overlapping photos of the same frontage from several positions. Keep the entrance, porch and eaves visible. Straight-on and oblique views of the same features help estimate depth. Keep people and parked cars out of frame where possible. Use images you have permission to share with the map. A phone JPEG can supply latitude, longitude, true camera heading and 35 mm equivalent focal length through EXIF. For cameras without all four fields, place a cameras.json manifest beside the images.

```json
{"images":[{"file":"frame001.jpg","latitude":39.41,"longitude":-77.41,"heading":85,"hfov":67,"pitch":0,"roll":0,"eyeHeight":1.7,"creator":"Your name","license":"Contributor supplied"}]}
```

Angles are degrees. Heading is clockwise from true north. Pitch is positive upward and eye height is metres above the ground. A spherical panorama uses an hfov of 360. A manifest lists exactly which images enter reconstruction. Unlisted photos can be reserved for comparison.

The generator aligns overlapping views to mapped footprint edges. It checks the position of recurring features using calibrated camera rays and filters foreground vehicles and people. A bundled CMP façade model distinguishes windows, doors, sills and mouldings in rectified survey photographs. A second camera checks each candidate. The builder fits the head shape and sash bars to image edges, uses the best-supported row to align window heads, sills and stacked bays, fills unseen bays from that pattern, and samples wall finishes independently along the frontage. Curtain walls use a separate street-level structure. Where a coarse Microsoft footprint spans several distinct Frederick County building surveys, the builder uses the individual surveyed shells and heights. A calibrated view of the row can supply openings to each shell along its street face. The renderer constructs complete elevations with the existing wall textures, modeled reveals, glazing, sills and trim. Mapped entrances take priority. Missing details use architectural estimates and the mapped shell supplies collision. Each area pack records its camera sources and licenses in Sources/facade-photos.json. The built-in Manhattan references are credited beside the executable.

## Landmark discovery

Create Area looks up landmarks for the selected coordinates during both Standard and Survey builds. It matches named OpenStreetMap features to georeferenced, site-specific FlightGear scenery models, including nearby skyline objects. The generated area contains the rendered geometry and sources for use offline. Source-matched models still require photographic review. Where detailed measured OpenStreetMap building parts are available, the builder can reconstruct the mapped volumes and keep the site on the review list. Unmatched sites stay in the landmark inventory.

The saved .borougharea file is a ZIP archive. Sources/Landmarks.json lists included exteriors, map identities, dimensions when available, placement and source references. Sources/Landmark-discovery.json records source coverage and acquisition problems. Sources/Landmark-photographs.json links nearby matching Commons photographs and records available credits, licenses and reported positions. Viewpoint matching still requires inspection, and the report identifies deferred sites. Streets.json contains the landmark registrations and the remaining candidates. The builder uses cached downloads when available. Existing areas retain their baked geometry until regenerated.
