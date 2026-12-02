$ErrorActionPreference = 'Stop'

$project = Join-Path (Split-Path -Parent $PSScriptRoot) 'ScreenBeat.csproj'
$version = ([xml](Get-Content -LiteralPath $project -Raw)).Project.PropertyGroup.Version
$portable = Join-Path (Split-Path -Parent $project) 'artifacts\portable'

foreach ($rid in 'win-x64', 'win-arm64', 'win-x86') {
    $output = Join-Path $portable $rid
    # WPF's mixed-mode DirectWriteForwarder must be loaded from disk.
    dotnet publish $project -c Release -r $rid --self-contained `
        -p:PublishSingleFile=true -p:IncludeAllContentForSelfExtract=true `
        -p:EnableCompressionInSingleFile=true -o $output
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed for $rid." }

    Copy-Item -LiteralPath (Join-Path $output 'ScreenBeat.exe') `
        -Destination (Join-Path $portable "ScreenBeat-$version-$rid.exe") -Force
}
