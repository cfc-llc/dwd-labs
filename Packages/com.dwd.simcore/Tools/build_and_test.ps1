param(
    [switch]$Release
)
$ErrorActionPreference = 'Stop'
$testsDir = Join-Path $PSScriptRoot '..\Tests~'
$cfg = if ($Release) { 'Release' } else { 'Debug' }
dotnet run --project $testsDir -c $cfg -- --test
if ($LASTEXITCODE -ne 0) {
    throw "SimCore tests failed with exit code $LASTEXITCODE"
}
