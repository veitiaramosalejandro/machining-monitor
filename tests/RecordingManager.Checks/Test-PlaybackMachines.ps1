param([string]$SolutionRoot=(Split-Path (Split-Path $PSScriptRoot -Parent) -Parent))
$ErrorActionPreference='Stop'
$testRoot=Join-Path ([IO.Path]::GetTempPath()) ('playback-machines-'+[guid]::NewGuid().ToString('N'));[void][IO.Directory]::CreateDirectory($testRoot)
$first=[guid]::NewGuid();$second=[guid]::NewGuid()
foreach($entry in @(@('first',$first),@('second',$second))){$folder=Join-Path $testRoot $entry[0];[void][IO.Directory]::CreateDirectory($folder);@{contexts=@(@{context=@{MachineId=$entry[1].ToString()}})}|ConvertTo-Json -Depth 8|Set-Content -LiteralPath (Join-Path $folder 'contexts.json')}
function Get-ApplicationBroadcast{return $script:runtime}
function Read-RecordingContexts($Folder){return @((Get-Content -LiteralPath (Join-Path $Folder 'contexts.json') -Raw|ConvertFrom-Json).contexts)}
Add-Type -TypeDefinition @'
namespace MachiningMonitor {
 public class PlaybackAnalyzerClient:System.IDisposable {
  public System.Guid Machine; public System.Guid StoppedMachine;
  public string Failure; public bool HasAcknowledgement; public bool Ready=true; public System.Guid StartedSession;
  public bool HasStarted(System.Guid session){return session==StartedSession && session!=System.Guid.Empty;}
  public PlaybackAnalyzerClient(string endpoint,string key,string pin,System.Guid machine){Machine=machine;}
  public void StopAnalysis(System.Guid machine,System.Guid session){StoppedMachine=machine;}
  public void Dispose(){}
 }
}
'@
. (Join-Path $SolutionRoot 'MachiningMonitor.Core/Compatibility/PowerShell366/MA/Playback_Analyzer.ps1')
$script:runtime=@{Config=@{AnalyzerEnabled=$true;Enabled=$true;ServiceApiKey='test-key';AnalyzerHost='localhost';AnalyzerPort=5001;ServiceCertificateSha256=''};PlaybackState=$null;Session=$null;AnalysisId=[guid]::Empty}
$stateA=@{Split=@{Folder=(Join-Path $testRoot 'first')}};$stateB=@{Split=@{Folder=(Join-Path $testRoot 'second')}}
Prepare-PlaybackAnalyzer $stateA
if($runtime.AnalyzerClient.Machine -ne $first){throw 'First recording prepared the wrong machine.'}
$old=$runtime.AnalyzerClient;$runtime.AnalysisId=[guid]::NewGuid();$runtime.AnalysisMachineId=$first
Prepare-PlaybackAnalyzer $stateB
if($old.StoppedMachine -ne $first -or $runtime.AnalyzerClient.Machine -ne $second){throw 'Switching recordings did not stop the old machine and prepare the new one.'}
if((Get-PlaybackAnalysisMachine $stateB) -ne $second){throw 'Second recording was routed to the first configured machine.'}
$runtime.AnalysisId=[guid]::NewGuid();$runtime.AnalysisMachineId=$second;Stop-AnalyzerPlayback
if($runtime.AnalyzerClient.StoppedMachine -ne $second){throw 'Stop used the first configured machine instead of the active recording machine.'}
if((Get-PlaybackAnalysisMachine $stateB) -ne $second){throw 'A modern recording incorrectly requires a manual fallback MachineId.'}
Write-Output 'PASS: per-recording playback MachineId, safe machine switching, correctly targeted stop and recording-only machine identity.'

# Missing recording identity must never silently use another machine.
$missing=Join-Path $testRoot 'missing';[void][IO.Directory]::CreateDirectory($missing)
@{contexts=@(@{context=@{Notes='No identity'}})}|ConvertTo-Json -Depth 6|Set-Content -LiteralPath (Join-Path $missing 'contexts.json')
$rejected=$false
try{[void](Get-PlaybackAnalysisMachine @{Split=@{Folder=$missing}})}catch{if($_.Exception.Message -match 'MachineId'){$rejected=$true}else{throw}}
if(-not $rejected){throw 'Recording without a MachineId was silently routed.'}

# A previous stop ACK cannot claim that the next recording has reached the Analyzer.
function Get-QualityText($English,$Portuguese){return $Portuguese}
$runtime.PlaybackState=$stateB;$stateB.Paused=$false
$runtime.AnalyzerClient.HasAcknowledgement=$true
$runtime.AnalysisId=[guid]::Empty
if((Get-AnalyzerConnectionStatus) -match 'Pedidos confirmados'){throw 'Stop acknowledgment was reported as an active recording acknowledgment.'}
$runtime.AnalyzerClient.Failure='A chave não tem acesso a esta máquina (HTTP 403).'
foreach($paused in @($false,$true)){
    $stateB.Paused=$paused
    if((Get-PlaybackAnalysisDisplayStatus $stateB) -notmatch 'HTTP 403'){throw 'Machine authorization error is hidden in the playback controls.'}
}
$runtime.AnalyzerClient.Failure='';$stateB.Paused=$false
$runtime.AnalysisId=[guid]::NewGuid()
if((Get-PlaybackAnalysisDisplayStatus $stateB) -match 'em curso'){throw 'Queued session is reported as admitted before acknowledgment.'}
$runtime.AnalyzerClient.StartedSession=$runtime.AnalysisId
if((Get-PlaybackAnalysisDisplayStatus $stateB) -notmatch 'em curso'){throw 'Admitted recording analysis is not shown as active.'}
if((Get-AnalyzerConnectionStatus) -notmatch 'Pedidos confirmados'){throw 'Active session acknowledgment is not reported.'}
Write-Output 'PASS: active-session acknowledgments, visible 403 during playback/pause and truthful session admission status.'

# Exact names and confirmed aliases must preserve unique, authorized machine scopes.
$directory=[pscustomobject]@{machines=@($first.ToString(),$second.ToString());machineNames=[pscustomobject]@{}}
$directory.machineNames|Add-Member NoteProperty $first.ToString() 'DMG MORI - DMU 50P'
$directory.machineNames|Add-Member NoteProperty $second.ToString() 'CNC TESTE X1'
$aliases=@([pscustomobject]@{Name='DMG MORI - DMU 50';MachineId=$first.ToString()})
if((Select-RecordingMachineIdentity @('DMG MORI - DMU 50') $directory $aliases) -ne $first){throw 'Confirmed old-name alias was not resolved.'}
if((Select-RecordingMachineIdentity @('CNC TESTE X1') $directory $aliases) -ne $second){throw 'Exact current name was not resolved.'}
foreach($names in @(@('Unknown'),@('DMG MORI - DMU 50','CNC TESTE X1'))){
    $denied=$false;try{[void](Select-RecordingMachineIdentity $names $directory $aliases)}catch{$denied=$true}
    if(-not $denied){throw 'Unknown or conflicting names were silently routed.'}
}
$directory.machines=@($second.ToString())
$denied=$false;try{[void](Select-RecordingMachineIdentity @('DMG MORI - DMU 50') $directory $aliases)}catch{$denied=$true}
if(-not $denied){throw 'Alias bypassed current service machine authorization.'}
Write-Output 'PASS: legacy names, confirmed aliases, unknown/conflicting names and current service permissions.'
