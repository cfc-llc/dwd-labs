# Process supervision for stage8 render jobs. No persistent power/security settings.
function Start-Stage8Engine {
 param([string]$FilePath,[object[]]$ArgumentList,[string]$OutDir,[string]$StdOut,[string]$StdErr,[int]$TimeoutSeconds=1200)
 if(-not ('DwdStage8Power' -as [type])){
  Add-Type -TypeDefinition 'using System; using System.Runtime.InteropServices; public static class DwdStage8Power { [DllImport("kernel32.dll")] public static extern uint SetThreadExecutionState(uint flags); }'
 }
 [void][DwdStage8Power]::SetThreadExecutionState([uint32]2147483649)
 $options=@{FilePath=$FilePath;ArgumentList=$ArgumentList;WindowStyle='Hidden';PassThru=$true}
 if($StdOut){$options.RedirectStandardOutput=$StdOut}
 if($StdErr){$options.RedirectStandardError=$StdErr}
 $process=$null
 try {
  $process=Start-Process @options
  $null=$process.Handle
  $started=[DateTime]::UtcNow
  $metadata=[ordered]@{pid=$process.Id;executable=$FilePath;started_utc=$started.ToString('o');status='running';cancel_file=(Join-Path $OutDir 'CANCEL')}
  [IO.File]::WriteAllText((Join-Path $OutDir 'engine-process.json'),($metadata|ConvertTo-Json),[Text.UTF8Encoding]::new($false))
  while(-not $process.WaitForExit(1000)){
   $reason=$null
   if(Test-Path -LiteralPath (Join-Path $OutDir 'CANCEL')){$reason='cancelled by CANCEL file'}
   elseif(([DateTime]::UtcNow-$started).TotalSeconds -gt $TimeoutSeconds){$reason="timeout after $TimeoutSeconds seconds"}
   if($reason){
    & taskkill.exe /PID $process.Id /T /F | Out-Null
    $metadata.status=$reason
    $metadata.finished_utc=[DateTime]::UtcNow.ToString('o')
    [IO.File]::WriteAllText((Join-Path $OutDir 'engine-process.json'),($metadata|ConvertTo-Json),[Text.UTF8Encoding]::new($false))
    throw $reason
   }
  }
  $process.WaitForExit()
  $metadata.status='exited'
  $metadata.exit_code=$process.ExitCode
  $metadata.finished_utc=[DateTime]::UtcNow.ToString('o')
  [IO.File]::WriteAllText((Join-Path $OutDir 'engine-process.json'),($metadata|ConvertTo-Json),[Text.UTF8Encoding]::new($false))
  return $process
 } finally {
  [void][DwdStage8Power]::SetThreadExecutionState([uint32]2147483648)
 }
}
