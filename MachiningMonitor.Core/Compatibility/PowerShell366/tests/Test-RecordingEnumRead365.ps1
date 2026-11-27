$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot '../MA/Recording_EnumValues.ps1')
. (Join-Path $PSScriptRoot '../MA/Event_Occurrences.ps1')
function Get-QualityText{param($English,$Portuguese)return $English}
function Test-AnnotationParameters{param($Value)}
function Resolve-EventFields{param($Items,$Path)return $Items}
function Get-EventParameterBaseline{param($Path)return $null}
function Read-RecordingContexts{param($Folder)return @()}
function Resolve-EventParameters{param($Items,$Baseline,$Contexts)return $Items}
function Move-AutoParameterObservations{param($Items)}
$tokens=$null;$errors=$null
$ast=[Management.Automation.Language.Parser]::ParseFile((Join-Path $PSScriptRoot '../MA/Events.ps1'),[ref]$tokens,[ref]$errors)
if($errors.Count){throw ($errors|Out-String)}
foreach($name in @('Test-QualityAnnotation','Read-QualityAnnotations','Get-QualitySegments')){
 $fn=$ast.Find({param($n)$n -is [Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq $name},$true)
 . ([scriptblock]::Create($fn.Extent.Text))
}
$folder=Join-Path $PSScriptRoot ('enum-read-'+[guid]::NewGuid().ToString('N'))
[void](New-Item -ItemType Directory -Path $folder)
$path=Join-Path $folder 'events.json'
foreach($value in @('Good','4',4)){
 $item=[pscustomobject]@{id='quality';timestamp_seconds=2.0;quality=4;occurrence='QualityClassificationChanged';value=$value;observations='test';event_changes=[pscustomobject]@{quality=$true};created_at_utc='2026-11-24T00:00:00Z'}
 @{schema_version=1;annotations=@($item)}|ConvertTo-Json -Depth 10|Set-Content $path -Encoding UTF8
 $loaded=@(Read-QualityAnnotations $path)
 $segments=@(Get-QualitySegments @{Duration=5;Items=$loaded})
 if($loaded.Count -ne 1 -or $loaded[0].value -ne 4 -or $segments[0].Quality -ne 4){throw 'Recording with a named/numeric classification did not open correctly.'}
}
foreach($pair in @(@('Unclassified',0),@('VeryPoor',1),@('Poor',2),@('Acceptable',3),@('Good',4),@('Excellent',5))){if((Convert-RecordingQualityValue $pair[0]) -ne $pair[1]){throw 'Quality mapping failed.'}}
$state=[pscustomobject]@{occurrence='MachineStateChanged';value=2;quality=0};Convert-RecordingEventEnums $state
$activity=[pscustomobject]@{occurrence='MachineActivityChanged';value=3;quality=0};Convert-RecordingEventEnums $activity
if($state.value -ne 'Running' -or $activity.value -ne 'Machining'){throw 'State/activity numeric values did not map to editor choices.'}
'PASS: actual recording reader and quality segments accept Good, numeric text and numeric values; all classifications and runtime enum mappings passed.'
