param(
    [Parameter(Mandatory = $false)]
    [string]$OutputDir = "",

    [Parameter(Mandatory = $false)]
    [string]$InstallDir = "$env:LOCALAPPDATA\Programs\Octelyo",

    [Parameter(Mandatory = $false)]
    [string]$DataDir = "$env:LOCALAPPDATA\Octelyo",

    [Parameter(Mandatory = $false)]
    [int]$SampleIntervalSeconds = 60,

    [Parameter(Mandatory = $false)]
    [int]$DbSampleEveryNSamples = 10,

    [Parameter(Mandatory = $false)]
    [int]$TargetEffectiveHours = 72,

    [Parameter(Mandatory = $false)]
    [int]$MaxLogFileBytes = 52428800, # 50 MiB cap per JSONL file

    [Parameter(Mandatory = $false)]
    [int]$MaxIterations = 0 # 0 = run until stop.signal or target met
)

$ErrorActionPreference = "Stop"

if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..\..")
    $OutputDir = Join-Path $repoRoot "artifacts\m8-endurance"
}
New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null

$pidFile = Join-Path $OutputDir "monitor.pid"
$stopFile = Join-Path $OutputDir "stop.signal"
$metaFile = Join-Path $OutputDir "metadata.json"
$samplesFile = Join-Path $OutputDir "samples.jsonl"
$dbSamplesFile = Join-Path $OutputDir "db-samples.jsonl"
$eventsFile = Join-Path $OutputDir "events.jsonl"
$statusJsonFile = Join-Path $OutputDir "STATUS.json"
$statusTxtFile = Join-Path $OutputDir "STATUS.txt"
$stateFile = Join-Path $OutputDir "monitor-state.json"

# Single-instance check
if (Test-Path $pidFile) {
    try {
        $existingPid = [int](Get-Content $pidFile -Raw).Trim()
        $existingProc = Get-Process -Id $existingPid -ErrorAction SilentlyContinue
        if ($existingProc -and $existingProc.Id -ne $PID -and $existingProc.ProcessName -match "pwsh|powershell") {
            Write-Output "Monitor already running with PID $existingPid"
            exit 0
        }
    } catch { }
}
Set-Content -Path $pidFile -Value "$PID" -Encoding ASCII

if (Test-Path $stopFile) { Remove-Item -Force $stopFile -ErrorAction SilentlyContinue }

$normalizedInstall = [System.IO.Path]::GetFullPath($InstallDir).TrimEnd('\')
$collectorExe = Join-Path $normalizedInstall "octelyo-collector.exe"
$appExe = Join-Path $normalizedInstall "Octelyo.exe"
$collectorLogPath = Join-Path $DataDir "collector.log"

function Rotate-IfOversized([string]$path, [int]$maxBytes) {
    try {
        if ((Test-Path $path) -and ((Get-Item $path).Length -ge $maxBytes)) {
            $backup = "$path.1"
            if (Test-Path $backup) { Remove-Item -Force $backup -ErrorAction SilentlyContinue }
            Move-Item -Force $path $backup -ErrorAction SilentlyContinue
        }
    } catch { }
}

function Append-JsonLine([string]$path, $obj) {
    Rotate-IfOversized $path $MaxLogFileBytes
    $line = ($obj | ConvertTo-Json -Compress -Depth 6) + "`n"
    [System.IO.File]::AppendAllText($path, $line, (New-Object System.Text.UTF8Encoding($false)))
}

function Write-Event([string]$kind, [string]$severity, [string]$message, $data = $null) {
    $evt = [ordered]@{
        utc = [DateTimeOffset]::UtcNow.ToString("O")
        kind = $kind
        severity = $severity
        message = $message
    }
    if ($null -ne $data) { $evt.data = $data }
    Append-JsonLine $eventsFile $evt
}

function Get-FileSha256([string]$path) {
    if (-not (Test-Path $path)) { return $null }
    try { return (Get-FileHash -Path $path -Algorithm SHA256).Hash.ToLowerInvariant() } catch { return $null }
}

function Get-OctelyoVersionFromExe([string]$path) {
    if (-not (Test-Path $path)) { return "unknown" }
    try { return (Get-Item $path).VersionInfo.ProductVersion } catch { return "unknown" }
}

function Get-OctelyoProcesses {
    $result = [ordered]@{
        collector = $null
        gui = $null
        widget = $null
    }

    $candidates = Get-CimInstance Win32_Process -Filter "Name='octelyo-collector.exe' OR Name='Octelyo.exe'" -ErrorAction SilentlyContinue
    if (-not $candidates) { return $result }

    foreach ($c in $candidates) {
        $exePath = $c.ExecutablePath
        if ([string]::IsNullOrWhiteSpace($exePath)) { continue }
        $fullExe = [System.IO.Path]::GetFullPath($exePath)
        if (-not $fullExe.StartsWith($normalizedInstall, [System.StringComparison]::OrdinalIgnoreCase)) { continue }

        # Privacy rule: ONLY inspect command line of Octelyo's own executable for the "--widget" flag; NEVER log CommandLine!
        $role = $null
        if ($c.Name -ieq "octelyo-collector.exe") {
            $role = "collector"
        } elseif ($c.Name -ieq "Octelyo.exe") {
            if ($c.CommandLine -match '(^|\s)--widget(\s|$)') {
                $role = "widget"
            } else {
                $role = "gui"
            }
        }
        if (-not $role) { continue }

        try {
            $proc = Get-Process -Id $c.ProcessId -ErrorAction Stop
            $cpuSec = 0.0
            try { $cpuSec = [Math]::Round($proc.TotalProcessorTime.TotalSeconds, 3) } catch { }
            $startUtc = $null
            try { $startUtc = $proc.StartTime.ToUniversalTime().ToString("O") } catch { }
            $result[$role] = [ordered]@{
                pid = $proc.Id
                startUtc = $startUtc
                privateBytes = $proc.PrivateMemorySize64
                workingSetBytes = $proc.WorkingSet64
                peakWorkingSetBytes = $proc.PeakWorkingSet64
                cpuSeconds = $cpuSec
                threads = $proc.Threads.Count
                handles = $proc.HandleCount
                readBytes = [int64]$c.ReadTransferCount
                writeBytes = [int64]$c.WriteTransferCount
            }
        } catch { }
    }
    return $result
}

function Get-AnonymizedAdapterCounts {
    try {
        $adapters = Get-NetAdapter -ErrorAction SilentlyContinue
        $physicalUp = 0; $vpnUp = 0; $virtualUp = 0; $totalUp = 0
        foreach ($a in $adapters) {
            if ($a.Status -ne "Up") { continue }
            $totalUp++
            $desc = "$($a.Name) $($a.InterfaceDescription)"
            if ($desc -match 'WireGuard|Tailscale|OpenVPN|TAP-|TUN|Wintun|NordLynx|ProtonVPN|Mullvad|WARP|ZeroTier') {
                $vpnUp++
            } elseif ($desc -match 'Hyper-V|vEthernet|WSL|VirtualBox|VMware|Loopback|Docker|Bluetooth') {
                $virtualUp++
            } else {
                $physicalUp++
            }
        }
        return [ordered]@{
            totalUp = $totalUp
            physicalUp = $physicalUp
            vpnUp = $vpnUp
            virtualUp = $virtualUp
        }
    } catch {
        return [ordered]@{ totalUp = -1; physicalUp = -1; vpnUp = -1; virtualUp = -1 }
    }
}

function Get-DbSnapshot {
    $names = @("octelyo.db", "octelyo-apps.db", "octelyo-budgets.db")
    $out = [ordered]@{}
    foreach ($n in $names) {
        $p = Join-Path $DataDir $n
        $wal = "$p-wal"
        $shm = "$p-shm"
        $entry = [ordered]@{ exists = (Test-Path $p); bytes = 0; walBytes = 0; shmBytes = 0; lastWriteUtc = $null }
        if ($entry.exists) {
            $fi = Get-Item $p -ErrorAction SilentlyContinue
            if ($fi) { $entry.bytes = $fi.Length; $entry.lastWriteUtc = $fi.LastWriteTimeUtc.ToString("O") }
        }
        if (Test-Path $wal) { $wfi = Get-Item $wal -ErrorAction SilentlyContinue; if ($wfi) { $entry.walBytes = $wfi.Length } }
        if (Test-Path $shm) { $sfi = Get-Item $shm -ErrorAction SilentlyContinue; if ($sfi) { $entry.shmBytes = $sfi.Length } }
        $out[$n] = $entry
    }
    return $out
}

function Send-AlertNotification([string]$title, [string]$body) {
    try {
        [Windows.UI.Notifications.ToastNotificationManager, Windows.UI.Notifications, ContentType = WindowsRuntime] | Out-Null
        [Windows.Data.Xml.Dom.XmlDocument, Windows.Data.Xml.Dom.XmlDocument, ContentType = WindowsRuntime] | Out-Null
        $safeTitle = [System.Security.SecurityElement]::Escape($title)
        $safeBody = [System.Security.SecurityElement]::Escape($body)
        $xml = New-Object Windows.Data.Xml.Dom.XmlDocument
        $xml.LoadXml("<toast><visual><binding template='ToastGeneric'><text>$safeTitle</text><text>$safeBody</text></binding></visual></toast>")
        $toast = [Windows.UI.Notifications.ToastNotification]::new($xml)
        [Windows.UI.Notifications.ToastNotificationManager]::CreateToastNotifier("{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\WindowsPowerShell\v1.0\powershell.exe").Show($toast)
    } catch { }
}

function Get-SqliteV7Snapshot([bool]$includeIntegrity = $false) {
    $dbPath = Join-Path $DataDir "octelyo.db"
    if (-not (Test-Path $dbPath)) { return $null }
    $py = Get-Command python -ErrorAction SilentlyContinue
    if (-not $py) { return $null }
    try {
        $integrityFlag = if ($includeIntegrity) { "1" } else { "0" }
        $script = @'
import json, sqlite3, sys, time
db = sys.argv[1].replace("\\", "/")
chk = sys.argv[2] == "1"
con = sqlite3.connect(f"file:{db}?mode=ro", uri=True, timeout=5)
try:
    out = {}
    out["userVersion"] = con.execute("PRAGMA user_version").fetchone()[0]
    out["pageCount"] = con.execute("PRAGMA page_count").fetchone()[0]
    out["freelistCount"] = con.execute("PRAGMA freelist_count").fetchone()[0]
    out["pageSize"] = con.execute("PRAGMA page_size").fetchone()[0]
    row = con.execute("SELECT COUNT(*), MAX(minute_epoch) FROM traffic_minute").fetchone()
    out["trafficMinuteRows"] = row[0] or 0
    out["lastMinuteEpoch"] = row[1]
    out["lastMinuteAgeSec"] = round(time.time() - row[1], 1) if row[1] else None
    try:
        z = con.execute("SELECT COUNT(*), COALESCE(SUM(interval_count), 0), MAX(end_minute_epoch) FROM traffic_zero_span").fetchone()
        out["zeroSpanRows"] = z[0] or 0
        out["zeroIntervalsCovered"] = z[1] or 0
        out["lastZeroEndEpoch"] = z[2]
    except Exception:
        out["zeroSpanRows"] = None
    try:
        out["archiveDayRows"] = con.execute("SELECT COUNT(*) FROM traffic_archive_day").fetchone()[0]
    except Exception:
        out["archiveDayRows"] = None
    if chk:
        out["integrity"] = con.execute("PRAGMA integrity_check").fetchone()[0]
    print(json.dumps(out))
finally:
    con.close()
'@
        $raw = & $py.Source -c $script $dbPath $integrityFlag 2>$null
        if ($LASTEXITCODE -eq 0 -and -not [string]::IsNullOrWhiteSpace($raw)) {
            return ($raw | ConvertFrom-Json)
        }
    } catch { }
    return $null
}

function Scan-CollectorLog([string]$logPath, [ref]$lastLength) {
    $res = [ordered]@{ errorCount = 0; maintenanceCount = 0 }
    if (-not (Test-Path $logPath)) { return $res }
    try {
        $fi = Get-Item $logPath
        if ($fi.Length -lt $lastLength.Value) {
            # Log rotated
            $lastLength.Value = 0
        }
        if ($fi.Length -eq $lastLength.Value) { return $res }
        $fs = [System.IO.File]::Open($logPath, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]::ReadWrite)
        try {
            $null = $fs.Seek($lastLength.Value, [System.IO.SeekOrigin]::Begin)
            $sr = New-Object System.IO.StreamReader($fs)
            $newText = $sr.ReadToEnd()
            $lastLength.Value = $fs.Position
        } finally {
            $fs.Dispose()
        }
        $res.errorCount = [regex]::Matches($newText, '(?i)\b(error|failed|exception|crash|corrupt|fatal|unhandled)\b').Count
        $res.maintenanceCount = [regex]::Matches($newText, '(?i)maintenance wal=').Count
        return $res
    } catch {
        return $res
    }
}

# Initialize or resume metadata/state
$nowUtc = [DateTimeOffset]::UtcNow
$state = $null
if (Test-Path $stateFile) {
    try { $state = Get-Content $stateFile -Raw | ConvertFrom-Json } catch { $state = $null }
}

if (-not $state) {
    $runId = "m8-" + $nowUtc.ToString("yyyyMMdd-HHmmss") + "-" + ([guid]::NewGuid().ToString("N").Substring(0, 8))
    $gitCommit = "unknown"
    $subCommit = "unknown"
    try {
        $repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..\..")
        $gitCommit = (git -C $repoRoot rev-parse HEAD 2>$null).Trim()
        $subCommit = (git -C $repoRoot submodule status 2>$null).Trim()
    } catch { }

    $meta = [ordered]@{
        runId = $runId
        version = Get-OctelyoVersionFromExe $appExe
        collectorVersion = Get-OctelyoVersionFromExe $collectorExe
        gitCommit = $gitCommit
        submoduleStatus = $subCommit
        architecture = [System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString()
        osDescription = [System.Runtime.InteropServices.RuntimeInformation]::OSDescription
        installDir = $normalizedInstall
        dataDir = $DataDir
        collectorSha256 = Get-FileSha256 $collectorExe
        appSha256 = Get-FileSha256 $appExe
        startUtc = $nowUtc.ToString("O")
        targetEffectiveHours = $TargetEffectiveHours
        sampleIntervalSeconds = $SampleIntervalSeconds
        dbSampleEveryNSamples = $DbSampleEveryNSamples
        privacyGuarantee = "No URLs, DNS, remote IPs, traffic payloads, general app lists, window titles, keystrokes, screenshots, or private command lines are recorded."
        networkPortsOpened = 0
    }
    [System.IO.File]::WriteAllText($metaFile, ($meta | ConvertTo-Json -Depth 5), (New-Object System.Text.UTF8Encoding($false)))

    $state = [pscustomobject]@{
        runId = $runId
        startUtc = $nowUtc.ToString("O")
        lastSampleUtc = $null
        lastEventCheckUtc = $nowUtc.ToString("O")
        lastCollectorPid = $null
        lastCollectorStartUtc = $null
        lastCollectorCpu = $null
        lastGuiPid = $null
        lastGuiCpu = $null
        lastWidgetPid = $null
        lastWidgetCpu = $null
        lastLogOffset = 0
        monitoredSeconds = 0.0
        collectorActiveSeconds = 0.0
        guiActiveSeconds = 0.0
        widgetActiveSeconds = 0.0
        gapSeconds = 0.0
        samplesCount = 0
        anomaliesCount = 0
        collectorRestarts = 0
        collectorDisappearances = 0
        lastAdapterKey = ""
        maintenanceRuns = 0
        lastMaintenanceUtc = $null
        lastIntegrityCheckUtc = $null
        alertActive = $false
        completed = $false
    }
    Write-Event "monitor_started" "info" "Autonomous M8 endurance monitor started." @{ runId = $runId; pid = $PID }
} else {
    if ($null -eq $state.PSObject.Properties["maintenanceRuns"]) { $state | Add-Member -NotePropertyName maintenanceRuns -NotePropertyValue 0 }
    if ($null -eq $state.PSObject.Properties["lastMaintenanceUtc"]) { $state | Add-Member -NotePropertyName lastMaintenanceUtc -NotePropertyValue $null }
    if ($null -eq $state.PSObject.Properties["lastIntegrityCheckUtc"]) { $state | Add-Member -NotePropertyName lastIntegrityCheckUtc -NotePropertyValue $null }
    if ($null -eq $state.PSObject.Properties["alertActive"]) { $state | Add-Member -NotePropertyName alertActive -NotePropertyValue $false }
    Write-Event "monitor_resumed" "info" "Autonomous M8 endurance monitor resumed after interruption/reboot." @{ runId = $state.runId; pid = $PID }
}

$logicalCpus = [Math]::Max(1, [Environment]::ProcessorCount)
$iter = 0
$gapThresholdSec = [Math]::Max(180, $SampleIntervalSeconds * 3)
$lastEventLogPoll = [DateTimeOffset]::UtcNow
$alertFile = Join-Path $OutputDir "ALERT.txt"

# Record initial DB snapshot immediately (including read-only integrity check)
$initialDb = Get-DbSnapshot
$initialV7 = Get-SqliteV7Snapshot -includeIntegrity $true
$state.lastIntegrityCheckUtc = [DateTimeOffset]::UtcNow.ToString("O")
Append-JsonLine $dbSamplesFile ([ordered]@{
    utc = [DateTimeOffset]::UtcNow.ToString("O")
    kind = "initial_or_resume"
    dbs = $initialDb
    sqliteV7 = $initialV7
    adapters = Get-AnonymizedAdapterCounts
})

try {
    while ($true) {
        if (Test-Path $stopFile) {
            Write-Event "monitor_stopped" "info" "Stop signal received; exiting cleanly."
            break
        }

        $sampleUtc = [DateTimeOffset]::UtcNow
        $deltaSec = $null
        $isGap = $false

        if ($state.lastSampleUtc) {
            $prevUtc = [DateTimeOffset]::Parse($state.lastSampleUtc)
            $deltaSec = ($sampleUtc - $prevUtc).TotalSeconds
            if ($deltaSec -lt 0) {
                Write-Event "clock_jump_backward" "warning" "System clock moved backward." @{ deltaSec = [Math]::Round($deltaSec, 2) }
                $state.anomaliesCount++
                $deltaSec = $null
            } elseif ($deltaSec -gt $gapThresholdSec) {
                $isGap = $true
                $state.gapSeconds += $deltaSec
                Write-Event "gap_detected" "info" "Monitoring gap detected (sleep, hibernation, shutdown, or monitor pause)." @{ gapSeconds = [Math]::Round($deltaSec, 1) }
            } else {
                $state.monitoredSeconds += $deltaSec
            }
        }

        $procs = Get-OctelyoProcesses

        # Compute interval CPU % safely (only when same PID & non-gap)
        $colCpuPct = $null; $guiCpuPct = $null; $widCpuPct = $null
        if ($procs.collector) {
            if (-not $isGap -and $deltaSec -and $deltaSec -gt 0 -and $state.lastCollectorPid -eq $procs.collector.pid -and $null -ne $state.lastCollectorCpu) {
                $dCpu = $procs.collector.cpuSeconds - [double]$state.lastCollectorCpu
                if ($dCpu -ge 0) { $colCpuPct = [Math]::Round(($dCpu / ($deltaSec * $logicalCpus)) * 100.0, 4) }
                $state.collectorActiveSeconds += $deltaSec
            } elseif ($state.lastCollectorPid -and $state.lastCollectorPid -ne $procs.collector.pid) {
                $state.collectorRestarts++
                Write-Event "collector_restarted" "warning" "Collector PID changed." @{ oldPid = $state.lastCollectorPid; newPid = $procs.collector.pid }
            }
            if ($state.alertActive) {
                $state.alertActive = $false
                if (Test-Path $alertFile) { Remove-Item -Force $alertFile -ErrorAction SilentlyContinue }
                Write-Event "collector_recovered" "info" "Collector is running again." @{ pid = $procs.collector.pid }
            }
            $state.lastCollectorPid = $procs.collector.pid
            $state.lastCollectorStartUtc = $procs.collector.startUtc
            $state.lastCollectorCpu = $procs.collector.cpuSeconds
        } else {
            if ($state.lastCollectorPid) {
                $state.collectorDisappearances++
                $state.anomaliesCount++
                Write-Event "collector_absent" "warning" "Collector process not running during sample." @{ previousPid = $state.lastCollectorPid }
            }
            if (-not $state.alertActive) {
                $state.alertActive = $true
                $alertMsg = "ALERT ($($sampleUtc.ToString('O'))): octelyo-collector.exe is NOT running (previous PID: $($state.lastCollectorPid))."
                [System.IO.File]::WriteAllText($alertFile, $alertMsg, (New-Object System.Text.UTF8Encoding($false)))
                Send-AlertNotification "Octelyo Endurance Monitor" "Le collecteur Octelyo s'est arrêté pendant la qualification 48h."
            }
            $state.lastCollectorPid = $null
            $state.lastCollectorCpu = $null
        }

        if ($procs.gui) {
            if (-not $isGap -and $deltaSec -and $deltaSec -gt 0 -and $state.lastGuiPid -eq $procs.gui.pid -and $null -ne $state.lastGuiCpu) {
                $dCpu = $procs.gui.cpuSeconds - [double]$state.lastGuiCpu
                if ($dCpu -ge 0) { $guiCpuPct = [Math]::Round(($dCpu / ($deltaSec * $logicalCpus)) * 100.0, 4) }
                $state.guiActiveSeconds += $deltaSec
            }
            $state.lastGuiPid = $procs.gui.pid
            $state.lastGuiCpu = $procs.gui.cpuSeconds
        } else {
            $state.lastGuiPid = $null
            $state.lastGuiCpu = $null
        }

        if ($procs.widget) {
            if (-not $isGap -and $deltaSec -and $deltaSec -gt 0 -and $state.lastWidgetPid -eq $procs.widget.pid -and $null -ne $state.lastWidgetCpu) {
                $dCpu = $procs.widget.cpuSeconds - [double]$state.lastWidgetCpu
                if ($dCpu -ge 0) { $widCpuPct = [Math]::Round(($dCpu / ($deltaSec * $logicalCpus)) * 100.0, 4) }
                $state.widgetActiveSeconds += $deltaSec
            }
            $state.lastWidgetPid = $procs.widget.pid
            $state.lastWidgetCpu = $procs.widget.cpuSeconds
        } else {
            $state.lastWidgetPid = $null
            $state.lastWidgetCpu = $null
        }

        # Check new error/maintenance counts in collector.log (counts only, zero private content)
        $logOffsetRef = [ref][int64]$state.lastLogOffset
        $logScan = Scan-CollectorLog $collectorLogPath $logOffsetRef
        $state.lastLogOffset = $logOffsetRef.Value
        $newLogErrors = $logScan.errorCount
        if ($newLogErrors -gt 0) {
            $state.anomaliesCount += $newLogErrors
            Write-Event "collector_log_errors" "warning" "New error/warning keyword(s) detected in collector.log." @{ count = $newLogErrors }
        }
        if ($logScan.maintenanceCount -gt 0) {
            $state.maintenanceRuns = [int]$state.maintenanceRuns + $logScan.maintenanceCount
            $state.lastMaintenanceUtc = $sampleUtc.ToString("O")
            Write-Event "daily_maintenance_observed" "info" "Daily SQLite maintenance logged by collector." @{ count = $logScan.maintenanceCount; totalRuns = $state.maintenanceRuns }
        }

        # Self measurement
        $selfProc = Get-Process -Id $PID -ErrorAction SilentlyContinue
        $selfPriv = if ($selfProc) { $selfProc.PrivateMemorySize64 } else { 0 }
        $selfCpu = if ($selfProc) { [Math]::Round($selfProc.TotalProcessorTime.TotalSeconds, 3) } else { 0 }

        # Append sample
        $sample = [ordered]@{
            utc = $sampleUtc.ToString("O")
            isGap = $isGap
            deltaSec = if ($null -ne $deltaSec) { [Math]::Round($deltaSec, 2) } else { $null }
            collector = $procs.collector
            collectorCpuPct = $colCpuPct
            gui = $procs.gui
            guiCpuPct = $guiCpuPct
            widget = $procs.widget
            widgetCpuPct = $widCpuPct
            collectorLogErrors = $newLogErrors
            selfPrivateBytes = $selfPriv
            selfCpuSeconds = $selfCpu
        }
        Append-JsonLine $samplesFile $sample
        $state.samplesCount++
        $state.lastSampleUtc = $sampleUtc.ToString("O")

        # Periodic DB sizes + SQLite v7 telemetry + anonymized adapter counts
        if (($state.samplesCount % $DbSampleEveryNSamples) -eq 0) {
            $adapters = Get-AnonymizedAdapterCounts
            $aKey = "$($adapters.physicalUp)-$($adapters.vpnUp)-$($adapters.virtualUp)"
            if ($state.lastAdapterKey -and $state.lastAdapterKey -ne $aKey) {
                Write-Event "adapter_state_changed" "info" "Anonymized active adapter counts changed." $adapters
            }
            $state.lastAdapterKey = $aKey
            $runIntegrity = $false
            if (-not $state.lastIntegrityCheckUtc -or ($sampleUtc - [DateTimeOffset]::Parse($state.lastIntegrityCheckUtc)).TotalHours -ge 6) {
                $runIntegrity = $true
                $state.lastIntegrityCheckUtc = $sampleUtc.ToString("O")
            }
            $v7 = Get-SqliteV7Snapshot -includeIntegrity $runIntegrity
            if ($v7 -and $v7.integrity -and $v7.integrity -ne "ok") {
                $state.anomaliesCount++
                Write-Event "sqlite_integrity_error" "critical" "SQLite integrity_check failed!" @{ integrity = $v7.integrity }
                Send-AlertNotification "Octelyo Endurance Monitor" "Alerte SQLite: integrity_check != ok."
            }
            if ($v7 -and $null -ne $v7.lastMinuteAgeSec -and $v7.lastMinuteAgeSec -gt 300 -and $procs.collector -and -not $isGap) {
                $state.anomaliesCount++
                Write-Event "collector_stalled" "warning" "Collector running but latest traffic_minute is stale." @{ ageSec = $v7.lastMinuteAgeSec }
            }
            Append-JsonLine $dbSamplesFile ([ordered]@{
                utc = $sampleUtc.ToString("O")
                kind = "periodic"
                dbs = Get-DbSnapshot
                sqliteV7 = $v7
                adapters = $adapters
            })
        }

        # Poll Windows Application Error / .NET Runtime events filtered ONLY to Octelyo executables every 10 min
        if (($sampleUtc - $lastEventLogPoll).TotalMinutes -ge 10) {
            $lastEventLogPoll = $sampleUtc
            try {
                $since = [DateTimeOffset]::Parse($state.lastEventCheckUtc).LocalDateTime
                $appErrors = Get-WinEvent -FilterHashtable @{ LogName = 'Application'; Id = 1000, 1026; StartTime = $since } -ErrorAction SilentlyContinue |
                    Where-Object { $_.Message -match 'Octelyo\.exe|octelyo-collector\.exe' }
                foreach ($e in $appErrors) {
                    $state.anomaliesCount++
                    Write-Event "windows_crash_event" "critical" "Windows Application/Runtime error event for Octelyo." @{ eventId = $e.Id; timeCreatedUtc = $e.TimeCreated.ToUniversalTime().ToString("O") }
                }
                $state.lastEventCheckUtc = $sampleUtc.ToString("O")
            } catch { }
        }

        # Compute elapsed/remaining summaries
        $startUtcDt = [DateTimeOffset]::Parse($state.startUtc)
        $calendarHours = [Math]::Round(($sampleUtc - $startUtcDt).TotalHours, 3)
        $monitoredHours = [Math]::Round($state.monitoredSeconds / 3600.0, 3)
        $collectorHours = [Math]::Round($state.collectorActiveSeconds / 3600.0, 3)
        $guiHours = [Math]::Round($state.guiActiveSeconds / 3600.0, 3)
        $widgetHours = [Math]::Round($state.widgetActiveSeconds / 3600.0, 3)
        $gapHours = [Math]::Round($state.gapSeconds / 3600.0, 3)
        $remainingHours = [Math]::Round([Math]::Max(0, $TargetEffectiveHours - $collectorHours), 3)

        $done = ($collectorHours -ge $TargetEffectiveHours)
        $state.completed = $done

        $statusObj = [ordered]@{
            runId = $state.runId
            status = if ($done) { "completed" } else { "running" }
            monitorPid = $PID
            lastSampleUtc = $state.lastSampleUtc
            startUtc = $state.startUtc
            calendarElapsedHours = $calendarHours
            monitoredHours = $monitoredHours
            collectorActiveHours = $collectorHours
            guiActiveHours = $guiHours
            widgetActiveHours = $widgetHours
            gapHours = $gapHours
            estimatedRemainingHours = $remainingHours
            samplesCount = $state.samplesCount
            anomaliesCount = $state.anomaliesCount
            collectorRestarts = $state.collectorRestarts
            collectorDisappearances = $state.collectorDisappearances
            maintenanceRunsObserved = $state.maintenanceRuns
            lastMaintenanceUtc = $state.lastMaintenanceUtc
            alertActive = $state.alertActive
            collectorRunning = ($null -ne $procs.collector)
            guiRunning = ($null -ne $procs.gui)
            widgetRunning = ($null -ne $procs.widget)
            collectorPrivateMiB = if ($procs.collector) { [Math]::Round($procs.collector.privateBytes / 1MB, 2) } else { $null }
            collectorCpuPct = $colCpuPct
            guiPrivateMiB = if ($procs.gui) { [Math]::Round($procs.gui.privateBytes / 1MB, 2) } else { $null }
            widgetPrivateMiB = if ($procs.widget) { [Math]::Round($procs.widget.privateBytes / 1MB, 2) } else { $null }
            monitorPrivateMiB = [Math]::Round($selfPriv / 1MB, 2)
        }
        [System.IO.File]::WriteAllText($stateFile, ($state | ConvertTo-Json -Depth 5), (New-Object System.Text.UTF8Encoding($false)))
        [System.IO.File]::WriteAllText($statusJsonFile, ($statusObj | ConvertTo-Json -Depth 5), (New-Object System.Text.UTF8Encoding($false)))

        $statusTxt = @"
Octelyo M8 Endurance Monitor — $($statusObj.status.ToUpperInvariant())
Run ID                  : $($statusObj.runId)
Monitor PID             : $PID (self RAM: $($statusObj.monitorPrivateMiB) MiB)
Start (UTC)             : $($statusObj.startUtc)
Last sample (UTC)       : $($statusObj.lastSampleUtc)
Calendar elapsed        : $calendarHours h
Effective monitored     : $monitoredHours h
Collector active        : $collectorHours h / $TargetEffectiveHours h (remaining: $remainingHours h)
GUI active              : $guiHours h
Widget active           : $widgetHours h
Sleep/gap duration      : $gapHours h
Samples recorded        : $($statusObj.samplesCount)
Anomalies detected      : $($statusObj.anomaliesCount)
Collector restarts/gaps : $($statusObj.collectorRestarts) restarts / $($statusObj.collectorDisappearances) absences
Daily maintenance seen  : $($statusObj.maintenanceRunsObserved) (last: $($statusObj.lastMaintenanceUtc))
Alert active            : $($statusObj.alertActive)
Collector state         : $(if ($statusObj.collectorRunning) { "RUNNING ($($statusObj.collectorPrivateMiB) MiB priv, CPU $colCpuPct%)" } else { "NOT RUNNING" })
GUI state               : $(if ($statusObj.guiRunning) { "OPEN ($($statusObj.guiPrivateMiB) MiB priv)" } else { "closed" })
Widget state            : $(if ($statusObj.widgetRunning) { "OPEN ($($statusObj.widgetPrivateMiB) MiB priv)" } else { "closed" })
"@
        [System.IO.File]::WriteAllText($statusTxtFile, $statusTxt, (New-Object System.Text.UTF8Encoding($false)))

        if ($done) {
            Write-Event "target_reached" "info" "Target effective collector duration reached ($TargetEffectiveHours h)."
            break
        }

        $iter++
        if ($MaxIterations -gt 0 -and $iter -ge $MaxIterations) {
            break
        }

        # Responsive sleep in 5s chunks so stop.signal exits promptly
        $slept = 0
        while ($slept -lt $SampleIntervalSeconds) {
            if (Test-Path $stopFile) { break }
            $chunk = [Math]::Min(5, $SampleIntervalSeconds - $slept)
            Start-Sleep -Seconds $chunk
            $slept += $chunk
        }
    }
} finally {
    if (Test-Path $pidFile) {
        try {
            $cur = [int](Get-Content $pidFile -Raw).Trim()
            if ($cur -eq $PID) { Remove-Item -Force $pidFile -ErrorAction SilentlyContinue }
        } catch { }
    }
}
