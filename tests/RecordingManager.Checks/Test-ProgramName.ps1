param([string]$SolutionRoot=(Join-Path $PSScriptRoot '..\..'))
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.Windows.Forms,System.Drawing
$SolutionRoot=[IO.Path]::GetFullPath($SolutionRoot)
$ma=Join-Path $SolutionRoot 'MachiningMonitor.Core\Compatibility\PowerShell366\MA'
$script:UiLanguage='en'

<#
.SYNOPSIS
Imports selected real functions without running application startup or opening windows.
#>
function Import-CheckedFunctions {
    param([string]$File,[string[]]$Names)
    $tokens=$null;$errors=$null
    $ast=[Management.Automation.Language.Parser]::ParseFile($File,[ref]$tokens,[ref]$errors)
    if($errors.Count){throw ($errors | Out-String)}
    foreach($name in $Names){
        $definition=$ast.FindAll({param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst]},$true) | Where-Object {$_.Name -eq $name} | Select-Object -First 1
        if($null -eq $definition){throw ('Missing function: '+$name)}
        $body=$definition.Body.Extent.Text
        Set-Item -Path ('Function:script:'+$name) -Value ([scriptblock]::Create($body.Substring(1,$body.Length-2)))
    }
}

<#
.SYNOPSIS
Uses English labels so assertions are independent of installed UI translations.
#>
function Get-UiText {param([string]$Text) return $Text}

<#
.SYNOPSIS
Uses English labels for the hidden context-list and event-row fixtures.
#>
function Get-QualityText {param([string]$English,[string]$Portuguese) return $English}

<#
.SYNOPSIS
Supplies the fixture duration without requiring media files or a decoder process.
#>
function Get-ServiceRecordingDurationSeconds {param([string]$Folder) return 10.0}

Import-CheckedFunctions (Join-Path $ma 'Recording_Contexts.ps1') @('Get-RecordingProgramName','Copy-RecordingContextValue','New-EmptyRecordingContext','Complete-RecordingContextValue','Test-RecordingContexts','Read-RecordingContexts','Get-RecordingContextsHash','Update-PlaybackContextList')
Import-CheckedFunctions (Join-Path $ma 'Recording_Selection.ps1') @('Get-DisplayValue','Get-RecordingStartDisplay','Get-RecordingDurationDisplay','Get-RecordingRow')
Import-CheckedFunctions (Join-Path $ma 'Events.ps1') @('Add-EventListContextRow','Format-AnnotationTime','Format-AnnotationObservationsForList')
. (Join-Path $ma 'Tooltip_Layout.ps1')
$temporary=[IO.Path]::GetFullPath((Join-Path ([IO.Path]::GetTempPath()) ('program-name-'+[guid]::NewGuid().ToString('N'))))
$list=New-Object Windows.Forms.ListView
try {
    $folder=Join-Path $temporary '20261126_000000';[void][IO.Directory]::CreateDirectory($folder)
    $context=New-EmptyRecordingContext;$context.Machine='CNC';$context.Work='ORDER-4096';$context.ProgramName='PART-01.NC';$context.Operation='Milling'
    $entry=[pscustomobject]@{id='initial';timestamp_seconds=0.0;context=$context}
    $metadata=[pscustomobject]@{StartTime='2026-11-26T00:00:00Z';DurationSeconds=10;Mode='VIDEO';ProgramName='META.NC';Context=$context}
    $metadata | ConvertTo-Json -Depth 30 | Set-Content -LiteralPath (Join-Path $folder 'metadata.json') -Encoding UTF8
    [pscustomobject]@{schema_version=1;time_reference='playback_seconds';contexts=@($entry)} | ConvertTo-Json -Depth 30 | Set-Content -LiteralPath (Join-Path $folder 'contexts.json') -Encoding UTF8
    $original=Get-FileHash -LiteralPath (Join-Path $folder 'contexts.json')
    $row=Get-RecordingRow 1 '20261126_000000' $temporary
    if($row.Values[4] -ne 'PART-01.NC'){throw 'Recording list uses the wrong program field.'}
    'PASS: PowerShell recording list uses ProgramName rather than Work.'
    $state=[pscustomobject]@{RecordingStart=$null;CollapsedEventContexts=@{};List=$list;Path=(Join-Path $folder 'video_000001.mp4');Duration=10}
    Add-EventListContextRow $state $entry 10 @()
    if($list.Items[0].SubItems[6].Text -ne 'PART-01.NC | Milling'){throw 'Event context/program row uses the wrong field.'}
    'PASS: Event context/program row uses ProgramName.'
    $dialog=[pscustomobject]@{Tag=[pscustomobject]@{State=$state;List=$list;Hash=''}}
    Update-PlaybackContextList $dialog
    if($list.Items[0].SubItems[4].Text -ne 'PART-01.NC'){throw 'Context/program list uses the wrong field.'}
    'PASS: Context/program list uses ProgramName.'
    if((Get-RecordingProgramName ([pscustomobject]@{Work='ONLY-WORK'})) -ne ''){throw 'Work was substituted for an unknown program.'}
    if((Get-RecordingProgramName ([pscustomobject]@{Work='ONLY-WORK'}) $metadata) -ne 'META.NC'){throw 'Explicit metadata ProgramName fallback failed.'}
    if((Get-FileHash -LiteralPath (Join-Path $folder 'contexts.json')).Hash -ne $original.Hash -or $context.Work -ne 'ORDER-4096'){throw 'Reading the list modified source context data.'}
    'PASS: Metadata fallback, unknown program and Work preservation.'
    $legacyFolder=Join-Path $temporary 'legacy';[void][IO.Directory]::CreateDirectory($legacyFolder)
    $legacy=New-EmptyRecordingContext;$legacy.Work='LEGACY-WORK';$legacy.PSObject.Properties.Remove('ProgramName')
    [pscustomobject]@{schema_version=1;time_reference='playback_seconds';contexts=@([pscustomobject]@{id='initial';timestamp_seconds=0.0;context=$legacy})} | ConvertTo-Json -Depth 30 | Set-Content -LiteralPath (Join-Path $legacyFolder 'contexts.json') -Encoding UTF8
    [pscustomobject]@{ProgramName='LEGACY.NC'} | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $legacyFolder 'metadata.json') -Encoding UTF8
    $legacyHash=(Get-FileHash -LiteralPath (Join-Path $legacyFolder 'contexts.json')).Hash
    $restored=@(Read-RecordingContexts $legacyFolder)
    if((Get-RecordingProgramName $restored[0].context) -ne 'LEGACY.NC' -or $restored[0].context.Work -ne 'LEGACY-WORK'){throw 'Legacy program metadata was not recovered independently of Work.'}
    if((Get-FileHash -LiteralPath (Join-Path $legacyFolder 'contexts.json')).Hash -ne $legacyHash){throw 'Legacy context was rewritten during display.'}
    'PASS: Legacy event contexts recover metadata ProgramName without rewriting recording files.'
}
finally {
    $list.Dispose()
    # Delete only the isolated temporary fixture tree created by this test.
    if([IO.Path]::GetDirectoryName($temporary) -eq [IO.Path]::GetTempPath().TrimEnd('\','/')){Remove-Item -LiteralPath $temporary -Recurse -Force}
}
