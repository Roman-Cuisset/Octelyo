param(
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"

Write-Host "=== Octelyo M1 Qualification ($Configuration) ===" -ForegroundColor Cyan
Write-Host "Submodule commit:" (git -C deps/octet-ledger rev-parse HEAD)

dotnet restore Octelyo.slnx
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

dotnet build Octelyo.slnx --configuration $Configuration --no-restore
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

dotnet test Octelyo.slnx --configuration $Configuration --no-build --results-directory artifacts/qualification --logger "trx;LogFileName=qualification.trx"
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

dotnet run --project src/Octelyo.Collector/Octelyo.Collector.csproj --configuration $Configuration --no-build -- --version
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host "=== NuGet Vulnerability Audit ===" -ForegroundColor Cyan
dotnet list Octelyo.slnx package --vulnerable --include-transitive
Write-Host "=== Qualification Completed ===" -ForegroundColor Green
