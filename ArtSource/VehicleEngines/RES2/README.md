# Realistic Engine Sounds 2 Lite

The Windows game mixes Skril Studio’s licensed exterior and interior recordings against throttle and RPM. The upper/lower sets each include recorded on-load and off-load loops. The idle and intake layers follow the same camera perspective. Traffic, police and network peers use the corresponding exterior mapping. The standard Vehicles mixer, source distance, Doppler, gear changes, wreck shutdown and driver-exit behavior apply.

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

BlueJayStriped, Gyrocopter, Ultralight, Paramotor and Helicopter retain their existing engine, propeller and rotor layers. The six RES2 automotive packages do not supply an aviation piston engine, pusher, two-stroke paramotor or turboshaft recording with a matching exhaust perspective. The Stepvan is voiced as a gasoline truck because Lite has no diesel family.

To rebuild the bank, run `build_bank.py "<licensed .unitypackage path>"` with Python, NumPy and SoundFile. The script reads `voices.json`, selects both camera perspectives, folds the recordings to mono for 3D positioning and preserves the vendor loop lengths. It writes the game-ready `Assets/StreamingAssets/Audio/RES2.bank`. The original purchase, scripts and demos are excluded. Rows in `voices.json` give model, family, lower and higher band, idle RPM, lower and higher reference RPM, pitch multiplier, body gain and intake gain. The mixer lives in `Assets/Drive/RES2/RecordedRoadEngine.cs`.

