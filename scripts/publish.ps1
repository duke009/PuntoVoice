param(
    [string]$Runtime = "win-x64",
    [switch]$SelfContained,
    [switch]$Zip
)

$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root "src\PuntoVoice.App\PuntoVoice.App.csproj"
$output = Join-Path $root "publish\$Runtime"

if (Test-Path -LiteralPath $output) {
    Remove-Item -LiteralPath $output -Recurse -Force
}

$selfContainedValue = if ($SelfContained) { "true" } else { "false" }

Write-Host "Publishing PuntoVoice ($Runtime, self-contained=$selfContainedValue)..." -ForegroundColor Cyan

dotnet publish $project `
    -c Release `
    -r $Runtime `
    --self-contained $selfContainedValue `
    -p:DebugType=None `
    -p:DebugSymbols=false `
    -o $output

if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE"
}

if ($Zip) {
    $archive = Join-Path $root "publish\PuntoVoice-$Runtime.zip"
    if (Test-Path -LiteralPath $archive) {
        Remove-Item -LiteralPath $archive -Force
    }

    Compress-Archive -Path (Join-Path $output "*") -DestinationPath $archive
    Write-Host "Archive: $archive" -ForegroundColor Green
}

Write-Host "Done: $output" -ForegroundColor Green
