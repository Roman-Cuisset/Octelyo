param(
    [ValidateSet("restore", "build", "test", "run", "collector")]
    [string]$Action = "build",
    [string]$Configuration = "Debug"
)

$ErrorActionPreference = "Stop"

switch ($Action) {
    "restore"   { dotnet restore Octelyo.slnx }
    "build"     { dotnet build Octelyo.slnx --configuration $Configuration }
    "test"      { dotnet test Octelyo.slnx --configuration $Configuration }
    "run"       { dotnet run --project src/Octelyo.App/Octelyo.App.csproj --configuration $Configuration }
    "collector" { dotnet run --project src/Octelyo.Collector/Octelyo.Collector.csproj --configuration $Configuration -- --status }
}
