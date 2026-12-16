param(
    [string]$Map = (Join-Path $HOME 'Downloads/AAF-PFO-NavLab (2).zip'),
    [string]$GameDir = 'D:/SteamLibrary/steamapps/common/Barotrauma',
    [string]$Python,
    [string]$Cache,
    [switch]$Check
)
$ErrorActionPreference='Stop'
Push-Location $PSScriptRoot
try {
    if (!$Python) {
        $Python = if (Test-Path 'C:/ProgramData/anaconda3/python.exe') { 'C:/ProgramData/anaconda3/python.exe' } else { 'python' }
    }
    if (!$Cache) {
        $shared = Join-Path $PSScriptRoot '../../.local/NavLabDemo/cache'
        $Cache = if (Test-Path -LiteralPath (Join-Path $shared '0.zip')) { $shared } else { Join-Path $PSScriptRoot '.cache' }
    }
    & $Python -c "import numpy"
    if ($LASTEXITCODE) { throw "NumPy is missing. Select -Python or install numpy with pip." }
    $dll='bin/Windows/Release/net8.0/NavSim.dll'
    $compile=$Check -or !(Test-Path -LiteralPath $dll)
    if (!$compile) {
        $built=(Get-Item -LiteralPath $dll).LastWriteTime
        $compile=!!(Get-ChildItem -File -Path '*.cs','*.csproj','Run.ps1' | Where-Object { $_.LastWriteTime -gt $built })
    }
    if ($compile) { & ./Run.ps1 -Cache $Cache -GameDir $GameDir -Map $Map }
    if (!(Test-Path results/mask.npz)) { throw 'No model. Run train.py before starting.' }
    if ($Check) {
        & $Python checks.py --game $GameDir --map $Map
    } else {
        & $Python live.py --game $GameDir --map $Map --open
    }
    if ($LASTEXITCODE) { throw 'NavSim exited with an error.' }
} finally { Pop-Location }
