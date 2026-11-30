"""Render Borough Drive's original engine loops. Python 3 + NumPy; no recordings."""
from pathlib import Path
import wave
import numpy as np

ROOT = Path(__file__).resolve().parents[2] / "Assets/Resources/VehicleEngines"
RATE, SECONDS = 32000, 4
N = RATE * SECONDS
T = np.arange(N) / RATE
TAU = 2 * np.pi
F = np.fft.rfftfreq(N, 1 / RATE)

# Firing gaps span one 720-degree crank cycle. Strengths model the exhaust bank
# heard by the microphone. Pipe and intake resonances are specified in Hz.
# name, idle RPM, reference RPM, firing gaps, strengths, pipe, intake, edge, clatter
ROADS = [
    ("Sedan", 780, 2160, [1]*4, [1,.88,.93,.84], 210, 720, .48,.12),
    ("Minari", 930, 2520, [1]*3, [1,.79,.94], 340, 1190, .68,.20),
    ("LuxSport", 810, 2700, [1]*6, [1,.64,.85,.96,.70,.88], 360, 1540, .65,.13),
    ("Stepvan", 600, 1680, [1]*6, [1,.85,.91,.70,.98,.75], 140, 485, .85,.85),
    ("Van", 720, 2100, [1]*6, [1,.48,.88,.52,.95,.55], 235, 550, .42,.33),
    ("Phantom", 660, 2040, [1]*8, [1,.53,.68,.92,.59,.90,.55,.75], 118, 375, .24,.06),
    ("SUV", 750, 2220, [1]*5, [1,.72,.90,.68,.85], 190, 875, .54,.30),
    ("Roadster", 990, 3000, [1]*4, [1,.67,.94,.75], 430, 1860, .92,.24),
    ("PoliceCar", 720, 2280, [1,2,1,4], [.96,.84,1,.92], 178, 1020, .82,.28),
]

def band(x, center, width):
    h = np.exp(-.5 * ((F-center)/width)**2)
    return np.fft.irfft(np.fft.rfft(x)*h, n=N)

def unit(x):
    return (x-x.mean()) / max(x.std(), .00001)

def noise(rng, center, width):
    return unit(band(rng.normal(size=N), center, width))

def exhaust(rng, rpm, gaps, gains, pipe, inlet, edge, clatter, layer):
    # Integer cycle count and circular filtering preserve phase at the seam.
    cycles = round(rpm * SECONDS / 120)
    pos = (cycles*T/SECONDS + (.012 if layer == "idle" else .004)
           * np.sin(TAU*T*.75) + .003*np.sin(TAU*T*2.25)) % 1
    firing = np.cumsum([0]+gaps[:-1]) / sum(gaps)
    pipe_wave = np.zeros(N)
    tick = np.zeros(N)
    for k, offset in enumerate(firing):
        sec = ((pos-offset) % 1) * SECONDS/cycles
        rate = 520 + 1200*edge
        pulse = (1-np.exp(-sec*rate*5))*np.exp(-sec*rate)
        pipe_wave += gains[k]*pulse*(1+.09*np.sin(TAU*(T*2.25+k*.37)))
        tick += np.exp(-sec*(rate*1.8))*gains[k]
    body = unit(band(pipe_wave, pipe*.62, pipe*.61))
    resonance = unit(band(pipe_wave, pipe, pipe*.24))
    induction = unit(band(pipe_wave, inlet, inlet*.19))
    mechanical = unit(tick * noise(rng,1350+1100*edge,670))
    breath = noise(rng,inlet,inlet*.46)*(.32+.68*np.minimum(1,pipe_wave*1.7))
    if layer == "load":
        return .40*body+.60*resonance+.75*induction+.45*breath+(.11+clatter*.35)*mechanical
    return .81*body+(.32+edge*.29)*resonance+edge*.14*induction+clatter*.55*mechanical+.08*breath

def blades(rng, hz, count, color, slap, imbalance):
    rotation=TAU*hz*T + .011*np.sin(TAU*1.25*T)
    blade=np.zeros(N)
    gate=np.zeros(N)
    for blade_id in range(count):
        angle=rotation+TAU*blade_id/count
        # Asymmetric pressure transient followed by a short negative wake.
        pulse=np.exp((np.cos(angle)-1)*slap)
        wake=np.exp((np.cos(angle-.22)-1)*slap*.55)
        strength=1-imbalance*(blade_id%2)
        blade+=strength*(pulse-.68*wake)
        gate+=strength*pulse
    return .68*unit(band(blade,color,color*.88))+.42*unit(band(blade,110,96))+.40*unit(gate*noise(rng,color*3,color*1.7))

def write(name, layer, x):
    folder=ROOT/name
    folder.mkdir(exist_ok=True, parents=True)
    # Fixed level per stem, leaving the mix gain to the runtime emitter.
    x=np.tanh(unit(x)*.36)
    # Start near a quiet zero crossing so starting or repeating a print is clean.
    candidates = np.arange(1, round(.04*RATE))
    cost = abs(x[candidates]) + 3*abs(x[candidates]-x[candidates-1])
    x = np.roll(x, -candidates[np.argmin(cost)])
    with wave.open(str(folder/(layer+".wav")), "wb") as out:
        out.setparams((1,2,RATE,N,"NONE",""))
        out.writeframes(np.round(x*30000).astype("<i2").tobytes())

def main():
    rng=np.random.default_rng(535184)
    for name,idle,ref,gaps,gains,pipe,inlet,edge,clatter in ROADS:
        for layer in ("idle","cruise","load"):
            write(name,layer,exhaust(rng,idle if layer=="idle" else ref,gaps,gains,pipe,inlet,edge,clatter,layer))
    # Two independent rotors on the gyro: a pusher driven by the motor and a
    # freely spinning overhead rotor. The helicopter is turbine driven.
    for name,rpm,cyl,pipe,inlet,prop_hz,count in [
        ("BlueJayStriped",2400,4,245,720,40,2),("Gyrocopter",4200,4,430,1180,35,3),
        ("Ultralight",4800,2,560,1510,40,2),("Paramotor",6720,1,760,2070,36,2)]:
        write(name,"engine",exhaust(rng,rpm,[1]*cyl,[1,.71,.84,.79][:cyl],pipe,inlet,.74,.25,"load"))
        write(name,"prop",blades(rng,prop_hz,count,190 if cyl==4 else 320,14,.13))
    write("Gyrocopter","rotor",blades(rng,6.75,2,91,35,.21))
    write("Helicopter","rotor",blades(rng,6.25,4,125,58,.29))
    whine=.78*np.sin(TAU*935*T+.18*np.sin(TAU*26*T))+.31*np.sin(TAU*1870*T)+.21*np.sin(TAU*275*T)
    write("Helicopter","engine",.48*whine+.60*noise(rng,445,285)+.32*noise(rng,1700,750))
    write("Helicopter","tail",blades(rng,28,2,390,27,.08))

if __name__ == "__main__":
    main()

