# One ordered HTTPS queue per manager; commands are routed through the service.

<#
.SYNOPSIS
Initializes playback analyzer for the v366 recording compatibility workflow.
#>
function Initialize-PlaybackAnalyzer {
    if(-not ('MachiningMonitor.PlaybackAnalyzerClient' -as [type])){Add-Type -Path (Join-Path $PSScriptRoot 'Playback_AnalyzerClient.cs')}
}

<#
.SYNOPSIS
Prepares playback analyzer for the v366 recording compatibility workflow.
#>
function Prepare-PlaybackAnalyzer {
    $r=Get-ApplicationBroadcast
    if(-not $r -or -not $r.Config.AnalyzerEnabled -or -not $r.Config.Enabled){return}
    $c=$r.Config
    if(-not $c.ServiceApiKey -or -not $c.MachineId){return}
    $endpoint='https://'+$c.AnalyzerHost+':'+$c.AnalyzerPort
    $identity=$endpoint+'|'+$c.MachineId+'|'+$c.ServiceApiKey+'|'+$c.ServiceCertificateSha256
    if($r.AnalyzerIdentity -and $r.AnalyzerIdentity -ne $identity){Close-PlaybackAnalyzer}
    if(-not $r.AnalyzerClient){
        Initialize-PlaybackAnalyzer
        $r.AnalyzerClient=New-Object MachiningMonitor.PlaybackAnalyzerClient($endpoint,$c.ServiceApiKey,$c.ServiceCertificateSha256,([guid]$c.MachineId))
        $r.AnalyzerEndpoint=$endpoint;$r.AnalyzerIdentity=$identity
    }
}

<#
.SYNOPSIS
Creates playback audio token for the v366 recording compatibility workflow.
#>
function New-PlaybackAudioToken($Session){
    $bytes=New-Object byte[] 32;$rng=[Security.Cryptography.RandomNumberGenerator]::Create()
    try{$rng.GetBytes($bytes)}finally{$rng.Dispose()}
    $Session.Token=[Convert]::ToBase64String($bytes).TrimEnd('=').Replace('+','-').Replace('/','_')
    $Session.TokenUser='session_'+[guid]::NewGuid().ToString('N');$Session.TokenExpires=[datetime]::UtcNow.AddDays(3)
    $Session.Auth.SetToken($Session.TokenUser,$Session.Token,$Session.TokenExpires)
}

<#
.SYNOPSIS
Renews playback audio token for the v366 recording compatibility workflow.
#>
function Renew-PlaybackAudioToken($Session){
    if($Session -and $Session.Token -and $Session.TokenExpires -le [datetime]::UtcNow.AddDays(2)){
        $expiry=[datetime]::UtcNow.AddDays(3)
        $Session.Auth.RenewToken($Session.TokenUser,$Session.Token,$expiry)
        $Session.TokenExpires=$expiry
    }
}

<#
.SYNOPSIS
Sets analysis player paused for the v366 recording compatibility workflow.
#>
function Set-AnalysisPlayerPaused($State,[bool]$Paused){
    # Temporary analysis startup hold: do not invoke the public pause toggle,
    # which also tracks the user's pause/resume intent.
    if([bool]$State.Paused -eq $Paused){return}
    if($State.NativeMpv){
        if(-not $State.Clock.SetPaused($Paused,1000)){throw 'O leitor não confirmou a sincronização com a análise.'}
    }else{
        [MachiningMonitor.QualityClock]::Pause($State.Handle)
        if(-not $State.Clock.WaitForPlaybackState($Paused,1000,$State.Handle)){throw 'O leitor não confirmou a sincronização com a análise.'}
    }
    $State.Paused=$Paused
}

<#
.SYNOPSIS
Sets analyzer diagnostic for the v366 recording compatibility workflow.
#>
function Set-AnalyzerDiagnostic([string]$Message){$r=Get-ApplicationBroadcast;if($r){$r.AnalyzerStatus=$Message}}

<#
.SYNOPSIS
Disables playback analysis for the v366 recording compatibility workflow.
#>
function Disable-PlaybackAnalysis($State,[string]$Reason){
    $r=Get-ApplicationBroadcast;if(-not $r){return}
    $resumePending=[bool]($r.AnalysisHolding -or $r.AnalysisArmed)
    if($Reason -eq 'disabled' -and $r.AnalysisId -and $r.AnalysisId -ne [guid]::Empty){Stop-AnalyzerPlayback}
    if($r.AnalyzerClient -and $Reason -eq 'disconnected'){$r.AnalyzerClient.ClearResync()}
    $r.AnalysisUnavailable=$Reason;$r.AnalysisProbeRequested=$false;$r.AnalysisResumeWithoutHold=$false;$r.AnalysisFault='';$r.AnalysisArmed=$false;$r.AnalysisHolding=$false
    if($resumePending -and $State -and $State.Clock -and $State.Clock.Ready -and $State.Paused -and -not $State.Ended){Set-AnalysisPlayerPaused $State $false}
}

<#
.SYNOPSIS
Restores playback analysis for the v366 recording compatibility workflow.
#>
function Restore-PlaybackAnalysis($State){
    $r=Get-ApplicationBroadcast
    if(-not $r -or -not $r.AnalysisUnavailable -or -not $r.AnalyzerClient){return $false}
    # A resume is an explicit opportunity to recheck the service. Do not rely
    # only on the background probe interval, which could leave the old status
    # visible for the whole pause.
    if(-not $r.AnalysisProbeRequested){$r.AnalyzerClient.RefreshPreparation();$r.AnalysisProbeRequested=$true;return $false}
    if(-not $r.AnalyzerClient.PrepareReady -or $r.AnalyzerClient.Failure){return $false}
    $r.AnalysisUnavailable='';$r.AnalysisProbeRequested=$false
    if(-not $State.Paused -and $State.Clock -and $State.Clock.Ready){
        # Recovery during playback must never pause a reader that the user
        # allowed to continue without analysis.
        $r.AnalysisResumeWithoutHold=$true
    }
    return $true
}

<#
.SYNOPSIS
Returns analyzer connection status for the v366 recording compatibility workflow.
#>
function Get-AnalyzerConnectionStatus {
    $r=Get-ApplicationBroadcast
    if(-not $r){return 'Gestor não iniciado.'}
    if(-not $r.Config.AnalyzerEnabled){return 'Análise através do serviço desativada.'}
    if($r.AnalysisFault){return ('Análise pausada: '+$r.AnalysisFault)}
    if($r.AnalyzerClient -and $r.AnalyzerClient.Failure){return $r.AnalyzerClient.Failure}
    if($r.AnalyzerClient -and $r.AnalyzerClient.HasAcknowledgement){return 'Pedidos confirmados pelo serviço e pelo Analyzer.'}
    if($r.AnalyzerClient -and $r.AnalyzerClient.Ready){return 'Ligação HTTPS/TLS ao serviço e Analyzer preparada.'}
    return 'A preparar a ligação ao serviço e ao Analyzer.'
}

<#
.SYNOPSIS
Stops analyzer playback for the v366 recording compatibility workflow.
#>
function Stop-AnalyzerPlayback {
    $r=Get-ApplicationBroadcast
    if(-not $r){return}
    if(-not $r.AnalysisId -or $r.AnalysisId -eq [guid]::Empty){$r.AnalysisHolding=$false;$r.AnalysisArmed=$false;return}
    $r.LastStoppedId=$r.AnalysisId
    if($r.Session){$r.Session.Capture.SetProcess(0)}
    try{if($r.AnalyzerClient){$r.AnalyzerClient.StopAnalysis([guid]$r.Config.MachineId,$r.AnalysisId)}}
    finally{$r.AnalysisId=[guid]::Empty;$r.AnalysisWasPaused=$false;$r.AnalysisHolding=$false;$r.AnalysisResumeWithoutHold=$false;if($r.Session -and $r.Session.Token){$r.RevokeAudio=$true;$r.RevokeAfterStop=$r.LastStoppedId;$r.RevokeDeadline=[datetime]::UtcNow.AddSeconds(1)}}
}

<#
.SYNOPSIS
Closes playback analyzer for the v366 recording compatibility workflow.
#>
function Close-PlaybackAnalyzer {
    $r=Get-ApplicationBroadcast;if(-not $r){return}
    Stop-AnalyzerPlayback
    if($r.AnalyzerClient){$r.AnalyzerClient.Dispose();$r.AnalyzerClient=$null}
    $r.AnalyzerEndpoint='';$r.AnalyzerIdentity=''
}

<#
.SYNOPSIS
Updates analyzer playback for the v366 recording compatibility workflow.
#>
function Update-AnalyzerPlayback($State){
    $r=Get-ApplicationBroadcast;if(-not $r){return};$c=$r.Config
    $trace='cfg='+[bool]$c.AnalyzerEnabled+' unavailable='+$r.AnalysisUnavailable+' paused='+[bool]$State.Paused+' client='+[bool]$r.AnalyzerClient+' ready='+($(if($r.AnalyzerClient){$r.AnalyzerClient.PrepareReady}else{'-'}))+' failure='+($(if($r.AnalyzerClient){$r.AnalyzerClient.Failure}else{'-'}))
    if($r.AnalyzerTraceKey -ne $trace){$r.AnalyzerTraceKey=$trace;Write-QualityDiagnostic $State ('analyzer-state '+$trace)}
    if($r.AnalysisArmed -and $State.Clock -and $State.Clock.Ready -and -not $State.Ended){
        $r.AnalysisArmed=$false;$r.AnalysisHolding=$false
        if($State.Paused){Set-AnalysisPlayerPaused $State $false}
    }
    if(-not $c.AnalyzerEnabled){
        if(-not $r.AnalysisUnavailable){Disable-PlaybackAnalysis $State 'disabled'}
        return
    }
    # Create the persistent client as soon as analysis is enabled. This is
    # needed when the recording was opened while analysis was disabled: on
    # resume there must already be a client probing the Analyzer so the status
    # can change without reopening the recording.
    Prepare-PlaybackAnalyzer
    # The service can change from disabled (409) to enabled-but-unreachable
    # (503), or the reverse, while the recording remains open. Keep the user
    # message aligned with the latest probe instead of retaining the first
    # reason forever.
    if($r.AnalyzerClient){
        $failure=[string]$r.AnalyzerClient.Failure
        if($failure -match 'HTTP 409|desativada no serviço' -and $r.AnalysisUnavailable -ne 'disabled'){Disable-PlaybackAnalysis $State 'disabled';return}
        if($failure -match 'HTTP 503|Sem ligação ao Analyzer|Falha na ligação HTTPS/TLS' -and $r.AnalysisUnavailable -ne 'disconnected'){Disable-PlaybackAnalysis $State 'disconnected';return}
    }
    if($r.AnalysisUnavailable){
        # The background client keeps probing the service. Clear a temporary
        # refusal as soon as preparation succeeds, without reopening playback.
        if(-not (Restore-PlaybackAnalysis $State)){return}
    }
    if(-not $r.Session){
        Stop-AnalyzerPlayback
        # Audio faults are reported without taking control of playback.
        $r.AnalysisFault='Emissão de áudio indisponível. Volte à lista e reveja a configuração da emissão.'
        return
    }
    if(-not $r.AnalyzerClient){return}
    if($r.AnalyzerClient.Failure -match 'HTTP 409|desativada no serviço'){
        Disable-PlaybackAnalysis $State 'disabled';return
    }
    if($r.AnalyzerClient.Failure -match 'HTTP 503|Sem ligação ao Analyzer|Falha na ligação HTTPS/TLS'){
        Disable-PlaybackAnalysis $State 'disconnected';return
    }
    if($r.AnalyzerClient.NeedsResync){
        # Compatibility with clients reporting a transient backlog: preserve audio.
        $r.AnalysisFault=$r.AnalyzerClient.Failure
        $r.AnalyzerClient.ClearResync()
    }
    $startRequested=[bool]$r.AnalysisArmed
    if($startRequested -and -not $State.Clock.Ready){return}
    $r.AnalysisArmed=$false
    if($r.AnalysisHolding){
        # Release only an automatic/start-request hold, never a user's pause.
        $r.AnalysisHolding=$false
        if($startRequested -and $State.Paused -and -not $State.Ended){Set-AnalysisPlayerPaused $State $false}
    }
    $position=Get-QualityPosition $State
    $keepPaused=$State.Paused -and $r.AnalysisId -and $r.AnalysisId -ne [guid]::Empty -and $State.Clock -and $State.Clock.Ready -and -not $State.Ended
    $playing=$State.Clock -and $State.Clock.Ready -and (-not $State.Paused -or $startRequested -or $keepPaused) -and -not $State.Ended
    if(-not $playing -or $State.Seeking -or $null -ne $State.PendingSeek){
        if($State.Paused -and -not $State.Ended -and -not $State.Seeking -and $null -eq $State.PendingSeek){return}
        Stop-AnalyzerPlayback;return
    }
    $resumingExisting=-not $keepPaused -and [bool]$r.AnalysisWasPaused
    if($keepPaused){$r.AnalysisWasPaused=$true}
    if($keepPaused -and -not $r.AnalyzerClient.HasStarted($r.AnalysisId)){return}
    if($r.AnalysisId -and $r.AnalysisId -ne [guid]::Empty -and $position -lt ($r.AnalysisPosition-0.25)){Stop-AnalyzerPlayback;return}
    if($r.RevokeAudio){return}
    if(-not $r.AnalyzerClient.Ready){
        return
    }
    Renew-PlaybackAudioToken $r.Session
    $endpoint='https://'+$c.AnalyzerHost+':'+$c.AnalyzerPort
    if($r.AnalyzerEndpoint -and $r.AnalyzerEndpoint -ne $endpoint){Close-PlaybackAnalyzer;return}
    if($resumingExisting){$r.AnalysisContexts=@(Read-RecordingContexts $State.Split.Folder)}
    if(-not $r.AnalysisId -or $r.AnalysisId -eq [guid]::Empty){
        if(-not $c.ServiceApiKey -or [guid]$c.MachineId -eq [guid]::Empty){throw 'Configure a chave de acesso e o GUID da máquina no serviço.'}
        $r.AnalysisFault=''
        # Audio and analysis start asynchronously; playback never waits for an ACK.
        New-PlaybackAudioToken $r.Session
        $r.Session.Capture.SetProcess($r.Player.Id)
        $r.AnalysisId=[guid]::NewGuid();$r.AnalysisSequence=0L;$r.AnalysisPosition=$position;$r.AnalysisEvents=@{};$r.AnalysisLastSent=[datetime]::MinValue
        $r.AnalysisContexts=@(Read-RecordingContexts $State.Split.Folder)
        $r.AnalysisExecution=(Split-Path $State.Split.Folder -Leaf)
    }
    $sendInterval=if($keepPaused){1.0}else{0.1}
    if(([datetime]::UtcNow-$r.AnalysisLastSent).TotalSeconds -lt $sendInterval){return}
    # Backpressure preserves the last admitted position/events until the worker is free.
    if($r.AnalyzerClient.PendingCount -gt 0){return}
    $events=@($State.Items | Where-Object { [double]$_.timestamp_seconds -ge $r.AnalysisPosition -and [double]$_.timestamp_seconds -le $position -and -not $r.AnalysisEvents.ContainsKey([string]$_.id) } | Sort-Object timestamp_seconds)
    if($keepPaused){$events=@()}
    # The v137 service consumes the full projected context; bound the legacy event list after long delays.
    if($events.Count -gt 1000){$events=@($events | Select-Object -Last 1000)}
    $context=Get-ProjectedRecordingContextAt $r.AnalysisContexts $State.Items $position
    $packet=[ordered]@{machineId=$c.MachineId;sessionId=$r.AnalysisId.ToString();executionId=$r.AnalysisExecution;token=$r.Session.Token;username=$r.Session.TokenUser;expiresAtUtc=$r.Session.TokenExpires.ToString('o');sequence=($r.AnalysisSequence+1);sentAtUtc=[datetime]::UtcNow.ToString('o');positionSeconds=$position;context=$context.context;events=@($events);paused=[bool]$keepPaused}
    $admitted=$r.AnalyzerClient.SendPacket($r.AnalysisId,($packet|ConvertTo-Json -Depth 40 -Compress))
    if($admitted -eq $false){return}
    $r.AnalysisFault=''
    $r.AnalysisWasPaused=[bool]$keepPaused
    $r.AnalysisSequence++;$r.AnalysisPosition=$position;$r.AnalysisLastSent=[datetime]::UtcNow
    foreach($event in $events){$r.AnalysisEvents[[string]$event.id]=$true}
    Set-AnalyzerDiagnostic (Get-AnalyzerConnectionStatus)
}
