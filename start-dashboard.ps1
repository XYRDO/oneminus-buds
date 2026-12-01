param(
    [int]$Port = 5188,
    [switch]$Headless
)

$env:ONEMINUS_BUDS_PORT = "$Port"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
Set-Location $root

if ($Headless) {
    Write-Host "Starting OneMinus + Buds (headless) on http://127.0.0.1:$Port ..." -ForegroundColor Cyan
    dotnet run --project "$root\OneMinusBuds.csproj" -- --headless
} else {
    Write-Host "Starting OneMinus + Buds Desktop App on http://127.0.0.1:$Port ..." -ForegroundColor Cyan
    dotnet run --project "$root\OneMinusBuds.csproj"
}
