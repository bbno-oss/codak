$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

Write-Host 'CODAK Market Sniper - Windows x64 build' -ForegroundColor Cyan
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw '.NET 8 SDK not found. Install it from https://dotnet.microsoft.com/download/dotnet/8.0 and run this script again.'
}
if (-not (Test-Path 'Assets\tessdata\eng.traineddata')) {
    throw 'Missing Assets\tessdata\eng.traineddata. Download the English Tesseract model and place it there. See README_RU.md.'
}

dotnet restore '.\CODAKMarketSniper.csproj'
if ($LASTEXITCODE -ne 0) { throw 'NuGet restore failed.' }

dotnet publish '.\CODAKMarketSniper.csproj' -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o '.\publish'
if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }

Write-Host ''
Write-Host 'Build complete. EXE:' -ForegroundColor Green
Write-Host (Join-Path $PSScriptRoot 'publish\CODAKMarketSniper.exe') -ForegroundColor Green
