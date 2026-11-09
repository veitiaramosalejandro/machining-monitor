param([Parameter(Mandatory)][string]$Ma319Directory, [Parameter(Mandatory)][string]$RecordingsDirectory)
$ErrorActionPreference='Stop'
$moduleRoot=(Resolve-Path -LiteralPath $Ma319Directory).Path
# Read the original v319 function definitions without importing its desktop entry points.
$wanted=@('Copy-RecordingContextValue','New-EmptyRecordingContext','Complete-RecordingContextValue','Test-RecordingContexts',
 'Test-QualityAnnotation','Test-AnnotationParameters','Test-EventOccurrences','Get-EventOccurrenceOptions','Get-QualityText',
 'Read-QualityAnnotations','Read-RecordingContexts','Copy-EventParameterObject','Resolve-EventFields','Get-EventFieldBaseline',
 'Get-LegacyEventFieldChanges','Resolve-EventParameters','Get-EventParameterMask','Get-EventParameterBaseline','Move-AutoParameterObservations',
 'Select-PlaybackReference')
$loaded=@{}
foreach($file in @('Recording_Contexts.ps1','Events.ps1','Event_Occurrences.ps1','Reference_Selection.ps1')){
    $tokens=$null;$errors=$null
    $ast=[Management.Automation.Language.Parser]::ParseFile((Join-Path $Ma319Directory $file),[ref]$tokens,[ref]$errors)
    if($errors.Count){throw ('v319 syntax errors: '+$file)}
    foreach($fn in $ast.FindAll({param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst]},$true)){
        if($fn.Name -in $wanted){
            # Detached AST functions have no module path; preserve the original module-root binding.
            $definition=$fn.Extent.Text.Replace('$PSScriptRoot',("'"+$moduleRoot.Replace("'","''")+"'"))
            . ([scriptblock]::Create($definition));$loaded[$fn.Name]=$true
        }
    }
}
foreach($name in $wanted){if(-not $loaded.ContainsKey($name)){throw ('Missing v319 function: '+$name)}}
$script:UiLanguage='pt'
$count=0
foreach($file in Get-ChildItem -LiteralPath $RecordingsDirectory -Recurse -Filter metadata.json -File){
    $folder=$file.DirectoryName
    $metadata=Get-Content -LiteralPath $file.FullName -Raw | ConvertFrom-Json
    $contexts=@(Read-RecordingContexts $folder)
    $events=@(Read-QualityAnnotations (Join-Path $folder 'events.json'))
    Test-RecordingContexts $contexts
    foreach($event in $events){Test-QualityAnnotation $event}
    if($metadata.PSObject.Properties['Context']){throw 'Context duplicated in metadata.json'}
    $count++
}
if(-not $count){throw 'No recording artifacts were found.'}
Write-Output ('PASS: '+$count+' recording folders read and validated by the complete MA v319 readers, including event/parameter inheritance.')
