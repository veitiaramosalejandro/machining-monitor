param([string]$SolutionRoot=(Split-Path (Split-Path $PSScriptRoot -Parent) -Parent))
$ErrorActionPreference='Stop'
$ma=Join-Path $SolutionRoot 'MachiningMonitor.Core/Compatibility/PowerShell366/MA'
. (Join-Path $ma 'Recording_Contexts.ps1')
$items=@(
    [pscustomobject]@{id='quality';timestamp_seconds=0;occurrence='QualityClassificationChanged';value=3},
    [pscustomobject]@{id='measurement';timestamp_seconds=1;machine_state='tool_measurement';event_changes=[pscustomobject]@{machine_state=$true}},
    [pscustomobject]@{id='change';timestamp_seconds=2;machine_state='tool_change';event_changes=[pscustomobject]@{machine_state=$true}}
)
$before=$items|ConvertTo-Json -Depth 20
$wire=@(ConvertTo-PlaybackOccurrences $items)
if($wire.Count -ne 5 -or @($wire|Where-Object occurrence -eq 'ToolMeasurement').Count -ne 1 -or @($wire|Where-Object occurrence -eq 'ToolChange').Count -ne 1){throw 'Legacy activities did not become atomic tool and activity occurrences.'}
if(($items|ConvertTo-Json -Depth 20) -ne $before){throw 'Projection mutated the original recording annotations.'}
$context=New-EmptyRecordingContext
$entries=@([pscustomobject]@{id='initial';timestamp_seconds=0;context=$context})
$atMeasurement=Get-ProjectedRecordingContextAt $entries $items 1
$atChange=Get-ProjectedRecordingContextAt $entries $items 2
if([int]$atMeasurement.context.MachineActivity -ne 5 -or [int]$atChange.context.MachineActivity -ne 4){throw 'Projected context disagrees with forwarded legacy activity events.'}
'PASS: legacy tool changes/measurements become atomic events and update the projected context without rewriting source annotations.'
