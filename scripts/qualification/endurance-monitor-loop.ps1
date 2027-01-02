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
    [int]$MaxIterations = 0,

    [ValidateRange(1, 3600)]
    [int]$CollectorIntervalSeconds = 60
)

$ErrorActionPreference = "Stop"
. (Join-Path $PSScriptRoot "endurance-common.ps1")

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
        if ([IO.Path]::GetDirectoryName($fullExe) -ine $normalizedInstall) { continue }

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

function Get-SqliteV7Snapshot([bool]$detailed, [bool]$includeIntegrity) {
    $dbPath = Join-Path $DataDir "octelyo.db"
    if (-not (Test-Path -LiteralPath $dbPath)) { return $null }
    try {
        $arguments = @('-B', (Join-Path $PSScriptRoot 'endurance-sqlite.py'), $dbPath,
            [long]$state.observationId, [long]$state.observationEpoch, ($CollectorIntervalSeconds * 1000),
            [int]$detailed, [int]$includeIntegrity)
        $raw = & $python.Source @arguments 2>$null
        if ($LASTEXITCODE -eq 0 -and $raw) { return ($raw | ConvertFrom-Json) }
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

try {
    $runLock = [IO.File]::Open((Join-Path $OutputDir 'monitor.lock'), 'OpenOrCreate', 'ReadWrite', 'None')
} catch [IO.IOException] {
    if (($_.Exception.HResult -band 0xffff) -notin 32,33) { throw }
    Write-Output "Another monitor holds the run lock."
    return
}
$statusObj = $null
try {
    Write-EnduranceFile $pidFile "$PID"
    $monitorStartUtc = (Get-Process -Id $PID).StartTime.ToUniversalTime().ToString('O')
    $python = Get-Command python -CommandType Application -ErrorAction Stop | Select-Object -First 1
    & $python.Source -B -c 'import sqlite3'
    if ($LASTEXITCODE -ne 0) { throw "The first Python interpreter on PATH cannot load SQLite." }

    # Initialize or resume metadata/state
    $nowUtc = [DateTimeOffset]::UtcNow
    $state = $null
    if (Test-Path $stateFile) {
        $state = Get-Content $stateFile -Raw | ConvertFrom-Json -DateKind String
        if (-not $state.runId -or -not $state.startUtc) { throw "Invalid endurance state." }
        $original = Get-Content $metaFile -Raw | ConvertFrom-Json -DateKind String
        if ($original.installDir -ine $normalizedInstall -or
            [IO.Path]::GetFullPath($original.dataDir) -ine [IO.Path]::GetFullPath($DataDir) -or
            $original.collectorSha256 -ne (Get-FileSha256 $collectorExe) -or
            $original.appSha256 -ne (Get-FileSha256 $appExe) -or
            $original.targetEffectiveHours -ne $TargetEffectiveHours -or
            $original.sampleIntervalSeconds -ne $SampleIntervalSeconds -or
            ($original.collectorIntervalSeconds -and $original.collectorIntervalSeconds -ne $CollectorIntervalSeconds)) {
            throw "The run configuration or executable identity changed. Use a new output directory."
        }
        if ($state.completed) { return }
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
            collectorIntervalSeconds = $CollectorIntervalSeconds
            dbSampleEveryNSamples = $DbSampleEveryNSamples
            privacyGuarantee = "No URLs, DNS, remote IPs, traffic payloads, general app lists, window titles, keystrokes, screenshots, or private command lines are recorded."
            networkPortsOpened = 0
        }
        Write-EnduranceFile $metaFile ($meta | ConvertTo-Json -Depth 5)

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

    $defaults = @{
        observationId = 0L; observationEpoch = 0L; verifiedCollectorSeconds = 0.0
        collectionHealth = ''; collectionAlert = ''; monitorResumes = 0
    }
    foreach ($key in $defaults.Keys) {
        if (-not $state.PSObject.Properties[$key]) { $state | Add-Member -NotePropertyName $key -NotePropertyValue $defaults[$key] }
    }
    $resuming = [bool]$state.lastSampleUtc
    if ($resuming) { $state.monitorResumes++ }
    $logicalCpus = [Math]::Max(1, [Environment]::ProcessorCount)
    $iter = 0
    $gapThresholdSec = [Math]::Max(180, $SampleIntervalSeconds * 3)
    $lastEventLogPoll = [DateTimeOffset]::UtcNow
    $alertFile = Join-Path $OutputDir "ALERT.txt"

    # Record initial DB snapshot immediately (including read-only integrity check)
    $initialDb = Get-DbSnapshot
    $initialV7 = Get-SqliteV7Snapshot -detailed $true -includeIntegrity $true
    $state.lastIntegrityCheckUtc = [DateTimeOffset]::UtcNow.ToString("O")
    Append-JsonLine $dbSamplesFile ([ordered]@{
        utc = [DateTimeOffset]::UtcNow.ToString("O")
        kind = "initial_or_resume"
        dbs = $initialDb
        sqliteV7 = $initialV7
        adapters = Get-AnonymizedAdapterCounts
    })

    while ($true) {
        if (Test-Path $stopFile) {
            Write-Event "monitor_stopped" "info" "Stop signal received; exiting cleanly."
            break
        }

        $sampleUtc = [DateTimeOffset]::UtcNow
        $deltaSec = $null
        $isGap = $false

        if ($state.lastSampleUtc) {
            $prevUtc = (ConvertTo-EnduranceUtc $state.lastSampleUtc)
            $deltaSec = ($sampleUtc - $prevUtc).TotalSeconds
            if ($deltaSec -lt 0) {
                $isGap = $true
                Write-Event "clock_jump_backward" "warning" "System clock moved backward." @{ deltaSec = [Math]::Round($deltaSec, 2) }
                $state.anomaliesCount++
                $deltaSec = $null
            } elseif ($resuming -or $deltaSec -gt $gapThresholdSec) {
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
            $state.lastCollectorPid = $procs.collector.pid
            $state.lastCollectorStartUtc = $procs.collector.startUtc
            $state.lastCollectorCpu = $procs.collector.cpuSeconds
        } else {
            if ($state.lastCollectorPid) {
                $state.collectorDisappearances++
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
            selfWorkingSetBytes = if ($selfProc) { $selfProc.WorkingSet64 }
            sequence = $state.samplesCount + 1
        }
        $state.samplesCount++
        $state.lastSampleUtc = $sampleUtc.ToString("O")

        $detailed = $state.samplesCount % $DbSampleEveryNSamples -eq 0
        $runIntegrity = $detailed -and ($sampleUtc - (ConvertTo-EnduranceUtc $state.lastIntegrityCheckUtc)).TotalHours -ge 6
        $v7 = Get-SqliteV7Snapshot -detailed $detailed -includeIntegrity $runIntegrity
        $sample.sqliteObservation = if ($v7) { $v7.observation }
        $stallThreshold = [Math]::Max(300, $CollectorIntervalSeconds * 3)
        $health = Get-EnduranceCollectionHealth $procs.collector $v7 ([DateTimeOffset]::UtcNow) ($isGap -or $resuming) $stallThreshold
        $sample.collectionHealth = $health
        $advanced = $v7 -and $v7.observation -and $v7.observation.id -gt $state.observationId
        $healthy = $health -in 'collecting_traffic','collecting_zero','interfaces_disconnected','collector_waiting_for_counters'
        if ($advanced -and $healthy) { $state.verifiedCollectorSeconds += $v7.effectiveSeconds }
        if ($v7) {
            $state.observationId = if ($v7.observation) { $v7.observation.id } else { 0L }
            $state.observationEpoch = if ($v7.observation) { $v7.observation.epochMs } else { 0L }
        }
        if ($health -ne $state.collectionHealth) {
            Write-Event "collection_health_changed" "info" "Collection health changed." @{
                previous = $state.collectionHealth; current = $health; collectorPid = $procs.collector.pid
                observation = $sample.sqliteObservation; collectorLogErrors = $newLogErrors
            }
            $state.collectionHealth = $health
        }
        if (($health -in 'collector_absent','collector_stalled') -and $state.collectionAlert -ne $health) {
            $state.collectionAlert = $health
            $state.anomaliesCount++
            Write-Event $health "warning" "Collection health requires attention." @{ collectorPid = $procs.collector.pid }
            Write-EnduranceFile $alertFile "$health ($($sampleUtc.ToString('O')))"
            Send-AlertNotification "Octelyo Endurance Monitor" $health
        } elseif ($state.collectionAlert -and $advanced -and $healthy) {
            Write-Event "collector_recovered" "info" "A new committed observation confirms recovery."
            $state.collectionAlert = ''
            if (Test-Path $alertFile) { Remove-Item -LiteralPath $alertFile }
        }
        $state.alertActive = [bool]$state.collectionAlert
        $resuming = $false

        # Periodic DB sizes + SQLite v7 telemetry + anonymized adapter counts
        if (($state.samplesCount % $DbSampleEveryNSamples) -eq 0) {
            $adapters = Get-AnonymizedAdapterCounts
            $aKey = "$($adapters.physicalUp)-$($adapters.vpnUp)-$($adapters.virtualUp)"
            if ($state.lastAdapterKey -and $state.lastAdapterKey -ne $aKey) {
                Write-Event "adapter_state_changed" "info" "Anonymized active adapter counts changed." $adapters
            }
            $state.lastAdapterKey = $aKey
            if ($runIntegrity -and $v7.integrity) { $state.lastIntegrityCheckUtc = $sampleUtc.ToString("O") }
            if ($v7 -and $v7.integrity -and $v7.integrity -ne "ok") {
                $state.anomaliesCount++
                Write-Event "sqlite_integrity_error" "critical" "SQLite integrity_check failed!" @{ integrity = $v7.integrity }
                Send-AlertNotification "Octelyo Endurance Monitor" "Alerte SQLite: integrity_check != ok."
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
                $since = (ConvertTo-EnduranceUtc $state.lastEventCheckUtc).LocalDateTime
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
        $startUtcDt = (ConvertTo-EnduranceUtc $state.startUtc)
        $calendarHours = [Math]::Round(($sampleUtc - $startUtcDt).TotalHours, 3)
        $monitoredHours = [Math]::Round($state.monitoredSeconds / 3600.0, 3)
        $collectorHours = [Math]::Round($state.verifiedCollectorSeconds / 3600.0, 3)
        $guiHours = [Math]::Round($state.guiActiveSeconds / 3600.0, 3)
        $widgetHours = [Math]::Round($state.widgetActiveSeconds / 3600.0, 3)
        $gapHours = [Math]::Round($state.gapSeconds / 3600.0, 3)
        $remainingHours = [Math]::Round([Math]::Max(0.0, $TargetEffectiveHours - $state.verifiedCollectorSeconds / 3600.0), 3)

        $done = ($state.verifiedCollectorSeconds -ge $TargetEffectiveHours * 3600)
        $state.completed = $done

        $statusObj = [ordered]@{
            runId = $state.runId
            status = if ($done) { "completed" } else { "running" }
            monitorPid = $PID
            monitorStartUtc = $monitorStartUtc
            sampleIntervalSeconds = $SampleIntervalSeconds
            collectionHealth = $health
            collectorProcessHours = [Math]::Round($state.collectorActiveSeconds / 3600.0, 3)
            monitorResumes = $state.monitorResumes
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
        Write-EnduranceFile $stateFile ($state | ConvertTo-Json -Depth 5)
        Append-JsonLine $samplesFile $sample
        Write-EnduranceFile $statusJsonFile ($statusObj | ConvertTo-Json -Depth 5)

        $statusTxt = @"
Octelyo M8 Endurance Monitor — last recorded sample
Run ID                  : $($statusObj.runId)
Monitor PID             : $PID (self RAM: $($statusObj.monitorPrivateMiB) MiB)
Start (UTC)             : $($statusObj.startUtc)
Last sample (UTC)       : $($statusObj.lastSampleUtc)
Calendar elapsed        : $calendarHours h
Effective monitored     : $monitoredHours h
Verified collection     : $collectorHours h / $TargetEffectiveHours h (remaining: $remainingHours h)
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
        Write-EnduranceFile $statusTxtFile $statusTxt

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
} catch {
    Write-Event "monitor_fatal" "critical" "The monitor terminated with an exception." @{
        errorId = $_.FullyQualifiedErrorId
        type = $_.Exception.GetType().FullName
        line = $_.InvocationInfo.ScriptLineNumber
    }
    if ($statusObj) {
        $statusObj.status = 'failed'
        Write-EnduranceFile $statusJsonFile ($statusObj | ConvertTo-Json -Depth 5)
    }
    throw
} finally {
    try {
        if ($statusObj -and $statusObj.status -eq 'running') {
            $statusObj.status = 'stopped'
            Write-EnduranceFile $statusJsonFile ($statusObj | ConvertTo-Json -Depth 5)
        }
        if (Test-Path $pidFile) { Remove-Item -LiteralPath $pidFile -ErrorAction SilentlyContinue }
    } finally {
        $runLock.Dispose()
    }
}
