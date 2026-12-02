# Create Area regional catalog

Revision 1 covers seven materials and 14 site objects already installed with AreaBuilder. Compatible Mid-Atlantic and eastern regional walls can use the common-bond brick or painted bevel-siding roles. The regional dwelling rules still own explicit finish choices. Observed faÃ§ades and documented paint take precedence. Fixture rules decide where objects belong and use the same catalog part for clearance and geometry.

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
