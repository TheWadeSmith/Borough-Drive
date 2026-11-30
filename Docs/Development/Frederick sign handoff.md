# Downtown Frederick street-name signs

52 of the 54 withheld signs can return. Three stayed at their original mounts. Another 49 moved 0.4–3.2 m along pavement on the same corner. The 21 previously accepted signs stayed, giving 73 of 75 signs. Both street names kept their original bearing.

The [three captured corners](Three%20recovered%20signs.jpg) are Market Space Alley / North Market Street, East Church Street / North East Street, and Commerce Street / South Carroll Street. Each had sufficient blade height above the pedestrian space. Across all recovered signs the lowest blade cleared 2.84 m, and each mount had a clear walking strip 1.25 m wide. The independent geometry check found zero retained mast intersections with traffic or crossings and zero blade intersections with traffic. New generations store vehicle and pedestrian masks separately. Older saves with a combined mask receive conservative overhead checks.

Two signs remain withheld. The candidate at Klinehart Alley / North Court Street clipped the rounded end of the crossing. The search at Delphey’s Alley / North Bentz Street found no placement meeting all clearance checks.

One muted private-desktop run loaded built-in Frederick, checked placement against scene colliders and captured the three signs. It proposed 53 recoveries. An independent check of those placements found one physical mast inside a rounded crossing end. The final packaged DLL applies an analytic crossing-end test after placement. That exact compiled method was replayed against all 75 recorded mounts and the original mesh radii. A separate polygon check verified the resulting 73 signs against Frederick’s roads, crossing corridors, sidewalks, sign dimensions and street bearings. The final veto was verified offline. The packaged mask writer also round-tripped Frederick road and crossing geometry offline. The existing district supplied the test geometry.

[Windows ZIP](Borough%20Drive%20ALPHA%201.23.0%20-%20Street%20Sign%20Clearance%20Windows.zip) · [Per-sign results](Final%20sign%20clearance.json) · [Package hashes](Package%20verification.json)

SHA-256 `5aec9e1c353ee7b599395535cf2aa8f946d0bcc76b6969bd9e255d1ec33055dd`. The parent is the accepted Patrol Response and Street Clearance ZIP. Its 5,209 gameplay method bodies match. The integration exposes the fixture mount setter so a relocated breakaway pole resets to its new base. Protocol 32, gameplay assets and normal audio settings carry forward.

