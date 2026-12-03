# Borough Drive town library

Open **Borough Drive town library.blend** in Blender 5.3 or later. To drag assets into another project, add the folder containing that file and **blender_assets.cats.txt** under Preferences → File Paths → Asset Libraries. Open the Asset Browser and choose the Borough Drive catalog. Each object or collection has a geometry thumbnail, metre-scale pivot, editable meshes and source details. The **Asset library** scene lays out all specimens in rows.

The separate **Frederick street studies.blend** contains three scenes showing the selected West South Street houses, South Bentz corner and South Market lot. In each scene, Numpad 0 opens its camera. The source district supplies the triangles, signage, finish textures, colors and UVs. The Blender studies use Cycles lighting, painted-glazing shader approximations, foliage cards fitted to the saved crowns and original car silhouettes at the saved parking positions and headings. The native game supplies its own renderer, vehicles, colliders and navigation.

## Rebuild

Pass the saved `.borougharea`, the current repository and an output directory to Blender. Repeat `--fixture` once for each current production family specimen file. Supply the worker-emitted finish ZIP when the district predates some of the new materials. The output contains the editable `.blend`, the matching Asset Browser catalog, source hashes and artist credits. A sibling **Frederick street studies** folder holds the three-scene .blend and the three PNG previews when `--render` is supplied. `--assets-only` and `--studies-only` allow independent artist and city-preview refreshes.

```powershell
& $blender -b --factory-startup --python-exit-code 1 --python Tools/TownLibrary/build_library.py -- --area $savedArea --repo $repo --out $output --fixture $specimen --finishes $finishZip --render
```

The default render device is CPU. Add `--device OPTIX`, `CUDA`, `HIP` or `METAL` to use an available GPU. The scene cameras use vertical fields of view and their positions are measured against the saved terrain. Each study keeps full faces intersecting a 154 m context square.

For a renderer-matched tree study, add `--foliage path/to/scene-crowns.json.gz`. The document identifies the saved area by SHA-256 and gives the three study rectangles in game X/Z. Its `items` each carry a BD01 tile name, zero-based crown number and renderer-emitted `part`. Export from the complete tile so the production crown-density budget sees the full neighbourhood. Each part carries native positions, indices, normals, UVs, RGBA and a relative `textureFile`. Keep the corresponding atlas beside the fixture at that path. The importer checks coverage of all intersecting seeds, swaps coordinate axes, uses the packed atlas and writes each scene’s crown count and buffer digest into its receipt.

Foliage assemblies in the artist catalog use the same cutout material and source normals. Their Asset Browser thumbnails are rendered through the actual alpha atlas. Choose Material Preview or Rendered viewport shading to see the cutout edges while editing.

## Edit and return one assembly

Worker specimens carry a base anchor and a source-layer name. Import swaps the game Y and Z axes and reverses winding. Each mesh retains per-vertex color and shader mode, and its UV layer stores the original worker UV. Named finish materials apply a 1.92 m texture repeat, with packed color, normal and metallic/smoothness images where the worker supplies them.

Edit a source collection in the .blend, then export its evaluated faces back into the fixture interchange. The JSON includes metric positions, surface names, UVs, byte colors, shader modes and the original pivot.

```powershell
& $blender -b $library --python-exit-code 1 --python Tools/TownLibrary/export_specimen.py -- --collection $collectionName --out $editedFixture
& $blender -b $library --python-exit-code 1 --python Tools/TownLibrary/check_library.py -- --fixture $originalFixture --out $verification
```

The second command verifies the original generated library, packed textures and thumbnails. It compares an exported specimen triangle by triangle with its source. The normal MapSource emitter determines placement evidence, clearance and collision. Source credits and modification details are embedded in asset metadata, the **Sources and interpretation** text block and **Library inventory.json**.
