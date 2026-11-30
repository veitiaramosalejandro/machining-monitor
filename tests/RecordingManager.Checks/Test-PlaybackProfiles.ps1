param([string]$SolutionRoot=(Split-Path (Split-Path $PSScriptRoot -Parent) -Parent))
$ErrorActionPreference='Stop';Add-Type -AssemblyName System.Security
$testRoot=Join-Path ([IO.Path]::GetTempPath()) ('playback-common-'+[guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($testRoot)
$ma=Join-Path $SolutionRoot 'MachiningMonitor.Core/Compatibility/PowerShell366/MA'
foreach($file in @('Playback_Sessions.ps1','Playback_Broadcast.ps1','Playback_Analyzer.ps1','Playback_EventProjection.ps1','Context_EnumOptions.json')){Copy-Item -LiteralPath (Join-Path $ma $file) -Destination $testRoot}
. (Join-Path $testRoot 'Playback_Broadcast.ps1')
function Get-PlaybackPortRoot{return (Join-Path $testRoot 'ports')}
$legacy=New-BroadcastConfiguration;$legacy.Version=5;$legacy.Enabled=$true;$legacy.Bitrate=128
$common=Join-Path $testRoot 'playback_broadcast.json'
$legacy|Select-Object * -ExcludeProperty Password,ServiceApiKey|ConvertTo-Json|Set-Content -LiteralPath $common -Encoding UTF8
$primary=Join-Path $testRoot 'playback_profiles/default.json';[void][IO.Directory]::CreateDirectory((Split-Path $primary -Parent))
$legacy.RecordingMachineAliases=@([pscustomobject]@{Name='Old machine';MachineId=[guid]::NewGuid().ToString()})
$legacy.Bitrate=256;$legacy|Add-Member NoteProperty ProfileName 'Previous primary';$legacy|Add-Member NoteProperty MachineId ([guid]::NewGuid().ToString())
$legacy.ServiceApiKeyProtected=[Convert]::ToBase64String([Security.Cryptography.ProtectedData]::Protect([Text.Encoding]::UTF8.GetBytes('shared-test-key'),$null,[Security.Cryptography.DataProtectionScope]::CurrentUser))
$legacy|Select-Object * -ExcludeProperty Password,ServiceApiKey|ConvertTo-Json|Set-Content -LiteralPath $primary -Encoding UTF8
$reservations=@();$child=$null
try{
    $path=Initialize-PlaybackCommonConfiguration
    $config=Read-BroadcastConfiguration $path
    if($path -ne $common -or $config.Bitrate -ne 256 -or $config.ServiceApiKey -ne 'shared-test-key'){throw 'Primary settings or global key were lost during migration.'}
    $saved=Get-Content -LiteralPath $path -Raw|ConvertFrom-Json
    if($saved.Version -ne 6 -or $saved.PSObject.Properties['ProfileName'] -or $saved.PSObject.Properties['MachineId']){throw 'Common settings retained profiles or manual machine routing.'}
    $primaryHash=(Get-FileHash -LiteralPath $primary).Hash
    Start-ApplicationBroadcast -ManagementOnly
    $runtime=Get-ApplicationBroadcast
    if($runtime.Session -or $runtime.AnalyzerClient -or $runtime.PortLease){throw 'Browser started audio/analysis.'}
    function Initialize-PlaybackBroadcast{
        $r=Get-ApplicationBroadcast;$r.Engine=New-Module -ScriptBlock {function Assert-AudioAccess{param($a)};Export-ModuleMember -Function *}
    }
    $runtime.SettingsEditLease=Enter-PlaybackSettingsLock $path 'edit'
    try{$changed=Read-BroadcastConfiguration $path;$changed.Bitrate=320;Save-ApplicationBroadcast $changed}finally{$runtime.SettingsEditLease.Dispose();$runtime.SettingsEditLease=$null}
    Stop-ApplicationBroadcast
    [void](Initialize-PlaybackCommonConfiguration)
    if((Read-BroadcastConfiguration $path).Bitrate -ne 320 -or (Get-FileHash -LiteralPath $primary).Hash -ne $primaryHash){throw 'Old profile replaced common settings or was modified.'}
    if(@((Read-BroadcastConfiguration $path).RecordingMachineAliases).Count -ne 1){throw 'Saving common settings discarded recording name aliases.'}
    $hash=(Get-FileHash -LiteralPath $path).Hash
    $occupied=New-Object Net.Sockets.TcpListener ([Net.IPAddress]::Loopback),0;$occupied.Start()
    try{
        $config.Port=([Net.IPEndPoint]$occupied.LocalEndpoint).Port
        $a=Reserve-PlaybackAudioPort $config;$reservations+=,$a;$a.Listener.Stop()
        if($a.Port -eq $config.Port){throw 'Occupied port was allocated.'}
        $config.Port=$a.Port
        $b=Reserve-PlaybackAudioPort $config;$reservations+=,$b;$b.Listener.Stop()
        if($a.Port -eq $b.Port){throw 'Concurrent sessions reused a handover port.'}
        $result=Join-Path $testRoot 'port-result.json'
        $command=". '"+(Join-Path $testRoot 'Playback_Broadcast.ps1')+"'; function Get-PlaybackPortRoot{return '"+(Join-Path $testRoot 'ports')+"'}; `$c=Read-BroadcastConfiguration '"+$path+"'; `$c.Port="+$a.Port+"; `$r=Reserve-PlaybackAudioPort `$c; try{`$r.Port|ConvertTo-Json|Set-Content -LiteralPath '"+$result+"'}finally{`$r.Listener.Stop();`$r.Lease.Dispose()}"
        $encoded=[Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($command))
        $child=Start-Process -FilePath (Join-Path $PSHOME 'powershell.exe') -ArgumentList @('-NoProfile','-EncodedCommand',$encoded) -WindowStyle Hidden -PassThru
        if(-not $child.WaitForExit(10000)){throw 'Concurrent port allocation timed out.'};$child.Dispose();$child=$null
        $third=[int](Get-Content -LiteralPath $result -Raw|ConvertFrom-Json)
        if($third -in @($a.Port,$b.Port)){throw 'Separate process reused a session port.'}
        $a.Lease.Dispose();$config.Port=$a.Port
        $reuse=Reserve-PlaybackAudioPort $config;$reservations+=,$reuse
        if($reuse.Port -ne $a.Port){throw 'Closed playback did not release its port.'}
    }finally{$occupied.Stop()}
    # Exercise actual startup/cleanup against the same settings file using an inert encoder.
    function New-ApplicationTransmission($Config){return @{EffectivePort=$Config.Port}}
    function Stop-ApplicationTransmission{(Get-ApplicationBroadcast).Session=$null}
    Start-ApplicationBroadcast -ConfigurationPath $path
    $runtimeA=Get-ApplicationBroadcast;$global:MachiningMonitorPlaybackBroadcast=$null
    Start-ApplicationBroadcast -ConfigurationPath $path
    $runtimeB=Get-ApplicationBroadcast
    try{
        if($runtimeA.LastError -or $runtimeB.LastError -or $runtimeA.Session.EffectivePort -eq $runtimeB.Session.EffectivePort){throw 'Two sessions could not start from the same common configuration.'}
        $runtimeA.Config.Bitrate=128
        if($runtimeB.Config.Bitrate -ne 320){throw 'Playback windows share mutable settings.'}
    }finally{Stop-ApplicationBroadcast;$global:MachiningMonitorPlaybackBroadcast=$runtimeA;Stop-ApplicationBroadcast}
    if((Get-FileHash -LiteralPath $path).Hash -ne $hash){throw 'Playback allocation rewrote common settings.'}
    Write-Output 'PASS: common settings/key migration, no manual MachineId, offline configuration, concurrent automatic ports across processes and released-port reuse.'
}finally{
    if($child){[void]$child.WaitForExit(10000);$child.Dispose()}
    if(Get-ApplicationBroadcast){Stop-ApplicationBroadcast}
    foreach($r in $reservations){$r.Listener.Stop();$r.Lease.Dispose()}
    if([IO.Path]::GetFullPath($testRoot).StartsWith([IO.Path]::GetFullPath([IO.Path]::GetTempPath()))){Remove-Item -LiteralPath $testRoot -Recurse -Force}
}
