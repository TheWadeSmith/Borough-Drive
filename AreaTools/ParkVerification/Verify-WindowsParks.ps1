param(
    [string]$Player,
    [string]$Output = (Join-Path $env:TEMP ('Borough Park Walks ' + [guid]::NewGuid().ToString('N'))),
    [ValidateSet('Washington Square','Lumsden','Queen Square','Bath park benches','Patterson Park')]
    [string[]]$Parks = @('Washington Square','Lumsden','Queen Square','Patterson Park')
)
$ErrorActionPreference = 'Stop'
if (!$Player) {
    $Player = Join-Path $PSScriptRoot '../Borough Drive.exe'
    if (!(Test-Path -LiteralPath $Player)) { $Player = Join-Path $PSScriptRoot '../Borough Drive - Create Area Windows/Borough Drive/Borough Drive.exe' }
}
$Player = (Resolve-Path -LiteralPath $Player).Path
$routes = Join-Path $PSScriptRoot 'Routes'
if (!(Test-Path -LiteralPath $routes)) { $routes = Join-Path $PSScriptRoot 'Windows' }
foreach ($town in $Parks) {
    $fixture = Join-Path $routes $town
    $run = Join-Path $Output $town
    if (Test-Path -LiteralPath $run) { throw "Choose a new output folder. An earlier $town run exists in $Output." }
    $run = (New-Item -Path $run -ItemType Directory -Force).FullName
    foreach ($name in @('request.json','park-walk.json','views.json','observe-seats.txt')) {
        $source = Join-Path $fixture $name
        if (Test-Path -LiteralPath $source) { Copy-Item -LiteralPath $source -Destination $run }
    }
    $arguments = @('-screen-fullscreen','0','-screen-width','1280','-screen-height','720',
        '-createAreaCheck',('"{0}"' -f $run),'-logFile',('"{0}"' -f (Join-Path $run 'player.log')))
    $process = Start-Process -FilePath $Player -WorkingDirectory (Split-Path $Player) -ArgumentList $arguments -PassThru -WindowStyle Hidden
    $process.WaitForExit()
    $report = Join-Path $run 'Park walk.txt'
    if ($process.ExitCode -ne 0 -or !(Test-Path -LiteralPath $report) -or (Get-Content -LiteralPath $report -Tail 1) -ne 'PASS') {
        throw "$town failed. Player exit $($process.ExitCode). See $run"
    }
    $views = if (Test-Path -LiteralPath (Join-Path $fixture 'observe-seats.txt')) { @('Occupied bench') } else { @('Entrance','Junction','Destination','Exit') }
    foreach ($view in $views) {
        if (!(Test-Path -LiteralPath (Join-Path $run ($view+'.jpg')))) {throw "Missing $town $view capture"}
    }
    Write-Output "$town passed. $report"
}
