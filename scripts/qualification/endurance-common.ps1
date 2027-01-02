function ConvertTo-EnduranceUtc($value) {
    if ($value -is [DateTimeOffset]) { return $value.ToUniversalTime() }
    if ($value -is [DateTime]) { return [DateTimeOffset]::new($value).ToUniversalTime() }
    return [DateTimeOffset]::Parse([string]$value, [Globalization.CultureInfo]::InvariantCulture,
        [Globalization.DateTimeStyles]::AssumeUniversal).ToUniversalTime()
}

function Write-EnduranceFile([string]$path, [string]$content) {
    $temporary = "$path.$PID.tmp"
    [IO.File]::WriteAllText($temporary, $content, [Text.UTF8Encoding]::new($false))
    [IO.File]::Move($temporary, $path, $true)
}

function Get-EnduranceMonitorStatus($snapshot, $process, [DateTimeOffset]$now, [int]$interval) {
    if ($snapshot.status -ne 'running') { return $snapshot.status }
    if (-not $process -or $process.ProcessName -notmatch '^(pwsh|powershell)$') { return 'interrupted' }
    if ($snapshot.monitorStartUtc -and
        (ConvertTo-EnduranceUtc $snapshot.monitorStartUtc) -ne (ConvertTo-EnduranceUtc $process.StartTime)) {
        return 'interrupted'
    }
    if (-not $snapshot.lastSampleUtc) { return 'unverified' }
    $age = ($now - (ConvertTo-EnduranceUtc $snapshot.lastSampleUtc)).TotalSeconds
    if ($age -lt 0 -or $age -gt [Math]::Max(180, 3 * $interval)) { return 'stale' }
    return 'running'
}

function Get-EnduranceCollectionHealth($collector, $database, [DateTimeOffset]$now, [bool]$resumed, [int]$threshold) {
    if (-not $collector) { return 'collector_absent' }
    if ($resumed) { return 'monitor_resumed' }
    $start = if ($collector.startUtc) { ConvertTo-EnduranceUtc $collector.startUtc }
    $starting = $start -and ($now - $start).TotalSeconds -lt $threshold
    if (-not $database) { return 'database_unavailable' }
    if (-not $database.observation) { if ($starting) { return 'collector_starting' }; return 'collector_stalled' }
    $observed = [DateTimeOffset]::FromUnixTimeMilliseconds($database.observation.epochMs)
    if ($start -and $observed -lt $start -and $starting) { return 'collector_starting' }
    $age = ($now - $observed).TotalSeconds
    if ($age -lt -15) { return 'clock_discontinuity' }
    if ($age -gt $threshold) { return 'collector_stalled' }
    if ($database.observation.noActive) { return 'interfaces_disconnected' }
    if ($database.observation.measured -eq 0) { return 'collector_waiting_for_counters' }
    if ($database.observation.zero -eq $database.observation.measured) { return 'collecting_zero' }
    return 'collecting_traffic'
}
