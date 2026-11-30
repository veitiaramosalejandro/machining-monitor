#Requires -Version 5.1
# One shared settings file; every playback process owns an independent audio session.

<#
.SYNOPSIS
Serializes settings migration, writes or editing without locking active playback sessions.
#>
function Enter-PlaybackSettingsLock([string]$Path,[string]$Kind='write'){
    for($attempt=0;$attempt -lt 20;$attempt++){
        try{return [IO.File]::Open(($Path+'.'+$Kind+'.lock'),[IO.FileMode]::OpenOrCreate,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None)}
        catch [IO.IOException]{Start-Sleep -Milliseconds 50}
    }
    throw 'A configuração de emissão está a ser editada noutro gestor. Tente novamente.'
}

<#
.SYNOPSIS
Migrates the primary v377 profile or legacy settings into one protected common configuration.
#>
function Initialize-PlaybackCommonConfiguration([string]$Path){
    if(-not $Path){$Path=Join-Path $PSScriptRoot 'playback_broadcast.json'}
    $Path=[IO.Path]::GetFullPath($Path)
    [void][IO.Directory]::CreateDirectory((Split-Path $Path -Parent))
    $lock=Enter-PlaybackSettingsLock $Path
    $temp=$null
    try{
        $saved=if(Test-Path -LiteralPath $Path){Get-Content -LiteralPath $Path -Raw -Encoding UTF8|ConvertFrom-Json -ErrorAction Stop}else{$null}
        if($saved -and $saved.Version -ge 6){return $Path}
        $primary=Join-Path (Split-Path $Path -Parent) 'playback_profiles/default.json'
        # v377 kept its most recent primary settings in default.json. Migrate once
        # so later saves never get replaced by the now-unused profile files.
        $config=if(Test-Path -LiteralPath $primary){Get-Content -LiteralPath $primary -Raw -Encoding UTF8|ConvertFrom-Json -ErrorAction Stop}elseif($saved){$saved}else{New-BroadcastConfiguration}
        Add-Type -AssemblyName System.Security
        if($config.ServiceApiKey -and -not $config.ServiceApiKeyProtected){
            $protected=[Convert]::ToBase64String([Security.Cryptography.ProtectedData]::Protect([Text.Encoding]::UTF8.GetBytes($config.ServiceApiKey),$null,[Security.Cryptography.DataProtectionScope]::CurrentUser))
            $config|Add-Member NoteProperty ServiceApiKeyProtected $protected -Force
        }
        $config|Add-Member NoteProperty Version 6 -Force
        $public=$config|Select-Object * -ExcludeProperty ProfileName,MachineId,ServiceApiKey,Password
        $temp=$Path+'.'+[guid]::NewGuid().ToString('N')+'.tmp'
        [IO.File]::WriteAllText($temp,($public|ConvertTo-Json -Depth 12),(New-Object Text.UTF8Encoding($true)))
        if(Test-Path -LiteralPath $Path){[IO.File]::Replace($temp,$Path,[NullString]::Value)}else{[IO.File]::Move($temp,$Path)}
        return $Path
    }finally{if($temp -and (Test-Path -LiteralPath $temp)){[IO.File]::Delete($temp)};$lock.Dispose()}
}

<#
.SYNOPSIS
Shares automatic port reservations across manager processes and installation copies for this user.
#>
function Get-PlaybackPortRoot {
    return (Join-Path $env:LOCALAPPDATA 'MachiningMonitor/PlaybackPorts')
}

<#
.SYNOPSIS
Reserves an available audio port for one playback until its RTSP server and session close.
#>
function Reserve-PlaybackAudioPort($Config){
    $root=Get-PlaybackPortRoot;[void][IO.Directory]::CreateDirectory($root)
    # Port is a common starting preference, never a restriction on concurrency.
    $preferred=[int]$Config.Port
    # The RTSP engine rejects a port used on any local interface. Match that
    # rule here rather than selecting a socket the encoder would later refuse.
    $occupied=@([Net.NetworkInformation.IPGlobalProperties]::GetIPGlobalProperties().GetActiveTcpListeners()|ForEach-Object{$_.Port})
    foreach($port in @($preferred)+@(8555..65535)){
        if($port -in $occupied){continue}
        $lease=$null;$listener=$null
        try{
            $lease=[IO.File]::Open((Join-Path $root ('rtsp-'+$port+'.lease')),[IO.FileMode]::OpenOrCreate,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None)
            $listener=New-Object Net.Sockets.TcpListener ([Net.IPAddress]::Parse($Config.Address)),$port
            $listener.ExclusiveAddressUse=$true;$listener.Start()
            # Retain the lease while the external server takes over the socket;
            # another manager must not select this port during that handover.
            return @{Listener=$listener;Lease=$lease;Port=$port}
        }catch [IO.IOException]{if($lease){$lease.Dispose()}}
        catch [Net.Sockets.SocketException]{if($listener){$listener.Stop()};if($lease){$lease.Dispose()}}
        catch{if($listener){$listener.Stop()};if($lease){$lease.Dispose()};throw}
    }
    throw 'Não foi encontrada uma porta RTSP livre neste IP.'
}

<#
.SYNOPSIS
Edits common preferences directly; existing playback windows keep their startup snapshots.
#>
function Show-PlaybackCommonSettings($Owner){
    $runtime=Get-ApplicationBroadcast
    $lease=Enter-PlaybackSettingsLock $runtime.ConfigPath 'edit'
    try{
        $runtime.SettingsEditLease=$lease;$runtime.Config=Read-BroadcastConfiguration $runtime.ConfigPath
        Show-ApplicationBroadcastDialog $Owner
    }finally{$runtime.SettingsEditLease=$null;$lease.Dispose()}
}

<#
.SYNOPSIS
Owns one recording across all manager processes until its playback window closes.
#>
function Enter-RecordingPlayback([string]$RecordingPath){
    $path=[IO.Path]::GetFullPath($RecordingPath).TrimEnd([char]92,[char]47).ToUpperInvariant()
    $sha=[Security.Cryptography.SHA256]::Create()
    try{$hash=[BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($path))).Replace('-','')}finally{$sha.Dispose()}
    $root=Join-Path $env:LOCALAPPDATA 'MachiningMonitor/RecordingPlaybackLocks';[void][IO.Directory]::CreateDirectory($root)
    try{return [IO.File]::Open((Join-Path $root ($hash+'.lock')),[IO.FileMode]::OpenOrCreate,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None)}
    catch [IO.IOException]{throw 'Esta gravação já está aberta noutra janela de reprodução.'}
}

<#
.SYNOPSIS
Launches a playback session with shared preferences and no profile selection.
#>
function Start-IndependentRecording([string]$RecordingPath,$Owner){
    # The child acquires the same lease before binding audio, closing the launch race.
    $probe=Enter-RecordingPlayback $RecordingPath;$probe.Dispose()
    $runtime=Get-ApplicationBroadcast
    $entry=Join-Path $PSScriptRoot 'Gerir_Gravacoes.ps1'
    # Only literal paths travel on the command line. Credentials stay protected on disk.
    $command="& '"+$entry.Replace("'","''")+"' -RecordingPath '"+$RecordingPath.Replace("'","''")+"' -BroadcastConfigurationPath '"+$runtime.ConfigPath.Replace("'","''")+"'"
    $encoded=[Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($command))
    $shell=Join-Path $env:WINDIR 'System32/WindowsPowerShell/v1.0/powershell.exe'
    $child=Start-Process -FilePath $shell -ArgumentList @('-NoProfile','-STA','-ExecutionPolicy','Bypass','-EncodedCommand',$encoded) -WindowStyle Hidden -PassThru
    if($child){$child.Dispose()}
}
