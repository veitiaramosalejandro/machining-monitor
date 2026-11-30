#Requires -Version 5.1
# Read-only conversion of authoring annotations into atomic playback occurrences.

<#
.SYNOPSIS
Copies an annotation into an atomic occurrence without rewriting the recording.
#>
function New-PlaybackOccurrence($Source,[string]$Occurrence,$Value){
    $copy=$Source|ConvertTo-Json -Depth 40|ConvertFrom-Json
    $copy|Add-Member NoteProperty id ([string]$Source.id+':'+$Occurrence) -Force
    $copy|Add-Member NoteProperty occurrence $Occurrence -Force
    $copy|Add-Member NoteProperty value $Value -Force
    return $copy
}

<#
.SYNOPSIS
Expands legacy machine activities and adjustments while preserving existing atomic events.
#>
function ConvertTo-PlaybackOccurrences($Items){
    foreach($item in @($Items)){
        if(-not $item){continue}
        $canonical=[string]$item.occurrence
        if($canonical){$item}
        elseif($item.event_changes.quality){New-PlaybackOccurrence $item 'QualityClassificationChanged' ([int]$item.quality)}
        if($item.event_changes.machine_state -and $canonical -notin @('MachineStateChanged','MachineActivityChanged','ToolChange','ToolMeasurement','ExecutionStarted','ExecutionCompleted','ExecutionAborted')){
            switch([string]$item.machine_state){
                'tool_change' {New-PlaybackOccurrence $item 'ToolChange' $null;New-PlaybackOccurrence $item 'MachineActivityChanged' 4}
                'tool_measurement' {New-PlaybackOccurrence $item 'ToolMeasurement' $null;New-PlaybackOccurrence $item 'MachineActivityChanged' 5}
                'machining' {New-PlaybackOccurrence $item 'MachineStateChanged' 2;New-PlaybackOccurrence $item 'MachineActivityChanged' 3}
                'idle' {New-PlaybackOccurrence $item 'MachineStateChanged' 1;New-PlaybackOccurrence $item 'MachineActivityChanged' 1}
                'running' {New-PlaybackOccurrence $item 'MachineStateChanged' 2}
                'paused' {New-PlaybackOccurrence $item 'MachineStateChanged' 3}
                'stopped' {New-PlaybackOccurrence $item 'MachineStateChanged' 4}
                'alarm' {New-PlaybackOccurrence $item 'MachineStateChanged' 5}
                'unknown' {New-PlaybackOccurrence $item 'MachineStateChanged' 0;New-PlaybackOccurrence $item 'MachineActivityChanged' 0}
            }
        }
        if($canonical -notin @('SpindleAdjusted','ContextChanged') -and $null -ne $item.parameter_changes.SpindleSpeed -and @($item.parameter_changes.SpindleSpeed).Count -gt 0){New-PlaybackOccurrence $item 'SpindleAdjusted' $item.parameters.SpindleSpeed.AdjustmentPercent}
        if($canonical -notin @('FeedAdjusted','ContextChanged') -and $null -ne $item.parameter_changes.FeedRate -and @($item.parameter_changes.FeedRate).Count -gt 0){New-PlaybackOccurrence $item 'FeedAdjusted' $item.parameters.FeedRate.AdjustmentPercent}
    }
}

<#
.SYNOPSIS
Normalizes historical strategy designations before transmission, including to older services.
#>
function ConvertTo-PlaybackAnalysisContext($Context){
    $copy=$Context|ConvertTo-Json -Depth 40|ConvertFrom-Json
    if($copy.Strategy -is [string] -and -not [string]::IsNullOrWhiteSpace($copy.Strategy)){
        $number=0.0
        $known=@((Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Context_EnumOptions.json') -Raw -Encoding UTF8|ConvertFrom-Json).Strategy|ForEach-Object{$_.Value})
        if($copy.Strategy -notin $known -and -not [double]::TryParse($copy.Strategy,[ref]$number)){
            $label=[string]$copy.Strategy
            $copy|Add-Member NoteProperty Strategy 'Other' -Force
            $note='Recorded strategy: '+$label
            if($copy.Notes){$note=[string]$copy.Notes+[Environment]::NewLine+$note}
            $copy|Add-Member NoteProperty Notes $note -Force
        }
    }
    return $copy
}
