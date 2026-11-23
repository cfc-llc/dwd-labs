param([string]$ProjectDir,[string]$EngineExe,[string]$OutDir)
$ErrorActionPreference='Stop'
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
. "$PSScriptRoot\process.ps1"

$summary = [ordered]@{ status = 'fail'; items = @() }

# 1) Regression check: Stage 6E Play-Mode verification on SampleScene FIRST
$log6e = Join-Path $OutDir 'engine-test-6e.log'
$p6 = Start-Stage8Engine -OutDir $OutDir -FilePath $EngineExe -ArgumentList @(
    '-batchmode', '-projectPath', ('"' + $ProjectDir + '"'),
    '-executeMethod', 'RtsStage6EVerification.BatchPlay',
    '-logFile', ('"' + $log6e + '"')
)
$ok6e = ($p6.ExitCode -eq 0)
$summary.items += [ordered]@{ name = 'RtsStage6EVerification.BatchPlay'; exit_code = $p6.ExitCode; pass = $ok6e }
if (-not $ok6e) {
    $summary | ConvertTo-Json -Depth 4 | Set-Content (Join-Path $OutDir 'test-summary.json')
    throw "Stage 6E regression test failed (exit=$($p6.ExitCode))"
}

# 2) Stage 8A-1F verification SECOND (leaves Stage8Visual.unity as active open scene)
$log8f = Join-Path $OutDir 'engine-test-8f.log'
$p8 = Start-Stage8Engine -OutDir $OutDir -FilePath $EngineExe -ArgumentList @(
    '-batchmode', '-projectPath', ('"' + $ProjectDir + '"'),
    '-executeMethod', 'Stage8FVerification.BatchRun',
    '-stage8TestOut', ('"' + $OutDir + '"'),
    '-logFile', ('"' + $log8f + '"')
)
$verifyLog = Join-Path $OutDir 'stage8f-verify.log'
$hasPass = (Test-Path $verifyLog) -and ((Get-Content $verifyLog -Raw) -match 'PASS Stage8F')
$ok8f = ($p8.ExitCode -eq 0 -and $hasPass)
$summary.items += [ordered]@{ name = 'Stage8FVerification.BatchRun'; exit_code = $p8.ExitCode; pass = $ok8f }

if ($ok6e -and $ok8f) { $summary.status = 'pass' }
$summary | ConvertTo-Json -Depth 4 | Set-Content (Join-Path $OutDir 'test-summary.json')
if (-not $ok8f) {
    throw "Stage 8F verification failed (exit=$($p8.ExitCode), verifyLog=$verifyLog)"
}
Write-Output "TEST PASS (Stage 6E + Stage 8A-1F)"
