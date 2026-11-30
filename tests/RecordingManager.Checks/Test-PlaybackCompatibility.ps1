param([string]$SolutionRoot=(Split-Path (Split-Path $PSScriptRoot -Parent) -Parent))
$ErrorActionPreference='Stop'
$ma=Join-Path $SolutionRoot 'MachiningMonitor.Core/Compatibility/PowerShell366/MA'
. (Join-Path $ma 'Playback_EventProjection.ps1')
foreach($label in @('Raster Area Clearance','Raster flat','Offset flat','Vortex')){
 $original=[pscustomobject]@{Strategy=$label;Notes='Original note'}
 $mapped=ConvertTo-PlaybackAnalysisContext $original
 if($mapped.Strategy -ne 'Other' -or $mapped.Notes -notlike ('*'+$label) -or $original.Strategy -ne $label){throw 'Legacy strategy normalization failed'}
}
foreach($value in @('Other','Roughing','999',999)){
 $original=[pscustomobject]@{Strategy=$value;Notes='Original note'}
 $mapped=ConvertTo-PlaybackAnalysisContext $original
 if($mapped.Strategy -ne $value -or $mapped.Notes -ne 'Original note'){throw 'Canonical or numeric strategy changed'}
}
. (Join-Path $ma 'Playback_Sessions.ps1')
# Isolate lock files from installed managers while exercising real process-level sharing.
$env:LOCALAPPDATA=Join-Path ([IO.Path]::GetTempPath()) ('recording-lock-test-'+[guid]::NewGuid().ToString('N'))
$path=Join-Path $env:LOCALAPPDATA 'recording'
$lease=Enter-RecordingPlayback $path
try{
 $blocked=$false
 try{$other=Enter-RecordingPlayback ($path.ToUpperInvariant()+'\');$other.Dispose()}catch{$blocked=$true}
 if(-not $blocked){throw 'Same recording opened twice'}
 $other=Enter-RecordingPlayback ($path+'-different');$other.Dispose()
 $script=". '"+(Join-Path $ma 'Playback_Sessions.ps1').Replace("'","''")+"';try{`$x=Enter-RecordingPlayback '"+$path+"';`$x.Dispose();exit 4}catch{exit 0}"
 $encoded=[Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($script))
 & powershell -NoProfile -EncodedCommand $encoded
 if($LASTEXITCODE -ne 0){throw 'Separate process acquired an occupied recording'}
}finally{$lease.Dispose()}
$reopened=Enter-RecordingPlayback $path;$reopened.Dispose()
'PASS: legacy strategy normalization, preserved input and numeric validation; duplicate recording blocked across processes, different recordings and reopen permitted.'
