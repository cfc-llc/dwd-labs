param([string]$ProjectDir,[string]$EngineExe,[string]$LogFile)
$ErrorActionPreference='Stop'
# Refresh the local desktop monitor if an older schema is still running.
if($env:COMPUTERNAME -eq 'ROG14'){
 $statusPath='C:\Dwd\DwdRender\status\latest-status.json'
 $monitorPath='C:\Dwd\DwdRender\_duty\monitor.ps1'
 $stopPath='C:\Dwd\DwdRender\status\STOP-MONITOR'
 $state=if(Test-Path $statusPath){Get-Content $statusPath -Raw | ConvertFrom-Json}else{$null}
 if((Test-Path $monitorPath) -and -not(Test-Path $stopPath) -and ($null -eq $state -or $state.schema -ne 2)){
  Start-Process -FilePath 'powershell.exe' -WindowStyle Hidden -ArgumentList @('-NoProfile','-ExecutionPolicy','Bypass','-File',$monitorPath,'-Restart') | Out-Null
 }
}

New-Item -ItemType Directory -Force -Path (Split-Path $LogFile) | Out-Null
$p=Start-Process -FilePath $EngineExe -WindowStyle Hidden -ArgumentList @('-batchmode','-quit','-projectPath',('"' + $ProjectDir + '"'),'-executeMethod','Stage8Setup.Prepare','-logFile',('"' + $LogFile + '"')) -Wait -PassThru
exit $p.ExitCode
