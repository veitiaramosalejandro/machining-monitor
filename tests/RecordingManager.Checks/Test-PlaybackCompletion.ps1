param([string]$SolutionRoot=(Split-Path (Split-Path $PSScriptRoot -Parent) -Parent))
$ErrorActionPreference='Stop'
Add-Type -Path (Join-Path $SolutionRoot 'MachiningMonitor.Core/Compatibility/PowerShell366/MA/Playback_AnalyzerClient.cs')
$socket=New-Object Net.Sockets.TcpListener ([Net.IPAddress]::Loopback),0;$socket.Start();$port=([Net.IPEndPoint]$socket.LocalEndpoint).Port;$socket.Stop()
$machine=[guid]::NewGuid();$session=[guid]::NewGuid()
$client=New-Object MachiningMonitor.PlaybackAnalyzerClient(('https://127.0.0.1:'+ $port),'test-key','',$machine)
$flags=[Reflection.BindingFlags]'Instance,NonPublic'
$gate=$client.GetType().GetField('gate',$flags).GetValue($client)
[Threading.Monitor]::Enter($gate)
try{
    if(-not $client.SendPacket($session,'{"marker":"admitted"}')){throw 'Initial packet was not queued.'}
    $client.CompleteAnalysis($machine,$session,'{"marker":"end-position"}')
    $queue=$client.GetType().GetField('pending',$flags).GetValue($client)
    $packets=@($queue)
    if($packets.Count -ne 3){throw 'Completion discarded the admitted packet or omitted final data/stop.'}
    $fields=[Reflection.BindingFlags]'Instance,Public'
    $bodies=@($packets|ForEach-Object{$_.GetType().GetField('Body',$fields).GetValue($_)})
    $paths=@($packets|ForEach-Object{$_.GetType().GetField('Path',$fields).GetValue($_)})
    if($bodies[0] -notmatch 'admitted' -or $bodies[1] -notmatch 'end-position' -or $paths[2] -notmatch '/stop$'){throw 'Completion queue does not preserve admitted-data/final-data/stop order.'}
    if($client.SendPacket($session,'{}')){throw 'Completed playback still admits new data.'}
    'PASS: admitted packet and EOF snapshot remain queued ahead of stop; completed sessions reject new data.'
}finally{[Threading.Monitor]::Exit($gate);$client.Dispose()}
