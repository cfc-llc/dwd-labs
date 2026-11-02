param([string]$ProjectDir,[string]$EngineExe,[string]$OutDir,[string]$Shots='V1,V2,V3',[string]$States='noon,rain,aurora',[ValidateSet('0','1')][string]$MeasureFps='0',[int]$Width=1920,[int]$Height=1080)
$ErrorActionPreference='Stop'
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
if(Test-Path "$OutDir\capture.json"){throw 'Use a new job id/output directory; refusing stale evidence'}
. "$PSScriptRoot\process.ps1"
$p=Start-Stage8Engine -OutDir $OutDir -FilePath $EngineExe -ArgumentList @('-batchmode','-projectPath',('"' + $ProjectDir + '"'),'-executeMethod','Stage8Setup.Capture','-logFile',('"' + "$OutDir\engine-capture.log" + '"'),'-stage8Out',('"' + $OutDir + '"'),'-stage8Shots',$Shots,'-stage8States',$States,'-stage8Fps',$MeasureFps,'-stage8Width',$Width,'-stage8Height',$Height)

if($p.ExitCode -ne 0){throw "Capture engine exited $($p.ExitCode)"}
$manifestPath=Join-Path $OutDir 'capture.json'
if(-not(Test-Path $manifestPath)){throw 'No capture.json; capture did not complete'}
$m=Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
if(@($m.missing).Count -gt 0){throw "Missing captures: $($m.missing | ConvertTo-Json -Compress)"}
Add-Type -AssemblyName System.Drawing
foreach($state in $States.Split(',')){foreach($shot in $Shots.Split(',')){
 $f=Join-Path $OutDir ($shot+'_'+$state+'.png')
 if(-not(Test-Path $f)){throw "Missing PNG: $f"}
 $im=[Drawing.Image]::FromFile($f)
 try{if($im.Width -ne $Width -or $im.Height -ne $Height){throw "Wrong PNG dimensions: $f"}}finally{$im.Dispose()}
}}
if($MeasureFps -eq '1'){
 $rows=@(Import-Csv "$OutDir\fps.csv")
 if($rows.Count -ne ($Shots.Split(',').Count*$States.Split(',').Count)){throw 'Incomplete FPS rows'}
 foreach($row in $rows){if([double]$row.avg_fps -le 0 -or [double]$row.low1_fps -le 0){throw 'Invalid FPS measurement'}}
}
Write-Output "CAPTURE PASS ($Shots; $States; ${Width}x${Height}; fps=$MeasureFps)"
