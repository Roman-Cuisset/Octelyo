param(
    [string]$OutputDir = "",
    [string]$InstallDir = "$env:LOCALAPPDATA\Programs\Octelyo",
    [string]$DataDir = "$env:LOCALAPPDATA\Octelyo",
    [int]$SampleIntervalSeconds = 60,
    [int]$DbSampleEveryNSamples = 10,
    [int]$TargetEffectiveHours = 72,
    [ValidateRange(1, 3600)]
    [int]$CollectorIntervalSeconds = 60,
    [string]$TaskName = "Octelyo-M8-EnduranceMonitor",
    [switch]$RegisterScheduledTask
)

$ErrorActionPreference = "Stop"
$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..\..")
if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $OutputDir = Join-Path $repoRoot "artifacts\m8-endurance"
}
New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null

$loopScript = Join-Path $PSScriptRoot "endurance-monitor-loop.ps1"
$stopFile = Join-Path $OutputDir "stop.signal"
if (Test-Path $stopFile) { Remove-Item -Force $stopFile }

$pwshExe = (Get-Command pwsh).Source
$argList = @(
    "-NoProfile",
    "-NonInteractive",
    "-WindowStyle", "Hidden",
    "-ExecutionPolicy", "Bypass",
    "-File", "`"$loopScript`"",
    "-OutputDir", "`"$OutputDir`"",
    "-InstallDir", "`"$InstallDir`"",
    "-DataDir", "`"$DataDir`"",
    "-SampleIntervalSeconds", "$SampleIntervalSeconds",
    "-CollectorIntervalSeconds", "$CollectorIntervalSeconds",
    "-DbSampleEveryNSamples", "$DbSampleEveryNSamples",
    "-TargetEffectiveHours", "$TargetEffectiveHours"
)

if ($RegisterScheduledTask) {
    $action = New-ScheduledTaskAction -Execute $pwshExe -Argument ($argList -join " ")
    $trigger = New-ScheduledTaskTrigger -AtLogOn -User $env:USERNAME
    $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable -ExecutionTimeLimit ([TimeSpan]::Zero) -MultipleInstances IgnoreNew -RestartCount 3 -RestartInterval (New-TimeSpan -Minutes 5)
    $principal = New-ScheduledTaskPrincipal -UserId $env:USERNAME -LogonType Interactive -RunLevel Limited
    Register-ScheduledTask -TaskName $TaskName -Action $action -Trigger $trigger -Settings $settings -Principal $principal -Force | Out-Null
    Start-ScheduledTask -TaskName $TaskName
    Write-Host "Registered and started temporary user-level scheduled task: $TaskName" -ForegroundColor Green
} else {
    $proc = Start-Process -FilePath $pwshExe -ArgumentList ($argList -join " ") -WindowStyle Hidden -PassThru
    Write-Host "Started detached endurance monitor process PID=$($proc.Id)" -ForegroundColor Green
}

Write-Host "Output directory: $OutputDir" -ForegroundColor Cyan
Write-Host "Use scripts\qualification\endurance-status.ps1 to check progress." -ForegroundColor Cyan
