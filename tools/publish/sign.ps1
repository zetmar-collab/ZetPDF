# Podpisuje pliki certyfikatem wydawcy (Authenticode, SHA-256, znacznik czasu RFC 3161).
# Wymaga certyfikatu do podpisywania kodu w magazynie Windows lub na tokenie i narzędzia signtool (Windows SDK).
#   $env:ZETPDF_SIGN_THUMBPRINT = '<odcisk certyfikatu>'
#   $env:ZETPDF_SIGN_TIMESTAMP  = '<adres TSA>'   (opcjonalnie, domyślnie DigiCert)
# Bez ZETPDF_SIGN_THUMBPRINT nic nie robi i zwraca $false: powstają pliki niepodpisane, jak dotychczas.
param([Parameter(Mandatory)][string[]]$Files)
$ErrorActionPreference = 'Stop'
$thumbprint = $env:ZETPDF_SIGN_THUMBPRINT
if (-not $thumbprint) {
    Write-Warning 'Brak ZETPDF_SIGN_THUMBPRINT – pliki NIE są podpisane cyfrowo.'
    return $false
}
$signtool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\signtool.exe" -ErrorAction SilentlyContinue |
    Sort-Object { [version]$_.Directory.Parent.Name } | Select-Object -Last 1
if (-not $signtool) { throw 'Nie znaleziono signtool.exe (Windows SDK)' }
$timestamp = if ($env:ZETPDF_SIGN_TIMESTAMP) { $env:ZETPDF_SIGN_TIMESTAMP } else { 'http://timestamp.digicert.com' }
& $signtool.FullName sign /sha1 $thumbprint /fd SHA256 /td SHA256 /tr $timestamp /d ZetPDF $Files | Out-Host
if ($LASTEXITCODE -ne 0) { throw "signtool sign: błąd $LASTEXITCODE" }
& $signtool.FullName verify /pa /all $Files | Out-Host
if ($LASTEXITCODE -ne 0) { throw "signtool verify: błąd $LASTEXITCODE" }
return $true
