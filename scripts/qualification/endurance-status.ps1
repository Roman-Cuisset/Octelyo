param(
    [string]$OutputDir = "",
    [string]$Annotate = "",
    [string]$TaskName = "",
    [switch]$Summary
)

$ErrorActionPreference = "Stop"
. (Join-Path $PSScriptRoot "endurance-common.ps1")
$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..\..")
if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $OutputDir = Join-Path $repoRoot "artifacts\m8-endurance"
}

if (-not [string]::IsNullOrWhiteSpace($Annotate)) {
    New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null
    $annFile = Join-Path $OutputDir "annotations.jsonl"
    $entry = ([ordered]@{ utc = [DateTimeOffset]::UtcNow.ToString("O"); note = $Annotate } | ConvertTo-Json -Compress) + "`n"
    [System.IO.File]::AppendAllText($annFile, $entry, (New-Object System.Text.UTF8Encoding($false)))
    Write-Host "Annotation recorded." -ForegroundColor Green
    exit 0
}

$statusTxt = Join-Path $OutputDir "STATUS.txt"
$statusJson = Join-Path $OutputDir "STATUS.json"
$samplesFile = Join-Path $OutputDir "samples.jsonl"
$dbSamplesFile = Join-Path $OutputDir "db-samples.jsonl"
$eventsFile = Join-Path $OutputDir "events.jsonl"

if (Test-Path $statusJson) {
    $snapshot = Get-Content $statusJson -Raw | ConvertFrom-Json -DateKind String
    $process = Get-Process -Id $snapshot.monitorPid -ErrorAction SilentlyContinue
    $interval = if ($snapshot.sampleIntervalSeconds) { $snapshot.sampleIntervalSeconds } else { 60 }
    $live = Get-EnduranceMonitorStatus $snapshot $process ([DateTimeOffset]::UtcNow) $interval
    Write-Host "Monitor: $live (last recorded PID $($snapshot.monitorPid))"
    if ($snapshot.collectionHealth) { Write-Host "Last recorded collection health: $($snapshot.collectionHealth)" }
} else {
    Write-Host "Monitor: no recorded state"
}
if ($TaskName) {
    $task = Get-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue
    if ($task) {
        $info = Get-ScheduledTaskInfo -InputObject $task
        Write-Host "Scheduled task: $($task.State), last result $($info.LastTaskResult)"
    } else {
        Write-Host "Scheduled task: unavailable"
    }
}

if (Test-Path $statusTxt) {
    Write-Host ""
    Get-Content $statusTxt | Select-Object -Skip 1
} else {
    Write-Host "No STATUS.txt found yet in $OutputDir" -ForegroundColor Yellow
}

if ($Summary) {
    function Get-Stats([double[]]$values) {
        if (-not $values -or $values.Count -eq 0) { return $null }
        $sorted = $values | Sort-Object
        $n = $sorted.Count
        $mid = if ($n % 2 -eq 1) { $sorted[[int]($n / 2)] } else { ($sorted[$n / 2 - 1] + $sorted[$n / 2]) / 2.0 }
        $p95Idx = [Math]::Min($n - 1, [int][Math]::Floor(0.95 * $n))
        $avg = ($sorted | Measure-Object -Average).Average
        return [ordered]@{
            count = $n
            min = [Math]::Round($sorted[0], 3)
            median = [Math]::Round($mid, 3)
            avg = [Math]::Round($avg, 3)
            p95 = [Math]::Round($sorted[$p95Idx], 3)
            max = [Math]::Round($sorted[$n - 1], 3)
            first = [Math]::Round($values[0], 3)
            last = [Math]::Round($values[$n - 1], 3)
            drift = [Math]::Round($values[$n - 1] - $values[0], 3)
        }
    }

    Write-Host "`n=== AGGREGATED METRICS ===" -ForegroundColor Cyan
    if (Test-Path $samplesFile) {
        $colPriv = New-Object System.Collections.Generic.List[double]
        $colWs = New-Object System.Collections.Generic.List[double]
        $colCpu = New-Object System.Collections.Generic.List[double]
        $colHandles = New-Object System.Collections.Generic.List[double]
        $colThreads = New-Object System.Collections.Generic.List[double]
        $guiPriv = New-Object System.Collections.Generic.List[double]
        $widPriv = New-Object System.Collections.Generic.List[double]
        $selfPriv = New-Object System.Collections.Generic.List[double]

        foreach ($line in [System.IO.File]::ReadLines($samplesFile)) {
            if ([string]::IsNullOrWhiteSpace($line)) { continue }
            $s = $line | ConvertFrom-Json
            if ($s.collector) {
                $colPriv.Add($s.collector.privateBytes / 1MB)
                $colWs.Add($s.collector.workingSetBytes / 1MB)
                $colHandles.Add([double]$s.collector.handles)
                $colThreads.Add([double]$s.collector.threads)
            }
            if ($null -ne $s.collectorCpuPct) { $colCpu.Add([double]$s.collectorCpuPct) }
            if ($s.gui) { $guiPriv.Add($s.gui.privateBytes / 1MB) }
            if ($s.widget) { $widPriv.Add($s.widget.privateBytes / 1MB) }
            if ($null -ne $s.selfPrivateBytes) { $selfPriv.Add($s.selfPrivateBytes / 1MB) }
        }

        $report = [ordered]@{
            collectorPrivateMiB = Get-Stats $colPriv.ToArray()
            collectorWorkingSetMiB = Get-Stats $colWs.ToArray()
            collectorCpuPct = Get-Stats $colCpu.ToArray()
            collectorHandles = Get-Stats $colHandles.ToArray()
            collectorThreads = Get-Stats $colThreads.ToArray()
            guiPrivateMiB = Get-Stats $guiPriv.ToArray()
            widgetPrivateMiB = Get-Stats $widPriv.ToArray()
            monitorSelfPrivateMiB = Get-Stats $selfPriv.ToArray()
        }
        $report | ConvertTo-Json -Depth 4
    }

    if (Test-Path $dbSamplesFile) {
        Write-Host "`n=== DB GROWTH (FIRST vs LAST) ===" -ForegroundColor Cyan
        $dbLines = @(Get-Content $dbSamplesFile | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
        if ($dbLines.Count -gt 0) {
            Write-Host "First: $($dbLines[0])"
            Write-Host "Last : $($dbLines[-1])"
        }
    }

    if (Test-Path $eventsFile) {
        Write-Host "`n=== RECENT ANOMALIES / EVENTS (LAST 15) ===" -ForegroundColor Cyan
        Get-Content $eventsFile -Tail 15
    }
}
