# Run with the pinned requirements installed in an activated Windows Python 3.12 environment.
$ErrorActionPreference = 'Stop'
$target = Join-Path $PSScriptRoot '../Assets/StreamingAssets/PrivateLobby'
$work = Join-Path ([IO.Path]::GetTempPath()) 'borough-relay-freeze'
New-Item -ItemType Directory -Force $target,$work | Out-Null
python -m PyInstaller --noconfirm --onefile --name BoroughRelay --distpath $target --workpath $work --specpath $work --collect-data certifi --collect-data wormhole --exclude-module autobahn.nvx --exclude-module tkinter --exclude-module IPython --exclude-module twisted.test --exclude-module pytest (Join-Path $PSScriptRoot 'borough_relay.py')
if ($LASTEXITCODE) { throw 'Relay packaging failed' }
python (Join-Path $PSScriptRoot 'licenses.py') $target
if ($LASTEXITCODE) { throw 'Relay notices failed' }

