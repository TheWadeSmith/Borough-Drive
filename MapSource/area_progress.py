"""Line events consumed by Create Area; keep messages readable in command-line builds."""
_core_share = 1.0

def core_share(fraction):
    global _core_share
    _core_share = fraction

def stage(percent, message):
    percent = int(percent * _core_share)
    print(f"BD_STAGE\t{percent}\t{message}", flush=True)

def detail(message):
    print(f"BD_DETAIL\t{message}", flush=True)


def activity(message):
    print(f"BD_ACTIVITY\t{message}", flush=True)
