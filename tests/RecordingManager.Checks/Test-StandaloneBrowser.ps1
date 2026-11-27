param([string]$MaFolder=(Join-Path $PSScriptRoot '../../MachiningMonitor.Core/Compatibility/PowerShell366/MA'))
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.Windows.Forms,System.Drawing
# Load the same browser dependencies as the manager, without replacing duration functions.
. (Join-Path $MaFolder 'Language.ps1')
. (Join-Path $MaFolder 'Recording_Selection.ps1')
$temporary=Join-Path ([IO.Path]::GetTempPath()) ('browser-'+[guid]::NewGuid().ToString('N'))
try {
    $folder=Join-Path $temporary '20261126_000000'
    [void][IO.Directory]::CreateDirectory($folder)
    $context=New-EmptyRecordingContext
    $context.ProgramName='ACTUAL-PROGRAM.NC';$context.Work='WORK-ORDER'
    $metadata=[pscustomobject]@{StartTime='2026-11-26T00:00:00Z';DurationSeconds=10;Mode='AUDIO';Context=$context}
    $metadata | ConvertTo-Json -Depth 30 | Set-Content -LiteralPath (Join-Path $folder 'metadata.json') -Encoding UTF8
    $row=Get-RecordingRow 1 '20261126_000000' $temporary
    if($row.Values[4] -ne 'ACTUAL-PROGRAM.NC'){throw 'Program column does not use ProgramName.'}
    if($row.Values[2] -notmatch '10'){throw 'Metadata duration was not formatted.'}
    $metadata | Add-Member NoteProperty RecordingServiceVersion 57
    $metadata | Add-Member NoteProperty RecordingState 'completed'
    $metadata | Add-Member NoteProperty DriverEndedAtUtc '2026-11-26T00:00:10Z'
    $metadata | ConvertTo-Json -Depth 30 | Set-Content -LiteralPath (Join-Path $folder 'metadata.json') -Encoding UTF8
    if((Get-ServiceRecordingDurationSeconds $folder) -ne 10){throw 'Service duration helper is unavailable or incorrect.'}
    $row=Get-RecordingRow 1 '20261126_000000' $temporary
    if($row.Values[4] -ne 'ACTUAL-PROGRAM.NC'){throw 'Service recording program column is incorrect.'}
    'PASS: Standalone browser loads real duration helpers and lists legacy/service recordings using ProgramName.'
} finally {
    # The fixture contains only the temporary metadata created by this check.
    if(Test-Path -LiteralPath (Join-Path $temporary '20261126_000000/metadata.json')){[IO.File]::Delete((Join-Path $temporary '20261126_000000/metadata.json'))}
    if([IO.Directory]::Exists((Join-Path $temporary '20261126_000000'))){[IO.Directory]::Delete((Join-Path $temporary '20261126_000000'))}
    if([IO.Directory]::Exists($temporary)){[IO.Directory]::Delete($temporary)}
}
