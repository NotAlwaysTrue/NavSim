param([string]$Model = (Join-Path $PSScriptRoot 'Model/mask.npz'))
$ErrorActionPreference = 'Stop'
$weights = (Resolve-Path -LiteralPath $Model).Path
$project = Join-Path $PSScriptRoot 'NavSimAI.csproj'
foreach ($target in 'Client','Server') {
    dotnet build $project --nologo -c Release "-p:BuildTarget=$target" "-p:ModelPath=$weights" "-p:BaseIntermediateOutputPath=obj/$target/"
    if ($LASTEXITCODE) { throw "Build failed for NavSimAI$target" }
}
