# Create Area regional catalog

Revision 1 covers seven materials and 14 site objects already installed with AreaBuilder. Compatible Mid-Atlantic and eastern regional walls can use the common-bond brick or painted bevel-siding roles. The regional dwelling rules still own explicit finish choices. Observed frontages and documented paint take precedence. Fixture rules decide where objects belong and use the same catalog part for clearance and geometry.

Create Area makes one verified catalog selection before checking for a matching saved area. Its reuse key includes the selected manifest revision and SHA-256 and the installed worker fingerprint. The bake reads that exact selection from its private job folder. Generated `Streets.json` records the selected revision, digest and used assets separately from observed or inferred site evidence. A new selection takes effect on a newly generated area. Existing saved areas retain their baked geometry.

## Use a reviewed update

The bundled catalog works offline without setup. A v1 update can change a compatible binding among installed assets. Revisions above the bundled revision are eligible when their asset registry, source hashes and provenance match. A local update uses an absolute manifest path and its independently approved lowercase SHA-256.

```powershell
$env:BOROUGH_REGIONAL_CATALOG = 'L:/Catalogs/regional-assets.v1.json'
$env:BOROUGH_REGIONAL_CATALOG_SHA256 = '<approved lowercase SHA-256>'
```

Launch the game from that environment. On Windows, user-level settings with the same names also work when process values are absent. For a reviewed static HTTPS manifest, set the first value to its URL and prefetch once using the installed AreaBuilder worker.

```powershell
$builder = '<extracted game>/AreaBuilder'
& "$builder/Runtime/python.exe" "$builder/MapSource/regional_catalog.py" refresh $env:BOROUGH_REGIONAL_CATALOG $env:BOROUGH_REGIONAL_CATALOG_SHA256
```

Use the same AreaDownloads folder as the game. For a custom cache parent chosen in the game, set `BOROUGH_AREA_CACHE` for refresh to the full folder shown in Area Cache settings. Refresh uses a bounded HTTPS request and refuses redirects. Use the final reviewed URL. The worker verifies the downloaded bytes before storing them in the existing bounded cache. Create Area reads cached bytes in **Reuse downloads and saved match** mode and checks the checksum again. **Fresh sources** disables this cache and still accepts an explicitly pinned local file. Without a usable update, the verified bundle supplies the selection. A bundle with a missing or mismatched integrity receipt fails with an AreaBuilder repair message. Older installations with neither the manifest nor its receipt use legacy bindings. No endpoint is configured by default.

## Contribute an asset

Verify asset provenance, redistribution rights, dimensions and generator suitability. Use a supported engine material or fixture ID. Keep the asset rights record separate from evidence about its location or appearance. Add the approved source to `Tools/RegionalCatalog/seal_catalog.py`, update worker bindings for any genuinely new recipe, and review the receipt diff before resealing.

```powershell
py -3 -B Tools/RegionalCatalog/seal_catalog.py
py -3 -B MapSource/regional_catalog.py verify
```

Release packaging copies the worker module, manifest and its SHA-256 receipt into AreaBuilder and includes all three in `GeneratorFingerprint.txt`. Check the installed worker's `verify` result after packaging. New payloads require a worker release. The read-only manifest carries IDs and receipts. It does not distribute vendor files or download recipes.

`Tools/RegionalCatalog/sketchfab_review.py` is a development-only curation tool. Its `gaps` command lists measured granite entry trim, painted bevel siding and a weathered limewash reference. `inspect <uid>` reads a public model's metadata. `download-reviewed <uid> --review <json> --quarantine <local-folder>` additionally needs a user OAuth access token in the local `SKETCHFAB_OAUTH_TOKEN` environment variable. The review JSON needs the exact `uid`, `author`, `license`, a documented `gap`, `originalRightsReviewed: true` and review `notes`. Downloads enter bounded local quarantine with a checksum and attribution. They require a separate rights, conversion and fit review before admission. Keep the token out of source, saves and artifacts. An optional host or a registered OAuth app can be chosen separately. [Sketchfab authentication and attribution guidance](https://sketchfab.com/developers/download-api/guidelines)

## Reviewed covered wooden bench

Revision 2 adds `prop.polyhaven.painted-wooden-bench`, Kirill Sannikov's CC0 **Painted Wooden Bench**. The mesh lives at `MapSource/RegionalKits/ReviewedProps/meshes.json`. The existing RegionalKits copy loop includes it in AreaBuilder and the generator fingerprint. It is eligible only for compatible unnamed mapped wooden benches in parks with cover evidence. When cover is inferred, the entire placed footprint must stay inside the mapped roof and park after clearance. Bench placements that fail this check retry the ordinary model. Explicit uncovered, backless, or higher-capacity seats keep the ordinary recipe. The placement receipt marks the model shape as inferred and credits the original.

The adaptation uses metre-space indexed source geometry with the game's existing painted-wood finish. It keeps 630 triangles and caps the reviewed model at eight accepted instances per district. Collision and clearance use the existing street-furniture geometry path. The navigation footprint is derived from the model bounds. [Original model](https://polyhaven.com/a/painted_wooden_bench) · [License](https://creativecommons.org/publicdomain/zero/1.0/)

To reproduce the admission, obtain only the official 1k glTF descriptor and the geometry buffer listed in the publisher's file metadata, then run:

~~~powershell
py -3 -B Tools/RegionalCatalog/normalize_bench.py '<reviewed upstream folder>' MapSource/RegionalKits/ReviewedProps/meshes.json
py -3 -B Tools/RegionalCatalog/seal_catalog.py
py -3 -B MapSource/regional_catalog.py verify
~~~

The normalizer checks both reviewed upstream SHA-256 hashes. Source textures and original archives are unnecessary in this repository. Use the staged compact QA fixture for a positive placement when the real area's tags do not qualify. [Official file metadata](https://api.polyhaven.com/files/painted_wooden_bench)

## Reviewed frontage, trees and props

Revision 3 supports a plain masonry storefront rail across eligible Mid-Atlantic restaurants, cafés and fast-food shops. The generator takes the tenant from its existing per-building storefront lookup, verifies the mapped POI lies inside the same footprint, and checks the oriented edge and one entrance. The plain rail requires the primary frontage of a brick shop-house with at least two floors and a 5.8 m wall. The generator recognizes its brick corner shop-house family even when the elevation plan uses the broader shop classification. Exact reviewed OSM sites still take priority and can use the entrance reserved by a single emitted shop unit when a mapped entrance is absent. If an exact site no longer fits, the established shop treatment remains. Observed façades, measured trim, protected signs, mapped awnings, arcades and insufficient clearance keep their existing paths. The rail fits above the existing sign and portal and below the upper window band. The 0.04 m rail seats 1 mm into the backing of the facade that emits it. The outer face is 0.519 m from the ordinary storefront wall or 0.259 m from the surveyed storefront wall. Both require an additional 0.12 m of traffic clearance. Selection and inferred appearance are recorded separately.

The mapped tree example adds near branch geometry for eligible Acer trees. Existing tree clearance, trunk collision, central support, and near and far canopy rendering remain authoritative. Branch detail stays above 2.65 m and inside the existing crown. Up to 24 mapped trees per district can use reviewed branches. Existing reviewed covered benches retain their eight-placement limit. Arbitrary full-building swaps, full-tree scans and new collision roles require separate integration.

To review new geometry, use original or redistribution-cleared content with an exact source and license, author, adaptation note, source SHA-256 roster and stable snake-case part ID. Export one static Y-up glTF 2.0 mesh node in metres with transforms baked, one local BIN and triangle indices. Review the front direction, metric width/depth/height, intended palette and safe clearance. The converter ignores ordinary glTF material and texture descriptors and substitutes the runtime palette. It rejects geometry-affecting extensions and morph targets. [Sample review config](../../Tools/RegionalCatalog/review-example.json)

~~~powershell
py -3 -B Tools/RegionalCatalog/normalize_reviewed_gltf.py '<reviewed glTF file>' Tools/RegionalCatalog/review-example.json '<scratch normalized JSON>'
~~~

For a shop fascia, provide either a `site` object with exact `osmWay`, `tenantNode`, `tenantName` and both `edge` endpoints in longitude/latitude, or `profile: "mid-atlantic-masonry-shop"`. For tree branches set `speciesGenus` to the reviewed lowercase genus. Existing normalized assets can use the same RegionalKits triangle format with five numbers per vertex. Fascia triangles use the glTF front convention with outward faces along positive depth before the wall transform. Limits are 96 triangles per fascia, 64 per tree detail and 640 per covered bench. The decoration kit can contain up to 16 parts and 96 KiB. Review the normalized asset and provenance before adding it to `ReviewedDecorations/meshes.json` or the corresponding installed prop slot. Converter output is a review candidate. For covered benches, the worker validates the registered slot and ID and the supported metric dimension range during sealing. Reseal and run the worker verifier. Keep original archives, textures and credentials outside the player.

## Reviewed commercial modules

Revision 4 adds source geometry for the A-1 Choice window bank, the Fire & Oak cornice, an inferred detached restaurant hip roof, and a three-island fuel canopy. The worker reads material-tagged triangles from `RegionalKits/ReviewedCommercial/meshes.json`. It records the licensed model only when its geometry is emitted. Keep source GLBs and upstream textures outside the shipped worker.

The A-1 window bank and Fire & Oak cornice fit existing apertures or bands. Those site profiles continue to own walls, doors, signage and traffic checks. The detached restaurant roof requires a mapped ground-level food tenant, an explicitly single-storey hipped roof, a compatible near-square footprint, a supported roof finish and no overriding roof record. The ordinary building emitter still owns the structure and entries. For the three-island donor, check the approved forecourt footprint and each modeled support against the site islands and access before use.

Author and change attribution, source file SHA-256, allowed role and geometry limits travel with each installed module. For a new part, verify the exact provider model, distribution and commercial derivatives license before extraction. Record the source bytes, isolate the smallest meaningful assembly, preserve its winding and bake transforms. Use local metric textures and material tags. Release packaging installs the sealed kit; adding a contributor gap is an acquisition aid. Preview silhouettes, door access, outward faces and material scale before running the normal area emitter.
