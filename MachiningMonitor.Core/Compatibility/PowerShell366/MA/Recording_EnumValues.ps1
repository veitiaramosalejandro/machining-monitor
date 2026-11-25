# Read both older enum names and newer numeric recording values.

<#
.SYNOPSIS
Converts recording quality value for the v366 recording compatibility workflow.
#>
function Convert-RecordingQualityValue {
    param($Value)
    if($null -eq $Value -or [string]::IsNullOrWhiteSpace([string]$Value)){return 0}
    $names=@{Unclassified=0;VeryPoor=1;Poor=2;Acceptable=3;Good=4;Excellent=5}
    $text=[string]$Value
    if($names.ContainsKey($text)){return [int]$names[$text]}
    $number=0
    if($Value -isnot [bool] -and [int]::TryParse($text,[ref]$number) -and $number -ge 0 -and $number -le 5){return $number}
    throw ('Invalid quality classification / Classificação inválida: '+$text)
}

<#
.SYNOPSIS
Converts recording event enums for the v366 recording compatibility workflow.
#>
function Convert-RecordingEventEnums {
    param($Item)
    if($Item.PSObject.Properties['quality']){$Item.quality=Convert-RecordingQualityValue $Item.quality}
    if($Item.occurrence -eq 'QualityClassificationChanged' -and $null -ne $Item.value){
        $Item.value=Convert-RecordingQualityValue $Item.value
    }
    if($Item.occurrence -in @('MachineStateChanged','MachineActivityChanged') -and $null -ne $Item.value){
        $names=if($Item.occurrence -eq 'MachineStateChanged'){@('Unknown','Idle','Running','Paused','Stopped','Alarm')}else{@('Unknown','Idle','WarmUp','Machining','ToolChange','ToolMeasurement')}
        $number=0;$text=[string]$Item.value
        if([int]::TryParse($text,[ref]$number) -and $number -ge 0 -and $number -lt $names.Count){$Item.value=$names[$number]}
        else {
            $match=@($names|Where-Object {$_ -ieq $text})
            if($match.Count -ne 1){throw ('Invalid state/activity / Estado ou atividade inválidos: '+$text)}
            $Item.value=$match[0]
        }
    }
}
