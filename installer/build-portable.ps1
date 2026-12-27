# Buduje przenośny ZIP z zawartości dist\ (ZetPDF.exe, voices\, LICENSES\, README.txt).
# Uruchomienie z katalogu repozytorium:  pwsh installer\build-portable.ps1
$ErrorActionPreference = 'Stop'
$dist = Resolve-Path (Join-Path $PSScriptRoot '..\dist')
if (-not (Test-Path (Join-Path $dist 'voices\wilga\pl\model.onnx'))) { throw 'Brak dist\voices – uruchom najpierw tools\publish\publish.ps1' }
$version = (Get-Item (Join-Path $dist 'ZetPDF.exe')).VersionInfo.ProductVersion
$output = Join-Path $PSScriptRoot 'Output'
New-Item -ItemType Directory -Force $output | Out-Null
$zip = Join-Path $output "ZetPDF-$version-portable-win-x64.zip"
if (Test-Path $zip) { Remove-Item $zip }
Compress-Archive -Path (Join-Path $dist '*') -DestinationPath $zip -CompressionLevel Optimal
Get-Item $zip | Select-Object Name, Length
