param(
    [string]$Version = "",
    [string]$MsiVersion = "",
    [string]$OutputDir = "artifacts/release"
)

$ErrorActionPreference = "Stop"
$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
$sourceVersion = ([xml](Get-Content (Join-Path $repoRoot "Directory.Build.props") -Raw)).Project.PropertyGroup.Version
if (-not $Version) { $Version = $sourceVersion }
if ($Version -ne $sourceVersion) { throw "The package version must match Directory.Build.props ($sourceVersion)." }
if (-not $MsiVersion) {
    # MSI compares three numeric fields. Build 0 belongs to the earlier release candidates.
    $MsiVersion = switch -Regex ($Version) {
        '^1\.0\.0-rc\.[1-3]$' { '1.0.0'; break }
        '^1\.0\.0-rc\.[4-9][0-9]*$|^1\.0\.0-rc\.[1-3][0-9]+$' {
            $slot = [int]($Version.Split('.')[-1]) - 3
            if ($slot -ge 99) { throw "Release candidate exceeds the reserved MSI version range." }
            "1.0.$slot"
            break
        }
        '^1\.0\.0$' { '1.0.99'; break }
        '^(\d+)\.(\d+)\.(\d+)$' {
            $build = [int]$Matches[3] * 100 + 99
            if ($build -gt 65535) { throw "Stable version exceeds the reserved MSI version range." }
            "$($Matches[1]).$($Matches[2]).$build"
            break
        }
        default { throw "Specify the MSI version explicitly for $Version." }
    }
}
$outRoot = Join-Path $repoRoot $OutputDir
New-Item -ItemType Directory -Force -Path $outRoot | Out-Null

$iconPath = Join-Path $repoRoot "src\Octelyo.App\Assets\octelyo.ico"
$wxsPath = Join-Path $repoRoot "installer\wix\Package.wxs"

function Test-WixAvailable {
    return [bool](Get-Command wix -ErrorAction SilentlyContinue)
}

$hasWix = Test-WixAvailable
if (-not $hasWix) {
    Write-Warning "WiX CLI ('wix') not found. ZIP packages will still be built. Install via: dotnet tool install -g wix"
}

$rids = @("win-x64", "win-arm64")
$checksums = @()

foreach ($rid in $rids) {
    $stage = Join-Path $outRoot "stage-$rid"
    if (Test-Path $stage) { Remove-Item -Recurse -Force $stage }
    New-Item -ItemType Directory -Force -Path $stage | Out-Null

    Write-Host "=== Publishing Octelyo.App ($rid, self-contained Release) ===" -ForegroundColor Cyan
    $r2rFlag = if ($rid -eq "win-x64" -and [System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture -eq [System.Runtime.InteropServices.Architecture]::X64) { "true" } `
               elseif ($rid -eq "win-arm64" -and [System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture -eq [System.Runtime.InteropServices.Architecture]::Arm64) { "true" } `
               else { "false" }
    dotnet publish (Join-Path $repoRoot "src\Octelyo.App\Octelyo.App.csproj") `
        -c Release -r $rid --self-contained true `
        -p:PublishSingleFile=false -p:PublishReadyToRun=$r2rFlag -p:DebugType=none -p:DebugSymbols=false `
        -o $stage
    if ($LASTEXITCODE -ne 0) { throw "Octelyo.App publish failed for $rid" }

    Write-Host "=== Publishing Octelyo.Collector ($rid, self-contained Release) ===" -ForegroundColor Cyan
    dotnet publish (Join-Path $repoRoot "src\Octelyo.Collector\Octelyo.Collector.csproj") `
        -c Release -r $rid --self-contained true `
        -p:PublishSingleFile=false -p:DebugType=none -p:DebugSymbols=false `
        -o $stage
    if ($LASTEXITCODE -ne 0) { throw "Octelyo.Collector publish failed for $rid" }

    # Copy license & third-party notices into distribution bundle
    Copy-Item (Join-Path $repoRoot "LICENSE") (Join-Path $stage "LICENSE.txt") -Force
    Copy-Item (Join-Path $repoRoot "THIRD_PARTY_NOTICES.md") (Join-Path $stage "THIRD_PARTY_NOTICES.md") -Force
    Copy-Item (Join-Path $repoRoot "deps/octet-ledger/LICENSE") (Join-Path $stage "OctetLedger-MIT-LICENSE.txt") -Force

    # Build portable ZIP
    $zipName = "Octelyo-$Version-$rid.zip"
    $zipPath = Join-Path $outRoot $zipName
    if (Test-Path $zipPath) { Remove-Item -Force $zipPath }
    Write-Host "=== Creating $zipName ===" -ForegroundColor Cyan
    Compress-Archive -Path (Join-Path $stage "*") -DestinationPath $zipPath -CompressionLevel Optimal
    $zipHash = (Get-FileHash -Path $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
    $zipSize = (Get-Item $zipPath).Length
    $checksums += [PSCustomObject]@{ File = $zipName; Arch = $rid; Type = "ZIP"; SizeBytes = $zipSize; Sha256 = $zipHash }

    # Build MSI via WiX (when available)
    if ($hasWix) {
        $msiArch = if ($rid -eq "win-arm64") { "arm64" } else { "x64" }
        $msiName = "Octelyo-$Version-$rid.msi"
        $msiPath = Join-Path $outRoot $msiName
        if (Test-Path $msiPath) { Remove-Item -Force $msiPath }
        Write-Host "=== Building $msiName (WiX $msiArch) ===" -ForegroundColor Cyan
        wix build $wxsPath -arch $msiArch `
            -d "MsiVersion=$MsiVersion" `
            -d "ProductVersion=$Version" `
            -d "PublishDir=$stage" `
            -d "IconPath=$iconPath" `
            -o $msiPath
        if ($LASTEXITCODE -ne 0) { throw "WiX MSI build failed for $rid" }
        $msiHash = (Get-FileHash -Path $msiPath -Algorithm SHA256).Hash.ToLowerInvariant()
        $msiSize = (Get-Item $msiPath).Length
        $checksums += [PSCustomObject]@{ File = $msiName; Arch = $rid; Type = "MSI"; SizeBytes = $msiSize; Sha256 = $msiHash }
    }
}

$sumsPath = Join-Path $outRoot "SHA256SUMS.txt"
$lines = $checksums | ForEach-Object { "$($_.Sha256)  $($_.File)" }
Set-Content -Path $sumsPath -Value $lines -Encoding ASCII

$checksums | Format-Table -AutoSize
Write-Host "Checksums written to $sumsPath" -ForegroundColor Green
