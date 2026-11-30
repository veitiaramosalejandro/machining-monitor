$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot '../MA/Playback_Analyzer.ps1')
$tokens=$null;$errors=$null
$ast=[Management.Automation.Language.Parser]::ParseFile((Join-Path $PSScriptRoot '../MA/Events.ps1'),[ref]$tokens,[ref]$errors)
if($errors.Count){throw ($errors|Out-String)}
$fn=$ast.Find({param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq 'Switch-QualityPause'},$true)
. ([scriptblock]::Create($fn.Extent.Text))
Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
public class DelayClient {
 public bool Ready=true,PrepareReady=true,NeedsResync=false,Started=true,HasAcknowledgement=true;
 public string Failure="";public int Finals;public int Stops,PendingCount;public bool Admit=true;
 public List<string> Packets=new List<string>();
 public void CompleteAnalysis(Guid machine,Guid id,string body){Finals++;Packets.Add(body);}
 public bool HasStarted(Guid id){return Started;}
 public bool SendPacket(Guid id,string body){if(!Admit)return false;Packets.Add(body);return true;}
 public void StopAnalysis(Guid m,Guid s){Stops++;}
 public void ClearResync(){NeedsResync=false;}
 public void RefreshPreparation(){}
}
public class DelayClock {public bool Ready=true,Paused;public bool SetPaused(bool p,int t){Paused=p;return true;}}
public class DelayCapture {public bool CaptureReady=true;public int Process=42;public void SetProcess(int id){Process=id;}}
public class DelayAuth {public int Calls,Renewals;public DateTime Expires;public void RenewToken(string u,string t,DateTime e){Renewals++;Expires=e;}public void SetToken(string u,string t,DateTime e){Calls++;Expires=e;}}
'@
function Get-ApplicationBroadcast{return $script:broadcast}
function Prepare-PlaybackAnalyzer{}
function Write-QualityDiagnostic{param($State,$Text)}
function Update-QualityLabel{param($State)}
function Get-QualityPosition{param($State)return 10.0}
function Read-RecordingContexts{param($Folder)return @(@{context=@{Notes='test'}})}
function Get-ProjectedRecordingContextAt{param($Entries,$Items,$Position)return @{context=$Entries[0].context}}
$client=New-Object DelayClient;$auth=New-Object DelayAuth;$capture=New-Object DelayCapture
$id=[guid]::NewGuid();$machine=[guid]::NewGuid();$token='a'*43
$script:broadcast=@{AnalyzerMachineId=$machine;Config=@{Enabled=$true;AnalyzerEnabled=$true;ServiceApiKey='test';AnalyzerHost='localhost';AnalyzerPort=5001};
 AnalyzerClient=$client;AnalysisId=$id;AnalysisUnavailable='';AnalysisFault='';AnalysisArmed=$false;AnalysisHolding=$false;AnalysisResumeWithoutHold=$false;
 RevokeAudio=$false;AnalyzerEndpoint='https://localhost:5001';AnalysisSequence=1L;AnalysisPosition=10.0;AnalysisEvents=@{};AnalysisLastSent=[datetime]::MinValue;
 AnalysisContexts=@(Read-RecordingContexts 'unused');AnalysisExecution='recorded';Player=@{Id=42};Session=@{Capture=$capture;Auth=$auth;Token=$token;TokenUser='session_test';TokenExpires=[datetime]::UtcNow.AddDays(3)}}
$state=@{Paused=$false;Ended=$false;Clock=(New-Object DelayClock);Seeking=$false;PendingSeek=$null;Items=@();Split=@{Folder='unused'};NativeMpv=$true}
function Assert-Preserved($Label){
 if($state.Paused -or $client.Stops -ne 0 -or $broadcast.RevokeAudio -or $broadcast.AnalysisId -ne $id -or $broadcast.Session.Token -cne $token -or $capture.Process -ne 42){throw $Label}
}
$client.PendingCount=1
1..30|ForEach-Object{Update-AnalyzerPlayback $state}
Assert-Preserved 'Backlog paused playback or revoked audio.'
if($client.Packets.Count -or $broadcast.AnalysisSequence -ne 1){throw 'Backpressure advanced the event cursor.'}
$client.PendingCount=0;$client.Admit=$false;Update-AnalyzerPlayback $state
if($broadcast.AnalysisSequence -ne 1){throw 'Rejected admission advanced sequence.'}
$client.Admit=$true;$client.NeedsResync=$true;$client.Failure='Delayed ACK';Update-AnalyzerPlayback $state
Assert-Preserved 'Resync revoked audio or paused playback.'
$client.Ready=$false;$client.PrepareReady=$false;$client.Failure='Sem ligação ao Analyzer (HTTP 503).'
Update-AnalyzerPlayback $state;Assert-Preserved 'HTTP 503 revoked audio or paused playback.'
$state.Paused=$true
Switch-QualityPause $state
if($state.Paused){throw 'User resume waited for Analyzer.'}
$client.Ready=$true;$client.PrepareReady=$true;$client.Failure='';$broadcast.AnalysisLastSent=[datetime]::MinValue
Update-AnalyzerPlayback $state;Update-AnalyzerPlayback $state
Assert-Preserved 'Recovery replaced the session.'
Switch-QualityPause $state
$broadcast.AnalysisLastSent=[datetime]::MinValue;Update-AnalyzerPlayback $state
if(-not $state.Paused -or $client.Stops){throw 'Manual pause was not respected.'}
$broadcast.AnalysisId=[guid]::Empty;$broadcast.AnalysisArmed=$true;$broadcast.AnalysisHolding=$true
$client.Ready=$false;$client.PrepareReady=$false;$client.Failure='Sem ligação ao Analyzer (HTTP 503).'
Update-AnalyzerPlayback $state
if($state.Paused -or $broadcast.AnalysisHolding){throw 'Initial hold blocked playback while offline.'}
$before=[datetime]::UtcNow;New-PlaybackAudioToken $broadcast.Session
if(($auth.Expires-$before).TotalDays -lt 2.999 -or ($auth.Expires-$before).TotalDays -gt 3.001){throw 'Audio validity is not three days.'}
$previousToken=$broadcast.Session.Token;$previousUser=$broadcast.Session.TokenUser
$broadcast.Session.TokenExpires=[datetime]::UtcNow.AddDays(1)
Renew-PlaybackAudioToken $broadcast.Session
if($auth.Renewals -ne 1 -or $broadcast.Session.Token -cne $previousToken -or $broadcast.Session.TokenUser -ne $previousUser -or ($broadcast.Session.TokenExpires-[datetime]::UtcNow).TotalDays -lt 2.999){throw 'Renewal changed/revoked credentials or did not extend three days.'}
'PASS: automatic renewal preserves identity; backpressure, rejected admission, resync, HTTP 503, recovery, manual pause/resume, offline startup, three-day validity.'

# A new playback session advertises its effective session endpoint, then pins it.
$broadcast.Config.Address='127.0.0.1';$broadcast.Config.Port=8556
$broadcast.AnalyzerMachineId=$machine
$broadcast.AnalysisUnavailable='';$broadcast.AnalysisId=[guid]::Empty;$broadcast.AnalysisLastSent=[datetime]::MinValue
$client.Ready=$true;$client.PrepareReady=$true;$client.Failure='';$state.Paused=$false
Update-AnalyzerPlayback $state
$sent=$client.Packets[$client.Packets.Count-1]|ConvertFrom-Json
if($sent.audioUrl -ne 'rtsp://127.0.0.1:8556/audio' -or [guid]$sent.machineId -ne $broadcast.AnalyzerMachineId){throw 'New session did not advertise its own audio URL and machine identity.'}
$broadcast.Config.Port=8557;$broadcast.AnalysisLastSent=[datetime]::MinValue
Update-AnalyzerPlayback $state
$sent=$client.Packets[$client.Packets.Count-1]|ConvertFrom-Json
if($sent.audioUrl -ne 'rtsp://127.0.0.1:8556/audio'){throw 'Active playback silently switched its audio endpoint.'}
'PASS: effective session audio URL is sent automatically and remains pinned to the recording session.'

# EOF must flush its final context and events before the client's ordered stop.
$state.Duration=12.0;$state.Ended=$true;$state.Items=@(@{id='at-end';timestamp_seconds=12.0;occurrence='MachineStateChanged';value=1})
Update-AnalyzerPlayback $state
$final=$client.Packets[$client.Packets.Count-1]|ConvertFrom-Json
if($client.Finals -ne 1 -or $final.positionSeconds -ne 12 -or @($final.events).Count -ne 1 -or $final.events[0].id -ne 'at-end'){throw 'EOF discarded final timeline data or stopped before its final packet.'}
Update-AnalyzerPlayback $state
if($client.Finals -ne 1){throw 'EOF queued duplicate final packets.'}
'PASS: EOF queues the end-position context and events exactly once ahead of stop.'

# Closing at EOF can precede the timer callback; cleanup must use the same flush path.
$t=$null;$e=$null
$ast=[Management.Automation.Language.Parser]::ParseFile((Join-Path $PSScriptRoot '../MA/Playback_Broadcast.ps1'),[ref]$t,[ref]$e)
if($e.Count){throw ($e|Out-String)}
$fn=$ast.Find({param($n)$n -is [Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq 'Stop-PlaybackBroadcast'},$true)
. ([scriptblock]::Create($fn.Extent.Text))
$broadcast.AnalysisId=[guid]::NewGuid();$broadcast.PlaybackState=$state
Stop-PlaybackBroadcast $state
if($client.Finals -ne 2){throw 'EOF cleanup discarded the final packet before the next timer callback.'}
'PASS: playback cleanup flushes EOF even when it precedes the next timer tick.'

# The paused position is the start boundary, not the first later running sample.
$broadcast.AnalysisId=[guid]::Empty;$broadcast.AnalysisRequestedPosition=$null;$broadcast.RevokeAudio=$false;$broadcast.Player=@{Id=42}
$state.Ended=$false;$state.Paused=$true;$state.Items=@(@{id='at-zero';timestamp_seconds=0.0;occurrence='QualityClassificationChanged';value=3})
$script:testPosition=0.0
function Get-QualityPosition{param($State)return $script:testPosition}
Update-AnalyzerPlayback $state
$state.Paused=$false;$script:testPosition=0.035;$broadcast.AnalysisLastSent=[datetime]::MinValue
Update-AnalyzerPlayback $state
$firstPacket=$client.Packets[$client.Packets.Count-1]|ConvertFrom-Json
if(-not @($firstPacket.events|Where-Object id -eq 'at-zero').Count){throw 'First running sample discarded the event at second zero.'}
'PASS: first playback packet preserves second-zero events after paused startup.'
