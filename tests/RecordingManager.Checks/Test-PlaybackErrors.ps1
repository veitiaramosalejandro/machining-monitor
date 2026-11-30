param([string]$SolutionRoot=(Split-Path (Split-Path $PSScriptRoot -Parent) -Parent))
$ErrorActionPreference='Stop'
Add-Type -Path (Join-Path $SolutionRoot 'MachiningMonitor.Core/Compatibility/PowerShell366/MA/Playback_AnalyzerClient.cs')
$method=[MachiningMonitor.PlaybackAnalyzerClient].GetMethod('PlaybackFailureTitle',[Reflection.BindingFlags]'Static,NonPublic')
$title=$method.Invoke($null,[object[]]@('{"type":"about:blank","title":"Invalid playback enum: Strategy","status":400}'))
if($title -ne 'Invalid playback enum: Strategy'){throw 'HTTP 400 diagnostic omitted the failed field.'}
$untrusted=$method.Invoke($null,[object[]]@('{"title":"unexpected response containing private data"}'))
if($null -ne $untrusted){throw 'Unrecognized server content was exposed.'}
'PASS: HTTP 400 diagnostic identifies the rejected playback field and suppresses arbitrary response content.'
