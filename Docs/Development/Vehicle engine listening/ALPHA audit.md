# Engine audio before the vehicle pass

The inspected Windows distribution was `Borough Drive ALPHA 1.22.3/Borough Drive`. Its managed assembly contains DriveAudio's motor, tires, hit and bump fields and the string “Four cylinder at 1440 rpm”. DriveAudio created a single one-second harmonic motor loop, set the source to 2D and changed pitch and gain with generic speed, gear and load. All eight road bodies used this component. The tire scrub and impact were independent sounds. There was no engine identity in the component.

CityAircraft, StreetTraffic and RemoteCoupe had no engine source. The four runtime fleet aircraft prefabs contained no AudioSource components. DriverCareer played dispatch speech and a separate siren cue. It did not attach an engine to the police cruiser. DistrictAmbience supplied the street bed and other environmental layers. Vendor folders contained engine demonstrations and plane audio assets, but the fleet did not instantiate their audio components. The powered helicopter is a fifth identity added after this ALPHA baseline.

