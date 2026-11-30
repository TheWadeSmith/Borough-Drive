# Borough Drive ALPHA 1.23.0 controller handoff

[Windows ZIP](../Borough%20Drive%20ALPHA%201.23.0%20Windows%20-%20Worker%20data.zip) · [Build receipt](Build%20receipt.json)

SHA-256 `0ec643fda3175fd78fdc7ad52dbe781ece1522f35948cd5c923092443de91c09`. The corrected ZIP retains the 1,605 original entries and adds two worker data files, `face-finish-observations.json` and `world-hardware.json`. All 1,607 entries passed ZIP CRC verification. The release player assembly remains `533a9eca8b555f6c3bb09e730b183f3f618528ba064284c07382a518f7d93da1`.

| Controller journey | Evidence |
|---|---|
| Cold title, named place search, controller text entry, block size, boundary review, generation, saved-area list, load and drive | [Quiet generation log](Create%20Area%20journey.txt) · [Boundary](Boundary.png) · [Driving](NewBlock.png) |
| Driving, exiting, walking, equipment selection, tuning and spawn menu back navigation, atlas and GPS pin | [Solo menu log](Solo%20menus.txt) |
| Accept a food order, leave the vehicle, pick up at a restaurant and deliver at a residential door for $10.48 | [Meal log](Meal%20journey.txt) |
| Accept a rider, perform curb pickup and drop-off for $11.66. Hold D-pad left to switch compact HUD; tap to open dispatch | [Passenger log](Passenger%20journey.txt) |
| Enter 127.0.0.1 on the pad, join LAN, accept a guest job, host switches to Sandbox and resumes, guest cannot change mode, recover after virtual pad reconnect | [Earlier host](Early%20LAN%20host.txt) · [Earlier guest](Early%20LAN%20guest.txt). These two processes preceded the new private-room front screen. |
| Six topics in the existing Controls tab, including the flight owner’s controls; selectable keyboard/mouse and controller columns | [Career settings](Controller%20settings.png) · [Flight settings](Flight%20settings.png) · [On-screen keyboard](Controller%20keyboard.png) |

The final worker check used the unmodified worker directory freshly extracted from this ZIP. A separate QA player opened the regular Create Area screens, then loaded the new saved Frederick block and drove. The check ran on the noninteractive BoroughPadAcceptance desktop with native device events discarded, an isolated QA product profile and master level 0.00. Generated area SHA-256 `ead1ffd2c6297713b736085f16c118f574c5b538a4f44f8877b648db1ec82a8e`. The original candidate failed during generation because a required observation file was absent. A sibling-data scan also found hardware mesh data required when certain props appear.

All journeys used virtual Input System gamepads. The meal and passenger checks used positioning helpers at the door or curb. Accept, board or exit the car, hand off and complete used the ordinary pad actions. The pre-lobby pilot logged a concurrent vehicle-audio exception. The final worker check was silent.

The gameplay and UI method bodies inspected in the later controller player matched the release assembly across 709 methods. The quiet QA player's differences in those classes were confined to its test driver and master-volume override. [Controller comparison](Controller%20IL%20comparison.txt) · [Silent QA comparison](Silent%20QA%20IL%20comparison.txt)

Physical Xbox or PlayStation hardware, physical disconnect or rumble, IME input, day-report pagination at maximum history, every tool action, passenger-seat transfer, private-room Internet service and aircraft handling were outside these focused journeys. The flight and multiplayer owners cover their feature-specific paths. The F8 storefront-sign comparison remains a keyboard diagnostic. Open-folder buttons hand off to Windows Explorer.

Shared controller API and focus are in BoroughPad.cs, PadTextEntry.cs and DriveTitle.Controller.cs. DriveHud.Bindings.cs owns the Controls topics; DriveHud.Flight.cs supplies Flight. The common actions are consumed by the title and area screens, pause menu, dispatch, map and street input handlers. AreaToolsBuild.cs includes the two worker resources in future Windows builds.
