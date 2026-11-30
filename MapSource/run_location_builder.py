"""Bootstrap map-authoring packages in the Unity project's Library folder."""
import os
from pathlib import Path
import subprocess
import sys

root=Path(__file__).resolve().parents[1]
local=root/"Library"/"LocationPython"
env=dict(os.environ,PYTHONPATH=str(local)+os.pathsep+os.environ.get("PYTHONPATH",""),PYTHONUTF8="1")
modules="import numpy, mapbox_earcut, PIL, shapely, laspy, lazrs; from shapely import make_valid; assert hasattr(shapely,'intersection')"
if subprocess.run([sys.executable,"-c",modules],env=env,stdout=subprocess.DEVNULL,stderr=subprocess.DEVNULL).returncode:
    subprocess.run([sys.executable,"-m","pip","install","--target",str(local),"numpy>=1.26","shapely>=2.1,<3","mapbox-earcut>=1.0","Pillow>=10","laspy>=2.6,<3","lazrs>=0.7,<1"],check=True)
subprocess.run([sys.executable,"-u",str(root/"MapSource/create_location.py"),sys.argv[1]],check=True,env=env)

