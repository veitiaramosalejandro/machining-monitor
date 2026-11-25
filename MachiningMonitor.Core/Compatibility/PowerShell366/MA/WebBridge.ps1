# Headless adapter for the bundled v366 functions. No WinForms entry point is executed.
# Request and response travel over stdin/stdout; never interpolate user data into code.
#Requires -Version 5.1
$ErrorActionPreference='Stop'
[Console]::InputEncoding=New-Object Text.UTF8Encoding($false)
[Console]::OutputEncoding=New-Object Text.UTF8Encoding($false)
$request=[Console]::In.ReadToEnd() | ConvertFrom-Json
$script:UiLanguage='pt'
$script:LegacyRoot=$PSScriptRoot
$temporary=if($request.temporaryPath){[string]$request.temporaryPath}else{Join-Path ([IO.Path]::GetTempPath()) ('ma-web-'+[guid]::NewGuid().ToString('N'))}
$script:AlignmentCancelPath=[string]$request.cancelPath
$script:AlignmentStatusPath=Join-Path $temporary 'progress.json'
[void][IO.Directory]::CreateDirectory($temporary)
try {
    # Only trusted, bundled top-level function definitions are imported. This avoids
    # startup code, dot-sourced UI scripts and creation of native player windows.
    foreach($file in Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.ps1' | Where-Object Name -ne 'WebBridge.ps1' | Sort-Object Name){
        $tokens=$null;$parseErrors=$null
        $ast=[Management.Automation.Language.Parser]::ParseFile($file.FullName,[ref]$tokens,[ref]$parseErrors)
        foreach($statement in $ast.EndBlock.Statements){
            if($statement -is [Management.Automation.Language.FunctionDefinitionAst]){
                . ([scriptblock]::Create($statement.Extent.Text.Replace('$PSScriptRoot','$script:LegacyRoot')))
            }
        }
    }
    # This module initializes only the shared header reader and its duration cache.
    . (Join-Path $script:LegacyRoot 'Recording_Duration.ps1')
    
    <#
    .SYNOPSIS
    Finds playback executable for the v366 recording compatibility workflow.
    #>
    function Find-PlaybackExecutable { param([string]$Name) if($Name -eq 'ffmpeg.exe'){return [string]$request.ffmpeg}; throw 'Ferramenta não disponível no motor Web.' }
    
    <#
    .SYNOPSIS
    Returns ui text for the v366 recording compatibility workflow.
    #>
    function Get-UiText { param([string]$Text) return $Text }

    <#
    .SYNOPSIS
    Compiles shared alignment source in memory so legacy CodeDOM does not receive a long source filename.
    #>
    function Initialize-WebAlignmentType {
        param([string]$Name,[string]$FileName)
        if($Name -as [type]){return}
        $path=Join-Path $script:LegacyRoot $FileName
        if($path.Length -ge 250 -and $path -match '^[A-Za-z]:\\'){$path='\\?\'+$path}
        Add-Type -TypeDefinition ([IO.File]::ReadAllText($path))
    }

    <#
    .SYNOPSIS
    Initializes the original bounded alignment stream from the single shared compatibility source.
    #>
    function Initialize-AlignmentStreamType {
        Initialize-WebAlignmentType 'MachiningMonitor.AlignmentAudioStream235' 'Audio_Alignment_Stream.cs'
    }
    
    <#
    .SYNOPSIS
    Returns event occurrence options for the v366 recording compatibility workflow.
    #>
    function Get-EventOccurrenceOptions { return @($request.contracts.allOccurrences) }
    
    <#
    .SYNOPSIS
    Returns machine states for the v366 recording compatibility workflow.
    #>
    function Get-MachineStates { return [pscustomobject]@{default='Idle';states=@($request.contracts.states)} }
    
    <#
    .SYNOPSIS
    Returns machine activities for the v366 recording compatibility workflow.
    #>
    function Get-MachineActivities { return [pscustomobject]@{default='Idle';activities=@($request.contracts.activities)} }
    
    <#
    .SYNOPSIS
    Converts recording quality value for the v366 recording compatibility workflow.
    #>
    function Convert-RecordingQualityValue {
        param($Value)
        if($null -eq $Value -or [string]::IsNullOrWhiteSpace([string]$Value)){return 0}
        $found=@($request.contracts.qualities | Where-Object { $_.id -ieq [string]$Value -or [string]$_.value -eq [string]$Value })
        if($found.Count -ne 1){throw 'Classificação de qualidade inválida.'};return [int]$found[0].value
    }
    
    <#
    .SYNOPSIS
    Converts recording event enums for the v366 recording compatibility workflow.
    #>
    function Convert-RecordingEventEnums {
        param($Item)
        if($Item.PSObject.Properties['quality']){$Item.quality=Convert-RecordingQualityValue $Item.quality}
        if($Item.occurrence -eq 'QualityClassificationChanged' -and $null -ne $Item.value){$Item.value=Convert-RecordingQualityValue $Item.value}
        if($Item.occurrence -in @('MachineStateChanged','MachineActivityChanged')){
            $options=if($Item.occurrence -eq 'MachineStateChanged'){@($request.contracts.states)}else{@($request.contracts.activities)}
            $found=@($options | Where-Object { $_.id -ieq [string]$Item.value -or [string]$_.value -eq [string]$Item.value })
            if($found.Count -ne 1){throw 'Estado ou atividade inválidos.'};$Item.value=[string]$found[0].id
        }
    }
    
    <#
    .SYNOPSIS
    Processes split export input for the v366 recording compatibility workflow.
    #>
    function Process-SplitExportInput { param($Progress) if($script:AlignmentCancelPath -and [IO.File]::Exists($script:AlignmentCancelPath)){throw 'Extração cancelada.'} }
    
    <#
    .SYNOPSIS
    Updates split export progress for the v366 recording compatibility workflow.
    #>
    $script:BaseProgress=(Get-Command Update-SplitExportProgress).ScriptBlock
    
    <#
    .SYNOPSIS
    Updates split export progress for the v366 recording compatibility workflow.
    #>
    function Update-SplitExportProgress {
        param($Progress,$Seconds=0,[switch]$Complete)
        if($null -eq $Progress){return}
        & $script:BaseProgress $Progress $Seconds -Complete:$Complete
        Publish-AlignmentStatus ([string]$Progress.Tag.Label.Text) ([double]$Progress.Tag.Bar.Value) -Done:$Complete -Success:$Complete
    }
    $script:BaseMediaProcess=(Get-Command Start-PlaybackProcess).ScriptBlock
    $script:BaseSplitEncoder=(Get-Command Invoke-SplitEncoder).ScriptBlock
    $script:BaseSeekPlan=(Get-Command Get-SplitMediaSeekPlan).ScriptBlock
    $script:AlignedProcesses=New-Object 'Collections.Generic.List[object]'

    <#
    .SYNOPSIS
    Starts a headless media process using the shared bounded alignment stream when required.
    #>
    function Start-PlaybackProcess {
        param([string]$Executable,[string[]]$Items,[switch]$PipeInput,[switch]$PipeOutput,[switch]$QualityClock)
        $plan=New-AlignmentProcessInputs $Items
        try{
            $process=& $script:BaseMediaProcess $Executable $plan.Items -PipeInput:$PipeInput -PipeOutput:$PipeOutput -QualityClock:$QualityClock
            if($plan.Streams.Count){$process|Add-Member NoteProperty AlignmentStreams $plan.Streams -Force;$script:AlignedProcesses.Add($process)}
            return $process
        }catch{foreach($stream in $plan.Streams){$stream.Dispose()};throw}
    }

    <#
    .SYNOPSIS
    Releases aligned input pipes after each extraction encoder completes or fails.
    #>
    function Invoke-SplitEncoder {
        param($Executable,[string[]]$Arguments,$Progress=$null,[double]$DurationSeconds=0,[string]$FileName='')
        try{& $script:BaseSplitEncoder $Executable $Arguments $Progress -DurationSeconds $DurationSeconds -FileName $FileName}
        finally{foreach($process in $script:AlignedProcesses){Close-AlignmentProcessInputs $process};$script:AlignedProcesses.Clear()}
    }

    <#
    .SYNOPSIS
    Uses the validated per-block PCM alignment plan before applying an extraction interval.
    #>
    function Get-SplitMediaSeekPlan {
        param([string]$Path,[double]$Start,[int]$OffsetMs=0)
        if([IO.File]::Exists($Path+'.alignment.json')){
            $plan=Get-AlignmentInputPlan $Path $Start
            return @{InputArguments=$plan.Items;OutputStart=$plan.Trim;InputStart=$Start;TemporaryPath=$plan.Temp}
        }
        return (& $script:BaseSeekPlan $Path $Start $OffsetMs)
    }
    $folder=[string]$request.folder
    $eventsPath=Join-Path $folder 'events.json'
    $payload=$request.payload
    $result=$null
    switch([string]$request.operation){
        'durations' {
            $result=[ordered]@{}
            foreach($name in @($payload.files)){
                if([IO.Path]::GetFileName([string]$name) -ne [string]$name){throw 'Nome multimédia inválido.'}
                $file=Get-Item -LiteralPath (Join-Path $folder ([string]$name))
                $result[[string]$name]=Get-RecordedFileSeconds $file ($file.Extension -ne '.wav')
            }
        }
        'options' {
            $enums=Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Context_EnumOptions.json') -Raw -Encoding UTF8 | ConvertFrom-Json
            $result=[ordered]@{occurrences=@(Get-EventOccurrenceOptions);states=(Get-MachineStates).states;activities=(Get-MachineActivities).activities;contextEnums=$enums}
        }
        'inspect' {
            # Legacy import and normalization are performed on a snapshot, so browsing
            # never migrates or rewrites the original files.
            foreach($name in @('metadata.json','contexts.json','events.json','quality_annotations.json')){
                $source=Join-Path $folder $name
                if(Test-Path -LiteralPath $source -PathType Leaf){Copy-Item -LiteralPath $source -Destination (Join-Path $temporary $name)}
            }
            $contexts=@(Read-RecordingContexts $temporary)
            $events=@(Read-QualityAnnotations (Join-Path $temporary 'events.json'))
            $result=[ordered]@{contexts=$contexts;events=$events;filters=(New-VibrationSettings $folder);alignment=(Read-AlignmentManifest $folder)}
        }
        'events' {
            $items=@($payload.events)
            $ids=@{}
            foreach($item in $items){
                Convert-RecordingEventEnums $item
                Test-QualityAnnotation $item
                if($ids.ContainsKey($item.id)){throw 'ID de evento duplicado.'};$ids[$item.id]=$true
                if([double]$item.timestamp_seconds -gt [double]$payload.duration){throw 'O evento excede a duração da gravação.'}
            }
            Save-QualityAnnotations $eventsPath $items
            $result=@(Read-QualityAnnotations $eventsPath)
        }
        'contexts' {
            $entries=@($payload.contexts)
            Test-RecordingContexts $entries ([double]$payload.duration)
            # Preserve legacy intentions against the old baseline before replacing it.
            $events=@(Read-QualityAnnotations $eventsPath)
            if(Test-Path -LiteralPath $eventsPath){Save-QualityAnnotations $eventsPath $events}
            Write-RecordingContexts $folder $entries ([double]$payload.duration)
            $result=@(Read-RecordingContexts $folder)
        }
        'filters' {
            $settings=@{}
            foreach($property in $payload.PSObject.Properties){$settings[$property.Name]=$property.Value}
            if($settings.Enabled -and -not $settings.FilterL -and -not $settings.FilterR){throw 'Selecione pelo menos um canal para filtrar.'}
            Save-RecordingVibrationSettings $temporary $settings
            $validated=New-VibrationSettings $temporary
            if($validated.LoadWarning){throw $validated.LoadWarning}
            Save-RecordingVibrationSettings $folder $settings
            $result=New-VibrationSettings $folder
        }
        'project' {
            $contexts=@(Read-RecordingContexts $folder)
            $events=@(Read-QualityAnnotations $eventsPath)
            $result=Get-ProjectedRecordingContextAt $contexts $events ([double]$payload.position)
        }
        {$_ -in @('extract','align')} {
            $video=@(Get-RecordingFiles $folder 'video' 'mp4')
            $audio=@(Get-RecordingFiles $folder 'audio' 'wav')
            $videoList=Join-Path $temporary 'video.ffconcat';$audioList=Join-Path $temporary 'audio.ffconcat'
            $tracks=@(Get-PlaybackCameraTracks $folder $temporary)
            if($video.Count){Write-PlaybackList $video (Join-Path $folder 'video_segments.csv') $videoList}
            if($audio.Count){Write-PlaybackList $audio (Join-Path $folder 'audio_segments.csv') $audioList}
            if($_ -eq 'align'){
                if(-not $video.Count -or -not $audio.Count){throw 'O alinhamento exige áudio externo e áudio da câmara.'}
                Initialize-WebAlignmentType 'MachiningMonitor.AudioAlignment234' 'Audio_Alignment.cs'
                $result=Invoke-RecordingAlignment $folder $videoList $audioList -Executable ([string]$request.ffmpeg)
            }else{
                if($payload.alignmentEnabled -and $audio.Count){
                    $effective=Join-Path $temporary 'aligned.ffconcat'
                    Set-AlignmentPlaybackList $folder $audioList $effective $true
                    $audioList=$effective
                }
                $metadata=[pscustomobject]@{}
                $metaPath=Join-Path $folder 'metadata.json'
                if(Test-Path -LiteralPath $metaPath){$metadata=Get-Content -LiteralPath $metaPath -Raw -Encoding UTF8 | ConvertFrom-Json}
                $state=[pscustomobject]@{Duration=[double]$payload.duration;Path=$eventsPath;Split=[pscustomobject]@{
                    Folder=$folder;Metadata=$metadata;HasVideo=($video.Count -gt 0);HasAudio=($audio.Count -gt 0)
                    VideoList=$videoList;AudioList=$audioList;CameraTracks=$tracks;OffsetMs=[int]$payload.offsetMs}}
                $parts=@($payload.parts)
                if(-not $parts.Count){throw 'Defina pelo menos um intervalo.'}
                $contexts=@(Read-RecordingContexts $folder);$items=@(Read-QualityAnnotations $eventsPath)
                foreach($part in $parts){
                    if(-not $part.Context){$context=Get-ProjectedRecordingContextAt $contexts $items ([double]$part.Start);$part|Add-Member NoteProperty Context $context.context -Force}
                }
                $tag=@{Label=[pscustomobject]@{Text='A preparar extração…'};FileLabel=[pscustomobject]@{Text=''};Percent=[pscustomobject]@{Text=''};Bar=[pscustomobject]@{Value=0};TotalWork=0.0;ProcessedWork=0.0;CompletedWork=0.0;FileDuration=0.0;FileName='';TimeCompleted=$false;CancelRequested=$false}
                $progress=[pscustomobject]@{Tag=$tag}
                Export-SplitParts $state $parts ([string]$request.destination) $progress -IncludeAnnotations ([bool]$payload.includeEvents)
                $result=[ordered]@{names=@($parts | ForEach-Object Name)}
            }
        }
        default {throw 'Operação desconhecida.'}
    }
    [Console]::Write((ConvertTo-Json -InputObject $result -Depth 60 -Compress))
}catch{
    [Console]::Error.WriteLine($_.Exception.Message+[Environment]::NewLine+$_.ScriptStackTrace)
    exit 1
}finally{
    if($script:AlignedProcesses){foreach($process in $script:AlignedProcesses){Close-AlignmentProcessInputs $process}}
    if([IO.Directory]::Exists($temporary)){[IO.Directory]::Delete($temporary,$true)}
}
