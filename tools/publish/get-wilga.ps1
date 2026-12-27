# Pobiera głosy Wilga (lion-ai, CC BY-NC 4.0) do third_party\wilga: przypięta rewizja, sprawdzenie SHA-256.
# Pliki już pobrane i zgodne zostają. Uruchomienie z katalogu repozytorium:  pwsh tools\publish\get-wilga.ps1
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$revision = '21dc156d4550354d88b2d47da02da6f18b86a87c'
$target = Join-Path $PSScriptRoot '..\..\third_party\wilga'
$files = @(
    @('pl\config.json',   'pl/config.json',     '2e78ce2db60dd4142bf1df96b20d23e48c00b7e286afb5812f5c3ec0cac8d7c8'),
    @('pl\frontend.wasm', 'web/wilga_pl.wasm',  '101fb9ab5bb42ac4dbfce16becba28d214108bce22a2f3eb81fa657abf30dfd7'),
    @('pl\model.onnx',    'pl/model.onnx',      '8302b4e8cef3c98b63e65d339495c73caf459a03b5291ba168db78106773f601'),
    @('en\config.json',   'en/config.json',     '9477e608d2f58178aeef579cbac8de724b525224c39d0cebce99810cdd2e15f6'),
    @('en\frontend.wasm', 'web/wilga_en.wasm',  '4d4c550d20caeb57ae67faacdb6f1371235fefc402ae18e26d08a1c820f6922b'),
    @('en\model.onnx',    'en/model.onnx',      'dd28943b71552ce64eb83f6b81af76c88d707d952f6da9963952b508a427a9ad')
)
foreach ($f in $files) {
    $path = Join-Path $target $f[0]
    if ((Test-Path $path) -and (Get-FileHash $path -Algorithm SHA256).Hash -eq $f[2]) { continue }
    New-Item -ItemType Directory -Force (Split-Path $path) | Out-Null
    $part = "$path.part"
    Invoke-WebRequest "https://huggingface.co/lion-ai/wilga/resolve/$revision/$($f[1])" -OutFile $part
    if ((Get-FileHash $part -Algorithm SHA256).Hash -ne $f[2]) { Remove-Item $part; throw "Zła suma kontrolna: $($f[1])" }
    Move-Item $part $path -Force
}
Write-Output "Głosy Wilga gotowe: $target"
