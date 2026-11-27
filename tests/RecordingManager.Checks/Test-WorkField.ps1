param([string]$SolutionRoot=(Join-Path $PSScriptRoot '..\..'),[string]$SnapshotPath)
$ErrorActionPreference='Stop'
# Reuse the isolated function loader and retain the program/work separation checks.
. (Join-Path $PSScriptRoot 'Test-ProgramName.ps1') -SolutionRoot $SolutionRoot

<#
.SYNOPSIS
Uses plain controls for unrelated enum fields in this isolated string-field layout fixture.
#>
function Get-ContextEnumOptions {param([string]$Name) return $null}

<#
.SYNOPSIS
Omits tooltip wiring while exercising the actual editor controls and data bindings.
#>
function Set-ContextFieldTooltip {param($Control,[string]$Name)}

<#
.SYNOPSIS
Omits button tooltip wiring because no application action is invoked by this hidden fixture.
#>
function Register-ButtonActionTooltip {param($Button)}

Import-CheckedFunctions (Join-Path $ma 'Recording_Split.ps1') @('Copy-SplitObject','New-SplitContext','New-SplitEditorSection','Add-SplitEditorField','Add-SplitRateRow','Format-ToolUsageTime','Convert-ToolUsageTime','Read-SplitNumber','Get-ContextEditorFieldValue','Test-ToolContextValue')
Import-CheckedFunctions (Join-Path $ma 'Recording_Metadata.ps1') @('Complete-MetadataContext','New-RecordingMetadataDialog','Save-RecordingMetadataDialog')
$workFixture=[IO.Path]::GetFullPath((Join-Path ([IO.Path]::GetTempPath()) ('work-context-'+[guid]::NewGuid().ToString('N'))))
$contextForm=$null
try {
    [void][IO.Directory]::CreateDirectory($workFixture)
    $initial=New-EmptyRecordingContext;$initial.ProgramName='PART.NC';$initial.Work='ORDER-4096'
    $initial.Tool.UsageTimeAtProgramStartMinutes=60;$initial.Tool.UsageTimeMinutes=90.5
    $initial.Tool.RemainingUsePercent=85
    $initial.Parameters.SpindleSpeed.AdjustedRpm=777
    [pscustomobject]@{Context=$initial} | ConvertTo-Json -Depth 30 | Set-Content -LiteralPath (Join-Path $workFixture 'metadata.json') -Encoding UTF8
    $editorState=[pscustomobject]@{Split=[pscustomobject]@{Folder=$workFixture;Metadata=$null};IsDefaultContext=$false;IsRecordingContext=$true}
    $contextForm=New-RecordingMetadataDialog $editorState $initial
    $programField=@($contextForm.Tag.Fields | Where-Object {$_.Name -eq 'ProgramName'})
    $workField=@($contextForm.Tag.Fields | Where-Object {$_.Name -eq 'Work'})
    if($programField.Count -ne 1 -or $workField.Count -ne 1 -or $programField[0].Input -eq $workField[0].Input){throw 'Context form must have distinct ProgramName and Work controls.'}
    if($programField[0].Input.Text -ne 'PART.NC' -or $workField[0].Input.Text -ne 'ORDER-4096'){throw 'Context values were mixed when opening the form.'}
    if($workField[0].Input.Bottom -gt $workField[0].Input.Parent.ClientSize.Height){throw 'Work field is outside its general-data section.'}
    'PASS: Context form has separate, correctly initialized ProgramName and Work fields.'
    $general=@($contextForm.Tag.Fields | Where-Object {$_.Object -eq $contextForm.Tag.Metadata.Context} | Select-Object -First 8)
    if(($general.Name -join ',') -ne 'Machine,Operator,Work,Part,PartMaterial,Operation,ProgramName,Strategy'){throw 'General fields are not in the requested reading order.'}
    $usage=@($contextForm.Tag.Fields | Where-Object Name -eq 'UsageTimeMinutes')[0]
    if($usage.Input.Text -ne '01:30:30'){throw 'Total usage is not formatted as hours:minutes:seconds.'}
    if($usage.Input.Bottom -gt $usage.Input.Parent.ClientSize.Height){throw 'Total usage is outside the tool section.'}
    if(@($contextForm.Tag.Fields | Where-Object Name -in @('AdjustedRpm','AdjustedMmPerMin')).Count){throw 'Suspended adjusted fields are still editable.'}
    $remaining=@($contextForm.Tag.Fields | Where-Object Name -eq 'RemainingUsePercent')[0]
    if($remaining.Input.Text -ne '85' -or $remaining.Input.Bottom -gt $remaining.Input.Parent.ClientSize.Height){throw 'Remaining tool life is missing, initialized incorrectly or clipped.'}
    $remaining.Input.Text='75'
    if($SnapshotPath){
        # Render the actual controls for layout review without showing an interactive window.
        $contextForm.ShowInTaskbar=$false;$contextForm.Opacity=0;$contextForm.Show()
        [Windows.Forms.Application]::DoEvents()
        $bitmap=New-Object Drawing.Bitmap($contextForm.Width,$contextForm.Height)
        try{$contextForm.DrawToBitmap($bitmap,(New-Object Drawing.Rectangle(0,0,$bitmap.Width,$bitmap.Height)));$bitmap.Save($SnapshotPath)}finally{$bitmap.Dispose();$contextForm.Hide()}
    }
    $usage.Input.Text='02:03:30'
    $spindle=@($contextForm.Tag.Fields | Where-Object Name -eq 'ProgrammedRpm')[0]
    $spindle.Input.Text='1200'
    $contextForm.Tag.Rates[0].Percent.Text='80'
    $editorState.IsDefaultContext=$true;$script:RecordingUi=[pscustomobject]@{PendingRecordingContext=$null}
    Save-RecordingMetadataDialog $contextForm
    $saved=$script:RecordingUi.PendingRecordingContext
    if($saved.Tool.RemainingUsePercent -ne 75){throw 'Remaining tool life was not saved as a numeric percentage.'}
    $remaining.Input.Text='101';$rejected=$false
    try{Save-RecordingMetadataDialog $contextForm}catch{$rejected=$true}
    if(-not $rejected){throw 'Remaining tool life above 100 percent was accepted.'}
    $remaining.Input.Text='75'
    if($saved.Tool.UsageTimeMinutes -ne 123.5 -or $saved.Tool.UsageTimeAtProgramStartMinutes -ne 60){throw 'Saving total tool usage changed its units or starting usage.'}
    if($saved.Parameters.SpindleSpeed.ProgrammedRpm -ne 1200 -or $saved.Parameters.SpindleSpeed.AdjustmentPercent -ne 80 -or $saved.Parameters.SpindleSpeed.AdjustedRpm -ne 777){throw 'Saving editable spindle values changed a suspended legacy field.'}
    $usage.Input.Text='-1';$rejected=$false
    try{Save-RecordingMetadataDialog $contextForm}catch{$rejected=$true}
    if(-not $rejected){throw 'A negative total tool usage was accepted.'}
    $usage.Input.Text='02:03:30'
    'PASS: Requested field order, total usage editing and suspended adjusted-field preservation.'
    # Legacy event dialogs share the builder and still reference their hidden adjusted control.
    $legacyPanel=New-Object Windows.Forms.Panel;$legacyPanel.Width=512
    try{
        $legacyFields=New-Object 'System.Collections.Generic.List[object]'
        $legacyRate=Add-SplitRateRow $initial.Parameters.SpindleSpeed 'ProgrammedRpm' 'AdjustedRpm' 'Spindle' $legacyPanel $legacyFields 18
        if($null -eq $legacyRate.Adjusted -or $legacyFields.Count -ne 3){throw 'Legacy event-dialog rate controls were broken by the context layout change.'}
    }finally{$legacyPanel.Dispose()}
    # Exercise the real save path for these two string bindings without publishing a recording.
    $workField[0].Input.Text='ORDER-UPDATED';$contextForm.Tag.Fields=@($programField[0],$workField[0]);$contextForm.Tag.Rates=@()
    $editorState.IsDefaultContext=$true;$script:RecordingUi=[pscustomobject]@{PendingRecordingContext=$null}
    Save-RecordingMetadataDialog $contextForm
    if($script:RecordingUi.PendingRecordingContext.Work -ne 'ORDER-UPDATED' -or $script:RecordingUi.PendingRecordingContext.ProgramName -ne 'PART.NC'){throw 'Saving Work changed ProgramName or lost the work order.'}
    if($initial.Work -ne 'ORDER-4096'){throw 'Editing mutated the caller snapshot before applying the saved result.'}
    'PASS: Saving Work updates only Work and preserves the program name and caller snapshot.'
}
finally {
    if($null -ne $contextForm){$contextForm.Dispose()}
    # Delete only the isolated fixture created by this script.
    if([IO.Path]::GetDirectoryName($workFixture) -eq [IO.Path]::GetTempPath().TrimEnd('\','/')){Remove-Item -LiteralPath $workFixture -Recurse -Force}
}
