[CmdletBinding()]
param(
    [string[]]$Models = @("nemotron-asr-0.6b-q8", "nemotron-3-diarization-q8")
)

$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
$runtime = Join-Path $root ".runtime"
$modelsDirectory = Join-Path $runtime "models"
New-Item -ItemType Directory -Force -Path $modelsDirectory | Out-Null
. (Join-Path $PSScriptRoot "AudioModels.ps1")
$catalog = @(Get-AudioModelCatalog)
$requested = if ($Models -contains "all") { @($catalog.id) } else { @($Models | Select-Object -Unique) }
foreach ($id in $requested) {
    if ($id -notin $catalog.id) {
        throw "Unknown model '$id'. Available models: $($catalog.id -join ', ')"
    }
}

function Get-VerifiedPartial {
    param([object]$Model, [string]$Path)

    if (Test-AudioModelFile -Path $Path -Model $Model) { return }
    if ((Test-Path -LiteralPath $Path -PathType Leaf) -and (Get-Item -LiteralPath $Path).Length -ge $Model.bytes) {
        Remove-Item -LiteralPath $Path
    }
    $url = "https://huggingface.co/$($Model.repo)/resolve/$($Model.revision)/$($Model.remote_file)?download=true"
    Write-Host "Downloading $($Model.filename)..."
    & curl.exe --disable --location --fail --silent --show-error --retry 3 --retry-delay 2 --connect-timeout 30 `
        --speed-limit 1024 --speed-time 120 `
        --continue-at - --output $Path $url
    if ($LASTEXITCODE -ne 0) {
        throw "Download failed for $url. The partial file is retained for resuming."
    }
    if (-not (Test-AudioModelFile -Path $Path -Model $Model)) {
        throw "Size or checksum mismatch for $url. The partial file was not installed."
    }
}

foreach ($id in $requested) {
    $model = $catalog | Where-Object id -eq $id
    $path = Join-Path $modelsDirectory $model.filename
    if (-not (Test-AudioModelFile -Path $path -Model $model)) {
        $partial = "$path.partial"
        Get-VerifiedPartial -Model $model -Path $partial
        [IO.File]::Move($partial, $path, $true)
        if (-not (Test-Path -LiteralPath $path -PathType Leaf) -or (Get-Item -LiteralPath $path).Length -ne $model.bytes) {
            throw "The installed model is missing or has the wrong length: $id"
        }
    }
    Write-Host "Verified $($model.display_name)."
}

Write-Host "Requested models are installed. Build the native DLL with Build-AudioNative.ps1, then reopen the app or probe."
