param([Parameter(Mandatory)][string]$RecordingFolder,[string]$SolutionRoot=(Join-Path $PSScriptRoot '..\..'))
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.Windows.Forms,System.Drawing
$ma=Join-Path ([IO.Path]::GetFullPath($SolutionRoot)) 'MachiningMonitor.Core\Compatibility\PowerShell366\MA'
$script:UiLanguage='en'
# Import the real standalone PowerShell reader, including its occurrence definitions.
. (Join-Path $ma 'Events.ps1')
$eventsPath=Join-Path $RecordingFolder 'events.json'
$before=[IO.File]::ReadAllText($eventsPath)
$items=@(Read-QualityAnnotations $eventsPath)
if($items.Count -ne 20){throw ('Expected the complete 20-event service export, got '+$items.Count)}
$patch=@($items | Where-Object occurrence -eq 'ContextChanged')
if($patch.Count -ne 1 -or $patch[0].value.work -ne 'ORDER-02'){throw 'The valid context-change event was rejected or altered.'}
$entries=@(Read-RecordingContexts $RecordingFolder)
$last=Get-ProjectedRecordingContextAt $entries $items 300
if($last.context.ProgramName -ne 'FROM-JSON.NC' -or $last.context.Work -ne 'ORDER-02'){throw 'Program/work projection is incorrect.'}
if([IO.File]::ReadAllText($eventsPath) -cne $before){throw 'Opening the recording rewrote its event history.'}
'PASS: Standalone PowerShell opens all service-exported CompleteDriverUsage events without changing the recording.'
$numeric=[pscustomobject]@{occurrence=19;value=[pscustomobject]@{work='NUMERIC-WORK'}}
Convert-RecordingEventEnums $numeric
Test-EventOccurrences $numeric
if($numeric.occurrence -ne 'ContextChanged'){throw 'Numeric ContextChanged was not recognized.'}
$editor=[pscustomobject]@{Occurrence=[pscustomobject]@{SelectedItem=[pscustomobject]@{id='ContextChanged'}};Value=[pscustomobject]@{Text='{"work":"EDITED-WORK"}'}}
if((Get-EditedEventValue $editor).work -ne 'EDITED-WORK'){throw 'Context JSON editing coerced or lost the patch value.'}
if((Format-EventOccurrenceValue $patch[0]) -notmatch 'ORDER-02'){throw 'Context patch display lost the event value.'}
$rejected=$false;try{Test-EventOccurrences ([pscustomobject]@{occurrence='UnknownEvent'})}catch{$rejected=$true}
if(-not $rejected){throw 'An undefined occurrence was silently accepted.'}
'PASS: Named/numeric context patches are recognized and editable; undefined occurrences remain rejected.'
