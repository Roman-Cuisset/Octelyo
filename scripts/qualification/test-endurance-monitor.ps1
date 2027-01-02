param()

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'endurance-common.ps1')

function Assert-Equal($actual, $expected, [string]$scenario) {
    if ($actual -ne $expected) { throw "${scenario}: expected $expected, got $actual" }
}

$now = [DateTimeOffset]::Parse('2026-12-31T20:00:00Z')
$starting = @{ startUtc = $now.AddSeconds(-40).ToString('O') }
$collector = @{ startUtc = $now.AddHours(-2).ToString('O') }
$reading = @{ observation = @{ id = 1; epochMs = $now.AddSeconds(-20).ToUnixTimeMilliseconds(); noActive = 0; measured = 3; zero = 1 } }

$previousCulture = [Threading.Thread]::CurrentThread.CurrentCulture
try {
    foreach ($culture in 'fr-FR','en-US','ru-RU') {
        [Threading.Thread]::CurrentThread.CurrentCulture = [Globalization.CultureInfo]::GetCultureInfo($culture)
        $json = '{"lastSampleUtc":"2026-12-31T23:00:00+03:00"}'
        $legacy = $json | ConvertFrom-Json
        $current = $json | ConvertFrom-Json -DateKind String
        Assert-Equal (ConvertTo-EnduranceUtc $legacy.lastSampleUtc) $now "legacy $culture"
        Assert-Equal (ConvertTo-EnduranceUtc $current.lastSampleUtc) $now "filled offset $culture"
        Assert-Equal (ConvertTo-EnduranceUtc $now.UtcDateTime) $now "DateTime $culture"
        Assert-Equal (ConvertTo-EnduranceUtc $now.ToOffset([TimeSpan]::FromHours(-8))) $now "zone change $culture"
    }
} finally {
    [Threading.Thread]::CurrentThread.CurrentCulture = $previousCulture
}

Assert-Equal (Get-EnduranceCollectionHealth $collector $reading $now $false 300) 'collecting_traffic' 'positive'
$reading.observation.zero = 3
Assert-Equal (Get-EnduranceCollectionHealth $collector $reading $now $false 300) 'collecting_zero' 'zero with no positive samples'
$reading.observation.noActive = 1
Assert-Equal (Get-EnduranceCollectionHealth $collector $reading $now $false 300) 'interfaces_disconnected' 'disconnected'
Assert-Equal (Get-EnduranceCollectionHealth $collector $reading $now.AddMinutes(6) $false 300) 'collector_stalled' 'live PID with stale observation'
Assert-Equal (Get-EnduranceCollectionHealth $null $reading $now $false 300) 'collector_absent' 'collector stopped'
Assert-Equal (Get-EnduranceCollectionHealth $collector $null $now $false 300) 'database_unavailable' 'database inaccessible'
Assert-Equal (Get-EnduranceCollectionHealth $starting @{} $now $false 300) 'collector_starting' 'startup without observations'
Assert-Equal (Get-EnduranceCollectionHealth $collector @{} $now $false 300) 'collector_stalled' 'collector never recorded'
Assert-Equal (Get-EnduranceCollectionHealth $collector $reading $now $true 300) 'monitor_resumed' 'resumed'
Assert-Equal (Get-EnduranceCollectionHealth $collector $reading $now.AddMinutes(-3) $false 300) 'clock_discontinuity' 'backward clock jump'

$monitor = @{ ProcessName = 'pwsh'; StartTime = $now.AddHours(-2).UtcDateTime }
$status = @{ status = 'running'; monitorStartUtc = $monitor.StartTime; lastSampleUtc = $now.AddSeconds(-50) }
Assert-Equal (Get-EnduranceMonitorStatus $status $monitor $now 60) 'running' 'fresh status'
Assert-Equal (Get-EnduranceMonitorStatus $status $monitor $now.AddMinutes(5) 60) 'stale' 'frozen state'
Assert-Equal (Get-EnduranceMonitorStatus $status $null $now 60) 'interrupted' 'monitor stopped'
$monitor.StartTime = $now.UtcDateTime
Assert-Equal (Get-EnduranceMonitorStatus $status $monitor $now 60) 'interrupted' 'PID reuse'

$source = Join-Path $PSScriptRoot 'endurance-sqlite.py'
@'
from contextlib import closing
from pathlib import Path
import runpy
import sqlite3
import sys
from tempfile import TemporaryDirectory

snapshot = runpy.run_path(sys.argv[1])["snapshot"]
with TemporaryDirectory() as directory:
    db = Path(directory) / "zero # samples.db"
    with closing(sqlite3.connect(db)) as connection:
        connection.executescript("""
            PRAGMA user_version=7;
            CREATE TABLE collection_sample(id INTEGER PRIMARY KEY, captured_epoch_ms INTEGER,
                measured_intervals INTEGER, zero_intervals INTEGER, no_active_interfaces INTEGER);
            CREATE TABLE traffic_minute(minute_epoch INTEGER);
            CREATE TABLE traffic_zero_span(end_minute_epoch INTEGER, interval_count INTEGER);
            CREATE TABLE traffic_archive_day(day_epoch INTEGER);
            INSERT INTO collection_sample VALUES (1, 1000000, 3, 3, 0), (2, 1060010, 3, 3, 0),
                (3, 1120030, 3, 3, 0), (4, 1480000, 0, 0, 1), (5, 1470000, 0, 0, 1),
                (6, 1530000, 0, 0, 1);
            INSERT INTO traffic_zero_span VALUES (1120, 3);
        """)
    first = snapshot(db, 1, 1000000, 60000, True, True)
    assert first["effectiveSeconds"] == 180, first
    assert first["trafficMinuteRows"] == 0 and first["zeroIntervalsCovered"] == 3
    assert first["integrity"] == "ok"
    repeated = snapshot(db, first["observation"]["id"], first["observation"]["epochMs"], 60000, False, False)
    assert repeated["effectiveSeconds"] == 0, repeated
'@ | python -B - $source
if ($LASTEXITCODE) { throw "SQLite probe regression check failed." }
Write-Host "Endurance monitor regression checks passed."
