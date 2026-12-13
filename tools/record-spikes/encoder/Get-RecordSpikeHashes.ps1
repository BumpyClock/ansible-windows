[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Layout,
    [Parameter(Mandatory)][xml]$Manifest,
    [string]$RuntimeDirectory = (Join-Path $PSScriptRoot '../../../.runtime'),
    [switch]$Take
)

$ErrorActionPreference = 'Stop'
$architecture = $Manifest.Package.Identity.ProcessorArchitecture
$suffix = switch ($architecture) {
    'x64' { '' }
    'arm64' { '-arm64' }
    default { throw "Unsupported record spike package architecture '$architecture'." }
}
$helpers = [ordered]@{ 'record_encoder_spike.dll' = "record-spikes/encoder$suffix" }
if ($Take) { $helpers['record_capture.dll'] = "record-capture$suffix" }
foreach ($name in $helpers.Keys) {
    $packaged = Join-Path $Layout $name
    $built = Join-Path $RuntimeDirectory "$($helpers[$name])/$name"
    if (-not (Test-Path -LiteralPath $packaged -PathType Leaf)) {
        throw "Missing $name in the $architecture package. Republish with -EnableRecordSpikes."
    }
    $hash = (Get-FileHash -LiteralPath $packaged -Algorithm SHA256).Hash
    if ($hash -ne (Get-FileHash -LiteralPath $built -Algorithm SHA256).Hash) {
        throw "Packaged $name differs from the latest $architecture build. Republish with -EnableRecordSpikes."
    }
    "$name-sha256=$hash"
}
