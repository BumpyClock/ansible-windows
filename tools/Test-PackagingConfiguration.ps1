[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$project = Join-Path $root 'Ansible/Ansible.csproj'
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (-not $vs) { throw 'Visual Studio with MSBuild and the C++ workload is required.' }
$armHost = [Runtime.InteropServices.RuntimeInformation]::OSArchitecture -eq 'Arm64'
$msbuildRelativePath = if ($armHost) { 'MSBuild\Current\Bin\arm64\MSBuild.exe' } else { 'MSBuild\Current\Bin\amd64\MSBuild.exe' }
$msbuild = Join-Path $vs $msbuildRelativePath

# Execute both production discovery blocks with a fake installer, without staging or building.
foreach ($script in @('Publish-Ansible.ps1', 'Build-AudioNative.ps1')) {
$parseErrors = $null
$publishAst = [Management.Automation.Language.Parser]::ParseFile(
    (Join-Path $PSScriptRoot $script), [ref]$null, [ref]$parseErrors)
if ($parseErrors) { throw "Cannot parse ${script}: $parseErrors" }
$buildFunction = $publishAst.Find({ param($node)
    $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq 'Build-VerifiedPackage'
}, $true)
$statements = if ($buildFunction) { @($buildFunction.Body.EndBlock.Statements) } else { @($publishAst.EndBlock.Statements) }
$selectionStart = @($statements | Where-Object { $_.Extent.Text -match '^\[string\[\]\]\$vcComponents\s*=' })
$endPattern = if ($buildFunction) { '^\$msbuild\s*=' } else { '^\$toolset\s*=' }
$selectionEnd = @($statements | Where-Object { $_.Extent.Text -match $endPattern })
if ($selectionStart.Count -ne 1 -or $selectionEnd.Count -ne 1) { throw "Cannot locate the $script toolchain discovery block." }
$endOffset = if ($buildFunction) { $selectionEnd[0].Extent.EndOffset } else { $selectionEnd[0].Extent.StartOffset }
$selection = [scriptblock]::Create($publishAst.Extent.Text.Substring(
    $selectionStart[0].Extent.StartOffset, $endOffset - $selectionStart[0].Extent.StartOffset))
$x64Component = 'Microsoft.VisualStudio.Component.VC.Tools.x86.x64'
$arm64Component = 'Microsoft.VisualStudio.Component.VC.Tools.ARM64'
$latestX64 = @{ Path = 'newer-x64-only'; Components = @($x64Component) }
$olderBoth = @{ Path = 'older-x64-and-arm64'; Components = @($x64Component, $arm64Component) }
foreach ($case in @(
    @{ Architecture = 'x64'; Instances = @($latestX64, $olderBoth); Expected = $latestX64.Path },
    @{ Architecture = 'arm64'; Instances = @($latestX64, $olderBoth); Expected = $olderBoth.Path },
    @{ Architecture = 'arm64'; Instances = @($latestX64); Expected = $null },
    @{ Architecture = 'x64'; Instances = @(); Expected = $null },
    @{ Architecture = 'x64'; MissingInstaller = $true; Expected = $null },
    @{ Architecture = 'arm64'; MissingInstaller = $true; Expected = $null }
)) {
    & {
        $Architecture = $case.Architecture
        $expectedComponents = if ($Architecture -eq 'arm64') { @($x64Component, $arm64Component) } else { @($x64Component) }
        function Test-Path { param($LiteralPath) return -not $case.MissingInstaller }
        $vswhere = {
            param([switch]$latest, [string[]]$products, [string[]]$requires, [string]$property)
            if (-not $latest -or $products.Count -ne 1 -or $products[0] -ne '*' -or $property -ne 'installationPath' -or
                @(Compare-Object $expectedComponents @($requires)).Count -ne 0) {
                throw "Unexpected vswhere arguments for $Architecture packaging."
            }
            $case.Instances | Where-Object {
                $instance = $_
                @($requires | Where-Object { $_ -notin $instance.Components }).Count -eq 0
            } | Select-Object -First 1 -ExpandProperty Path
        }
        $vs = $null
        $failure = $null
        try { . $selection } catch { $failure = $_.Exception.Message }
        if ($case.Expected) {
            if ($failure -or $vs -ne $case.Expected) { throw "Wrong $Architecture toolchain selection. Selected '$vs'; error '$failure'." }
            if ($buildFunction) {
                $targets = if ($armHost) { @{ arm64 = 'arm64'; x64 = 'arm64_x64' } } else { @{ arm64 = 'x64_arm64'; x64 = 'x64' } }
                if ($msbuild -ne (Join-Path $vs $msbuildRelativePath) -or $vcTarget -ne $targets[$Architecture]) {
                    throw "Wrong build tools for $Architecture packaging. Selected '$msbuild' and '$vcTarget'."
                }
            }
        } else {
            if (-not $failure -or $failure -notlike "*required for $Architecture native builds and packaging*") {
                throw "Missing $Architecture toolchain was not identified: $failure"
            }
            if ($case.MissingInstaller -and $failure -notlike '*vswhere.exe is missing*') {
                throw "Missing Visual Studio Installer was not identified: $failure"
            }
            foreach ($component in $expectedComponents) {
                if (-not $failure.Contains($component)) { throw "Missing-tools error omitted '$component': $failure" }
            }
        }
    }
}
}

foreach ($configuration in @('Debug', 'Release')) {
    foreach ($platform in @('x64', 'ARM64')) {
        $architecture = $platform.ToLowerInvariant()
        $result = & $msbuild $project -nologo "-p:Platform=$platform" "-p:Configuration=$configuration" `
            '-getProperty:PlatformTarget,RuntimeIdentifier,NativeRuntimeDirectory,RecordCaptureDirectory,EncoderSpikeDirectory,EnableRecordSpikes,PublishProfile,AppxBundle,AppxBundlePlatforms'
        if ($LASTEXITCODE -ne 0) { throw "Cannot evaluate $configuration/$platform." }
        $properties = ($result | Out-String | ConvertFrom-Json).Properties
        $suffix = if ($architecture -eq 'arm64') { '-arm64' } else { '' }
        $expected = @{
            PlatformTarget = $platform
            RuntimeIdentifier = "win-$architecture"
            NativeRuntimeDirectory = "..\.runtime\native$suffix"
            RecordCaptureDirectory = "..\.runtime\record-capture$suffix"
            EncoderSpikeDirectory = "..\.runtime\record-spikes\encoder$suffix"
            EnableRecordSpikes = 'false'
            PublishProfile = "win-$architecture"
            AppxBundle = 'Always'
            AppxBundlePlatforms = $platform
        }
        foreach ($name in $expected.Keys) {
            if ($properties.$name -cne $expected[$name]) {
                throw "$configuration/$platform $name was '$($properties.$name)', expected '$($expected[$name])'."
            }
        }
    }
}

$appSource = Get-Content -LiteralPath (Join-Path $root 'Ansible\App.xaml.cs') -Raw
$validationRoot = Join-Path $root '.runtime\package-validation'
$fixture = New-Item -ItemType Directory -Path (Join-Path $validationRoot ([guid]::NewGuid().ToString('N'))) -Force
$hashScript = Join-Path $PSScriptRoot 'record-spikes\encoder\Get-RecordSpikeHashes.ps1'
try {
    Set-Content -LiteralPath (Join-Path $fixture.FullName 'record_encoder_spike.dll') -Value 'stray runtime copy'
    foreach ($platform in @('x64', 'ARM64')) {
        $suffix = if ($platform -eq 'ARM64') { '-arm64' } else { '' }
        $encoder = Join-Path $fixture.FullName "record-spikes\encoder$suffix"
        $capture = Join-Path $fixture.FullName "record-capture$suffix"
        $layout = Join-Path $fixture.FullName "package-$platform"
        New-Item -ItemType Directory -Path $encoder, $capture, $layout -Force | Out-Null
        $arguments = @('-nologo', "-p:Platform=$platform", '-p:Configuration=Release', '-t:RequireRecordSpikeHelper',
            "-p:EncoderSpikeDirectory=$encoder", "-p:NativeRuntimeDirectory=$($fixture.FullName)")
        $result = & $msbuild $project @arguments -p:EnableRecordSpikes=true 2>&1 | Out-String
        if ($LASTEXITCODE -eq 0 -or $result -notmatch 'Missing record_encoder_spike.dll') {
            throw "$platform opted-in build did not require its own helper. $result"
        }

        $encoderDll = Join-Path $encoder 'record_encoder_spike.dll'
        Set-Content -LiteralPath $encoderDll -Value "$platform encoder"
        foreach ($enabled in @($true, $false)) {
            $optIn = if ($enabled) { '-p:EnableRecordSpikes=true' }
            $result = & $msbuild $project @arguments $optIn '-getItem:Compile,Content' `
                '-getProperty:DefineConstants,OutputPath,IntermediateOutputPath'
            if ($LASTEXITCODE -ne 0) { throw "Cannot evaluate $platform with EnableRecordSpikes=$enabled. $result" }
            $build = $result | Out-String | ConvertFrom-Json
            foreach ($source in @('RecordEncoderSpike.cs', 'RecordTakeValidation.cs')) {
                if (($source -in $build.Items.Compile.Identity) -ne $enabled) {
                    throw "Wrong $source inclusion for $platform with EnableRecordSpikes=$enabled."
                }
            }
            $defines = [string[]]($build.Properties.DefineConstants -split ';')
            $options = [Microsoft.CodeAnalysis.CSharp.CSharpParseOptions]::Default.WithPreprocessorSymbols($defines)
            $activeTokens = [Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree]::ParseText($appSource, $options).GetRoot().DescendantTokens().ValueText
            foreach ($flag in @('--record-encoder-spike', '--record-take-spike')) {
                if (($flag -cin $activeTokens) -ne $enabled) {
                    throw "Wrong $flag availability for $platform with EnableRecordSpikes=$enabled."
                }
            }
            $helpers = @($build.Items.Content | Where-Object Link -EQ 'record_encoder_spike.dll')
            if ($helpers.Count -ne [int]$enabled -or ($enabled -and $helpers[0].FullPath -ne $encoderDll) -or
                'record_capture.dll' -notin $build.Items.Content.Link) {
                throw "Wrong helper selection for $platform with EnableRecordSpikes=$enabled."
            }
            if ($enabled) {
                $optedIn = $build.Properties
            } elseif ($build.Properties.OutputPath -eq $optedIn.OutputPath -or
                      $build.Properties.IntermediateOutputPath -eq $optedIn.IntermediateOutputPath) {
                throw "The ordinary $platform build reuses record spike outputs."
            }
        }

        $captureDll = Join-Path $capture 'record_capture.dll'
        Set-Content -LiteralPath $captureDll -Value "$platform capture"
        Copy-Item -LiteralPath $captureDll -Destination $layout
        $package = @{
            Layout = $layout
            Manifest = [xml]"<Package><Identity ProcessorArchitecture='$platform'/></Package>"
            RuntimeDirectory = $fixture.FullName
        }
        $failure = $null
        try { & $hashScript @package -Take | Out-Null } catch { $failure = $_.Exception.Message }
        if ($failure -notlike '*Missing record_encoder_spike.dll*') { throw "$platform take accepted a missing encoder. $failure" }
        Copy-Item -LiteralPath $encoderDll -Destination $layout
        if (@(& $hashScript @package).Count -ne 1 -or @(& $hashScript @package -Take).Count -ne 2) {
            throw "Wrong $platform helper evidence for the encoder or take."
        }
        Set-Content -LiteralPath $captureDll -Value 'newer capture'
        $failure = $null
        try { & $hashScript @package -Take | Out-Null } catch { $failure = $_.Exception.Message }
        if ($failure -notlike '*record_capture.dll differs*') { throw "$platform take accepted a stale capture helper. $failure" }
    }
} finally {
    if ($fixture.Parent.FullName -ne $validationRoot) { throw "Unexpected packaging fixture location '$fixture'." }
    Remove-Item -LiteralPath $fixture.FullName -Recurse -Force
}

foreach ($arguments in @(
    @('-p:Platform=x86'),
    @('-p:Platform=ARM64', '-p:RuntimeIdentifier=win-x64'),
    @('-p:Platform=x64', '-p:PlatformTarget=ARM64')
)) {
    $result = & $msbuild $project -nologo -t:RequireQualifiedDeployment @arguments 2>&1 | Out-String
    if ($LASTEXITCODE -eq 0 -or $result -notmatch 'Use matching x64/win-x64 or ARM64/win-arm64') {
        throw "Invalid deployment was not rejected by the architecture gate ($arguments): $result"
    }
}
$bundleRequired = $false
try {
    & (Join-Path $PSScriptRoot 'Publish-Ansible.ps1') -Architecture x64,arm64
} catch {
    if ($_.Exception.Message -ne 'Pass -Bundle when selecting multiple architectures.') { throw }
    $bundleRequired = $true
}
if (-not $bundleRequired) { throw 'Multiple architectures were accepted without -Bundle.' }
Write-Host 'Packaging configuration passed for Debug/Release x64 and ARM64. Record spike opt-in, helper selection and MSVC checks passed. x86 and mixed targets are rejected. Multiple architectures require a bundle.'
