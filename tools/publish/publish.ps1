# Publikacja ZetPDF do dist\: ZetPDF.exe (self-contained, single-file) + voices\ (głosy Wilga) + README.txt + LICENSES\.
# Uruchomienie z katalogu repozytorium:  pwsh tools\publish\publish.ps1
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..\..')
Set-Location $root
& (Join-Path $PSScriptRoot 'get-wilga.ps1')
if (Test-Path dist) { Remove-Item dist -Recurse -Force }
dotnet publish src\ZetPDF.App -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -o dist
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }
Remove-Item dist\*.lib # biblioteki importu z pakietu ONNX Runtime, niepotrzebne do działania
& (Join-Path $PSScriptRoot 'sign.ps1') -Files (Join-Path $root 'dist\ZetPDF.exe') | Out-Null
New-Item -ItemType Directory -Force dist\LICENSES | Out-Null
Copy-Item src\ZetPDF.App\Licenses\*.txt dist\LICENSES\
Copy-Item src\ZetPDF.Ocr\tessdata\LICENSE dist\LICENSES\tessdata-LICENSE.txt
Copy-Item (Join-Path $env:USERPROFILE '.nuget\packages\fluent.ribbon\11.0.2\license\License.txt') dist\LICENSES\Fluent.Ribbon-License.txt
Copy-Item tools\publish\zlib.txt dist\LICENSES\zlib.txt
Copy-Item tools\publish\THIRD-PARTY-NOTICES.txt dist\LICENSES\THIRD-PARTY-NOTICES.txt
Copy-Item (Join-Path $env:USERPROFILE '.nuget\packages\microsoft.ml.onnxruntime\1.20.1\ThirdPartyNotices.txt') dist\LICENSES\ONNXRuntime-ThirdPartyNotices.txt
# Głosy leżą obok exe (WilgaVoices.DefaultRoot), razem z licencją i notą autorów
foreach ($language in 'pl', 'en') {
    New-Item -ItemType Directory -Force "dist\voices\wilga\$language" | Out-Null
    foreach ($file in 'config.json', 'frontend.wasm', 'model.onnx') { Copy-Item "third_party\wilga\$language\$file" "dist\voices\wilga\$language\" }
}
Copy-Item src\ZetPDF.App\Licenses\Wilga-LICENSE.txt dist\voices\wilga\LICENSE.txt
Copy-Item src\ZetPDF.App\Licenses\Wilga-NOTICE.txt dist\voices\wilga\NOTICE.txt
# README w UTF-8 z BOM (Notatnik w starszych Windows)
$readme = Get-Content tools\publish\README.txt -Raw -Encoding utf8
[System.IO.File]::WriteAllText((Join-Path $root 'dist\README.txt'), $readme, [System.Text.UTF8Encoding]::new($true))
Get-ChildItem dist -Recurse | Select-Object FullName, Length
