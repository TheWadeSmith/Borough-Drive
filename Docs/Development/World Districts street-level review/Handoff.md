# Borough Drive · Buildings before signs

Open the [matched comparisons](index.html) for the reference photograph, earlier player, final gray geometry and final materials. The before and after game frames use the same camera. Photographs have their own dates and viewpoints. The [unlabeled exercise](Recognition.html) is available for an independent review.

| Building | What identifies it in the final player | What still differs from the reference |
| --- | --- | --- |
| [120 Montague Street](index.html#shopfront) | A left-hand entrance and two divided displays share a pale frame under one burgundy canopy. The separate nameboard clears the fabric and valance. This is the strongest storefront match. | The photograph dates to 2010. A 2024 redesign makes the present colour uncertain. The glazing reveals much less merchandise. |
| [161 Henry Street](index.html#henry) | Pale masonry wraps the exposed red-brick corner onto both street faces. The lighter base breaks up the formerly continuous brick. | The photograph has much stronger bands near the roof and a more distinct crown. |
| [31 Pierrepont Street](index.html#pierrepont) | The two-story metal bay projects over the door. The oblique approach shows its underside, angled side windows and inset front sash. | The brackets, metal panels and crown have too little relief. |
| [133–135 Montague Street](index.html#bank) | Pale stone fills the bays that previously read as brick. The right-hand entrance has its own surround. | The openings need deeper reveals. The balustrade is modeled but reads as a solid parapet across the street. |
| [313 Decatur and 167 Bainbridge](index.html#transfer) | The local inventory identifies limestone. The row-house kit now uses that material on the actual pierced wall and window reveals. Both middle-of-the-block buildings changed on regeneration while the adjoining brick stayed brick. | The inventory establishes material and age. Colour, course size and weathering are estimates. These two comparison rows use inventory evidence rather than matched street photographs. |
| [275 Decatur Street](index.html#weakest) | The row can be located by its massing. It is the weakest ordinary-house comparison. | The reference shows broad arches and three distinct elevations. The generated row repeats a narrower sash. The available record gives brick and secondary stone without placing the stone around each opening. |

On [Pagoda Street](index.html#pagoda), the 2025 reference covers 62, 64 and 66. The two cream frontages have pale wall fields and white shutter leaves. The green neighbor retains its own finish. Displays and patterned paving remain sparse. [511–513 Poplar](index.html#blank) is the blank-wall control.

## Clearance at the storefront

The shared placement rule reserves the fabric, valance and projection against the sign and its lettering. The final audit found **354 nearby sign/awning pairs and zero unresolved intersections**, including 16 on Montague and 18 on the fresh Court Street block. One intentional printed-on-fabric sign remained. The two signed approaches cover 135 consecutive frames. The names stayed legible with no visible clipping or flicker in those passes. [Signs-on views](index.html#signs) · [Motion clips and frame sheets](index.html#motion)

The opening audit found **154,223 registered windows and zero conflicts at 25 mm clearance** across 14 traced generations. It checks registered doors, surrounds, piers and other features on the same wall. Unregistered objects and intersections spanning different wall IDs fall outside this count. Full-detail Sissu had no opening trace. [Clearance records](index.html#clearance)

## What ships

- **Authored for World Districts.** The editable street and transit hardware library and original station-tile and stair-aggregate texture sets are included in the art ZIP. Both sets cover 1.92 m and include colour, normal and surface maps.
- **Reused.** The forecourt Blender kit, vehicle meshes, masonry and trim sheets, joinery, glazing, enamel and fabric come from earlier releases.
- **Changed procedurally in the frontage revision.** The generator builds the projecting bay with recessed sash, divided shopfronts, sign supports and face-specific material regions. Scoped paint and cloth colours reuse the existing materials. The final wall and walk fixes required no additional Blender file.
- **Runtime exports.** Inside the player ZIP, `Borough Drive/AreaBuilder/MapSource/` contains `world-hardware.json`, `forecourt-parts.json` and `StreetFinishes/`. The game uses the bundled generator and mesh exports. Older areas contain baked geometry. Generate the location under a new save to see the revision.

## Build and evidence

- Tested archive in the City Sim workspace — `Borough Drive - World Districts Street Frontages and Walks Windows.zip`. SHA-256 `ebc2b043727e0a5ca4053e0129e370cebc72f7f1d27f6e83a651ac201264970a`. All 1,608 extracted files passed CRC verification.
- Tested executable — `C:\Users\Wade\Documents\Borough Drive World QA\Walks player\Borough Drive\Borough Drive.exe`.
- Published gallery — `C:\Users\Wade\OneDrive\Documents\ChatGPT\City Sim\World Districts street-level review\index.html`. [Verification data](Verification.json) includes the saved-area paths. The QA root contains the original runs and failures.
- [Editable art](../Borough%20Drive%20-%20World%20Districts%20editable%20art.zip) · [Shared-source hashes and differences](Records/Shared%20source.json) · [Earlier worldwide gallery](../World%20districts%20review/index.html)

The tested archive descends from the World Districts release. The shared generator is in `C:\Users\Wade\Documents\Codex\2026-11-28\mak\work\BoroughDrive\MapSource`. The recorded differences in overlapping generator code are two progress-message punctuation changes and one comment. The archive has its own frozen Unity player. Concurrent career and gameplay work has separate release evidence.

## Preserved worldwide results

Fifteen areas were generated through the packaged Create Area screen. Fourteen used automated entry in the coordinate form with Quick Build. Full-detail Sissu used place-name search. Fixed cameras, routes and peer checks reopened published saves using test hooks. Route probes placed the car near each start. Reference photographs were matched manually to selected frontages. The generator can reuse the rules worldwide, but this collection of matched photographs covers few frontages. No blinded human matching score was collected.

- **Parking and fuel.** The Cambridge lot completed 31 drive/walk checkpoints. Wawa completed 23 and Sunoco 16. Wawa's long canopy, parking apron and store setback made the strongest whole-site match. Pump counts are inferred. The compact Sunoco still has a doubled roof silhouette.
- **Transit.** Two final Tokyo A4 runs descended 2.19 m with 3.08 m minimum headroom. B4 and Singapore Exit E also traversed. Fresh Taipei Exit 2 descended 2.18 m with 4.92 m headroom. Its generic brick shell and missing bilingual fascia make it the weakest wayfinding match. Stairs, lifts, and escalators have separate operator records. The Taipei test exercised the stairs.
- **Sparse data and peers.** The historic Sissu road test drove 0.90 m. With slope-aware spawn selection the final check drove 6.10 m on a road with no traffic circuits. A separate full-detail village load failed with two walk anchors. Sampling inside the same walk triangles produced 64 anchors, 63 usable, and a 5.06 m drive. In Chinatown, all 36 parked-collider poses matched between two connected, settled peers and on reload.
- **Performance.** The Cambridge cold/cached generation measured 114.97/62.23 s for Parking and Forecourts, 136.89/119.34 s for World Districts, and 97.63/53.48 s for this player. Four matched warm-cache repeats did not reproduce the 119.34 s result. Its cause remains uncertain. On the same four-checkpoint driving route, baseline and final median/p95 frame times were 2.56/11.51 ms and 1.56/2.21 ms. Final cached peak player working set was 1,464,086,528 bytes and the save was 22,127,474 bytes. These are shared-workstation samples. [Run details and walking measurements](index.html#timing)

Latitude input is limited to ±80°. Lift use, an elevated-station reconstruction, an occupied scooter bay, the point-only Kanda fuel approach and operation on a separate Windows installation without Blender remain unverified. Blender was installed on the test workstation. The historical full-detail Tokyo place search used the preceding Street Frontages package. The final Tokyo test used the coordinate form.
