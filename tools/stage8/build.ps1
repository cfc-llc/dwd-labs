param([string]$ProjectDir,[string]$EngineExe,[string]$LogFile)
$ErrorActionPreference='Stop'
New-Item -ItemType Directory -Force -Path (Split-Path $LogFile) | Out-Null
$p=Start-Process -FilePath $EngineExe -WindowStyle Hidden -ArgumentList @('-batchmode','-quit','-projectPath',('"' + $ProjectDir + '"'),'-executeMethod','Stage8Setup.Prepare','-logFile',('"' + $LogFile + '"')) -Wait -PassThru
exit $p.ExitCode
