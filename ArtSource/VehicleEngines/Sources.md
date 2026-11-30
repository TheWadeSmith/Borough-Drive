# Borough Drive vehicle engine sources

The RES2 edition uses licensed Skril Studio recordings for every road vehicle. The current mapping and rebuild steps are in RES2/README.md. The design below documents the original synthetic pass. Its aircraft voices remain active.

All 39 mono PCM WAV loops in `Assets/Resources/VehicleEngines` are original synthesis for Borough Drive. The editable renderer is `render_loops.py` next to this file. Run it with Python 3 and NumPy to regenerate the four-second, 32 kHz loops. There are no sampled recordings, third-party snippets or asset-pack audio in these engines.

The road renderer drives exhaust pressure pulses through pipe and inlet resonances, with independent cylinder strengths, filtered noise and mechanical transients. Each vehicle has its own idle recording, higher-RPM exhaust and loaded induction print. The runtime mixes the three against throttle and calculated RPM, including pitch drops at the game's gear boundaries. The voice descriptions are sound-design choices for fictional vehicles.

| Saved road ID | Vehicle | Intended character |
| --- | --- | --- |
| 0 | Sedan | Even four-cylinder exhaust and subdued midrange intake |
| 1 | Minari | Higher, uneven three-cylinder pulse and a small, bright inlet |
| 2 | LuxSport | Smooth six firing events with a high touring-car intake |
| 3 | Stepvan | Low diesel idle, prominent injector chatter and short, heavy pulls |
| 4 | Van | Unequal-bank six with a hollow cargo-van exhaust resonance |
| 5 | Phantom | Soft eight-cylinder idle and deeply muffled intake |
| 6 | SUV | Five-cylinder beat and a throaty middle register |
| 7 | Roadster | High idle, hard-edged exhaust and bright high-rev induction |
| 8 | PoliceCar | Uneven cross-plane bank pulses and a sharp pursuit intake |

| Aircraft ID | Aircraft | Stems and response |
| --- | --- | --- |
| 0 | BlueJayStriped | Low opposed-four character, broad two-blade prop note |
| 1 | Gyrocopter | High-rev pusher engine and three-blade prop under power, separate slower two-blade overhead rotor rising with forward airflow |
| 2 | Ultralight | Light twin-cylinder buzz and a two-blade prop |
| 3 | Paramotor | High, single-cylinder two-stroke character behind a small prop |
| 4 | Helicopter | Turbine/compressor whine, four-beat main rotor and separate tail rotor. Rotor inertia delays startup and governed rotor speed holds in powered hover |

Tires and panel impact retain the ALPHA procedural source. Horn, siren, ambience and pedestrians retain their existing content. Nearby traffic and remote vehicles reuse the matching player identity's stems. Traffic and remote road load are estimated from speed change. Local roads use the accelerator. Both local and remote aircraft use the flight simulation's power. Fixed-footprint nearby traffic mixing selects up to four cars. All engines route to the existing Vehicles mixer group. The road cockpit low-passes each engine stem separately.

