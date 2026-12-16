param(
    [switch]$BuildOnly,
    [string]$Map = (Join-Path $HOME 'Downloads/AAF-PFO-NavLab (2).zip'),
    [string]$GameDir = 'D:/SteamLibrary/steamapps/common/Barotrauma',
    [string]$Cache = (Join-Path $PSScriptRoot '.cache')
)
$ErrorActionPreference = 'Stop'
$Map = (Resolve-Path -LiteralPath $Map).Path
$GameDir = (Resolve-Path -LiteralPath $GameDir).Path
$Cache = (New-Item -ItemType Directory -Force -Path $Cache).FullName
function Get-LabSources($Repo, $Rev, $File, $Hash) {
    $archive = Join-Path $Cache $File
    if (!(Test-Path -LiteralPath $archive)) {
        Invoke-WebRequest "https://codeload.github.com/NotAlwaysTrue/$Repo/zip/$Rev" -OutFile $archive -UseBasicParsing
    }
    $sha=[System.Security.Cryptography.SHA256]::Create()
    try {
        $digest=[BitConverter]::ToString($sha.ComputeHash([IO.File]::ReadAllBytes($archive))).Replace('-','')
        if ($digest -ne $Hash) { throw "Source hash mismatch for $Repo" }
    } finally { $sha.Dispose() }
    tar -xf $archive -C $Cache
    if ($LASTEXITCODE) { throw "Extraction failed for $Repo" }
}
Get-LabSources AdvancedAIFramework 3aac587f2f4615029debf31ca79742e6a89c6c08 0.zip 9E7E07D0E53F3846A9B7AEC7DB0384DC4C7D338ED49E872B75AC46C9BC0E0468
Get-LabSources PathFindingOverhaul 269535a28eadea5f49fe94dee3a3e280650cc16a 2.zip 88EA8A7FF6AABF8C0D9918E6110F8E25C070A4293EE21389A3CCBEBF0130E264
Push-Location $PSScriptRoot
try {
    dotnet build NavSim.csproj -c Release "-p:Cache=$Cache" "-p:GameDir=$GameDir" --nologo
    if ($LASTEXITCODE) { throw 'Build failed' }
    if ($BuildOnly) { return }
    dotnet bin/Windows/Release/net8.0/NavSim.dll $GameDir $Map test
    if ($LASTEXITCODE) { throw 'Simulation failed' }
} finally { Pop-Location }
