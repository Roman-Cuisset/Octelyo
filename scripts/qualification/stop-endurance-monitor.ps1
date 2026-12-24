param(
    [string]$OutputDir = "",
    [switch]$RemoveScheduledTask
)

$ErrorActionPreference = "Stop"
$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..\..")
if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $OutputDir = Join-Path $repoRoot "artifacts\m8-endurance"
}

$stopFile = Join-Path $OutputDir "stop.signal"
$pidFile = Join-Path $OutputDir "monitor.pid"

New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null
Set-Content -Path $stopFile -Value ([DateTimeOffset]::UtcNow.ToString("O")) -Encoding ASCII

if (Test-Path $pidFile) {
    $mpid = [int](Get-Content $pidFile -Raw).Trim()
    for ($i = 0; $i -lt 15; $i++) {
        $p = Get-Process -Id $mpid -ErrorAction SilentlyContinue
        if (-not $p) { break }
        Start-Sleep -Seconds 1
    }
    $still = Get-Process -Id $mpid -ErrorAction SilentlyContinue
    if ($still) {
        Write-Warning "Monitor PID $mpid did not exit within 15s; stopping it cleanly."
        Stop-Process -Id $mpid -Force -ErrorAction SilentlyContinue
    } else {
        Write-Host "Monitor PID $mpid stopped cleanly." -ForegroundColor Green
    }
} else {
    Write-Host "No active monitor PID file found." -ForegroundColor Yellow
}

if ($RemoveScheduledTask) {
    $taskName = "Octelyo-M8-EnduranceMonitor"
    $task = Get-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue
    if ($task) {
        Unregister-ScheduledTask -TaskName $taskName -Confirm:$false
        Write-Host "Removed temporary scheduled task: $taskName" -ForegroundColor Green
    } else {
        Write-Host "Scheduled task '$taskName' not present." -ForegroundColor Cyan
    }
}

Write-Host "Logs preserved in $OutputDir. Octelyo and OctetLedger data untouched." -ForegroundColor Cyan
