# Borough Drive ALPHA 1.23.0 — RES2 Engines

The ZIP is based directly on the Five Character Invites Windows release. Its SHA-256 is `eace9b1287f6352998f8356e3e6b6014d1e635c2f851fc62db5901130ff0c879`. The source ZIP hash was `0199a729f60e9ba5c8748525a4364e21acc510b45c7cc9375a608994af06a374`.

| Vehicle | RES2 family | Lower → higher RPM recordings |
| --- | --- | --- |
| Sedan | i4 German 1 | low → med |
| Minari | i4 German 1 | low_med → high, with a higher idle and more intake |
| LuxSport | V8 Italian 3 | low_med → med_high |
| Stepvan | V8 American Classic 1 | idle_low → low_med, low-rev gasoline V8 |
| Van | i6 German Free | low → med |
| Phantom | i6 German | idle_low → med, muted intake |
| SUV | V8 American Classic 1 | low → med |
| Roadster | Rotary x8 Free | low_med → very_high |
| Police cruiser | V8 American Classic 1 | low_med → high, stronger induction |

All nine road identities now use RES2 exterior and cabin recordings, with paired on/off-load loops in two RPM ranges, idle and intake. The bank contains 92 distinct recordings. Each vehicle has its own RPM and mix calibration. Traffic and peers use the same model ID as the player car, with load estimated from motion. The dedicated cruiser uses its own ID. The prior road loops remain dormant in the base Unity data. The renderer plays only RES2 road clips.

BlueJayStriped, Gyrocopter, Ultralight, Paramotor and Helicopter retain their original engine and propeller or rotor cues. RES2 Lite supplies six automotive families. None is a close acoustic match for these aviation engines. The Stepvan uses a low-rev gasoline V8 because the pack has no diesel recording.

The verification compared every archive member. All 1,605 common unmodified members matched by SHA-256, including invite relay, worker data, menu assets and flight assets. Inside the existing gameplay assembly, only VehicleEngineVoice.Road and VehicleEngineVoice.Stop changed among 5,115 method bodies. The new audio runtime and bank are packaged with credits. No vendor archive, demo or private capture hook ships.

“Stepvan and Roadster.wav” is one 48 kHz stereo gameplay comparison. The Stepvan plays first and the Roadster starts at 6.82 s. Each take has 1.6 s of idle, 3.5 s of acceleration and 1.2 s of coasting. Acceleration, live clip names and PCM levels are recorded in the accompanying receipts. The check ran once on a private Windows desktop with private preferences. It captured the listener before clearing the device output. Cabin and other fleet mappings were checked from the bank and shared runtime path. The two captured models were the only listening run.

