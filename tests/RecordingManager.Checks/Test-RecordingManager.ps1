#Requires -Version 7.0
param([string]$Url='https://localhost:7445')
$ErrorActionPreference='Stop'
if(([uri]$Url).Host -notin @('localhost','127.0.0.1') -or ([uri]$Url).Scheme -ne 'https'){throw 'Este teste só pode usar HTTPS local.'}
$project=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../MachiningMonitor.RecordingManager'))
$fixtureName='Validacao_Web_'+[guid]::NewGuid().ToString('N').Substring(0,8)+" d'áudio"
$fixture=Join-Path $project ('Recordings/'+$fixtureName)
[void][IO.Directory]::CreateDirectory($fixture)
$report=New-Object 'Collections.Generic.List[string]'
function Assert($Condition,[string]$Message){if(-not $Condition){throw ('FAIL: '+$Message)};$report.Add('PASS: '+$Message)}
function Request([string]$Path,[string]$Method='GET',$Data=$null,[int]$Expected=200){
    $args=@{Uri=($Url+$Path);Method=$Method;SkipCertificateCheck=$true;SkipHttpErrorCheck=$true;WebSession=$script:session;Headers=@{'X-RecordingManager'='1'};TimeoutSec=60}
    if($null -ne $Data){$args.ContentType='application/json';$args.Body=ConvertTo-Json -InputObject $Data -Depth 60 -Compress}
    $response=Invoke-WebRequest @args
    if($response.StatusCode -ne $Expected){throw ($Method+' '+$Path+' => '+$response.StatusCode+' '+$response.Content)}
    if($response.Content){try{return ($response.Content | ConvertFrom-Json)}catch{return $response.Content}}
}
$ffmpeg=Join-Path $project 'Tools/FFmpeg/ffmpeg.exe'
function Encode([string[]]$Items){& $ffmpeg @Items 2>&1 | Out-Null;if($LASTEXITCODE -ne 0){throw 'FFmpeg falhou ao criar a sessão de teste.'}}
foreach($index in 0..1){
    $n=$index.ToString('000000')
    Encode @('-nostdin','-v','error','-y','-f','lavfi','-i','testsrc2=size=640x360:rate=25','-f','lavfi','-i','sine=frequency=440:sample_rate=48000','-t','2','-c:v','libx264','-pix_fmt','yuv420p','-c:a','aac','-movflags','+faststart',(Join-Path $fixture ('video_'+$n+'.mp4')))
    Encode @('-nostdin','-v','error','-y','-f','lavfi','-i','aevalsrc=0.1*sin(2*PI*440*t)|0.1*sin(2*PI*880*t):s=48000:d=2','-c:a','pcm_s16le',(Join-Path $fixture ('audio_'+$n+'.wav')))
}
Encode @('-nostdin','-v','error','-y','-f','lavfi','-i','testsrc2=size=320x240:rate=25','-f','lavfi','-i','sine=frequency=660:sample_rate=48000','-t','4','-c:v','libx264','-pix_fmt','yuv420p','-c:a','aac','-movflags','+faststart',(Join-Path $fixture 'camera_02_000000.mp4'))
$context=@{Machine='CNC · validação Web';Operator='Operador';Work='Obra';Part='Peça';PartMaterial='Steel';Operation='Fresagem';Strategy='Roughing';Tool=@{Tool='T1';Type='EndMill';Material='Carbide';HeightMm=10;DiameterMm=12;CornerRadiusMm=0;Flutes=2;RemainingUsePercent=90;UsageTimeAtProgramStartMinutes=0};Parameters=@{StkXY=1;StkZ=1;IncXY=1;IncZ=1;SpindleSpeed=@{ProgrammedRpm=1000;AdjustmentPercent=100;AdjustedRpm=1000};FeedRate=@{ProgrammedMmPerMin=200;AdjustmentPercent=100;AdjustedMmPerMin=200}};Notes='Teste isolado.'}
$meta=@{DurationSeconds=4;Mode='VIDEO_AUDIO';StartTime='2026-11-24T10:00:00Z';EndTime='2026-11-24T10:00:04Z';Context=$context;Cameras=@(@{Name='Câmara principal';VideoFile='video_%06d.mp4'},@{Name='Câmara lateral';VideoFile='camera_02_%06d.mp4'})}
$meta | ConvertTo-Json -Depth 40 | Set-Content -LiteralPath (Join-Path $fixture 'metadata.json') -Encoding utf8
$events=@{schema_version=1;time_reference='playback_seconds';annotations=@(@{id='quality';timestamp_seconds=0.5;quality='Good';occurrence='QualityClassificationChanged';value='4';observations='Qualidade inicial';created_at_utc='2026-11-24T10:00:00Z';event_changes=@{quality=$true;machine_state=$false}})}
$events | ConvertTo-Json -Depth 40 | Set-Content -LiteralPath (Join-Path $fixture 'events.json') -Encoding utf8
$before=(Get-FileHash -LiteralPath (Join-Path $fixture 'events.json')).Hash
$script:session=[Microsoft.PowerShell.Commands.WebRequestSession]::new()
$anonymous=Invoke-WebRequest -Uri ($Url+'/api/libraries/recordings') -SkipCertificateCheck -SkipHttpErrorCheck
Assert ($anonymous.StatusCode -eq 401) 'A biblioteca exige autenticação'
$key=(Get-Content -LiteralPath (Join-Path $project 'Data/initial-access-key.txt') -Raw).Trim()
Request '/api/login' 'POST' @{key=$key} | Out-Null
$csrf=Invoke-WebRequest -Uri ($Url+'/api/logout') -Method Post -WebSession $session -Headers @{'X-RecordingManager'='0'} -SkipCertificateCheck -SkipHttpErrorCheck
Assert ($csrf.StatusCode -eq 403) 'Pedidos de alteração exigem o cabeçalho de proteção'
$options=Request '/api/options'
Assert ($options.occurrences.Count -ge 17) 'Opções de ocorrências da v366 disponíveis'
$entries=@(Request '/api/libraries/recordings')
$entry=@($entries | Where-Object name -eq $fixtureName)[0]
Assert ($null -ne $entry) 'Catálogo encontra a gravação criada'
$base='/api/libraries/recordings/'+$entry.id
$detail=Request $base
Assert ($detail.events[0].quality -eq 4 -and $detail.events[0].value -eq 4) 'Leitura normaliza enumerações numéricas e por nome'
Assert ($before -eq (Get-FileHash -LiteralPath (Join-Path $fixture 'events.json')).Hash) 'Consultar a gravação preserva os ficheiros originais'
$tracks=@(Request ($base+'/tracks'))
Assert ($tracks.Count -eq 3) 'Duas câmaras e áudio externo detetados'
Assert (@($tracks|Where-Object id -eq 'video')[0].parts.Count -eq 2) 'Blocos de vídeo preservam a ordem'
$media=$tracks[0].parts[0].url
$range=Invoke-WebRequest -Uri ($Url+$media) -Headers @{Range='bytes=0-63'} -WebSession $session -SkipCertificateCheck
Assert ($range.StatusCode -eq 206 -and $range.RawContentLength -eq 64) 'Reprodução suporta pedidos parciais HTTPS'
$invalid=[Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes('..')).TrimEnd('=').Replace('+','-').Replace('/','_')
Request ('/api/libraries/recordings/'+$invalid) 'GET' $null 400 | Out-Null
Assert $true 'Travessia de pastas é rejeitada'
$change=@{revision=$detail.revision;payload=@{events=@($detail.events);duration=4}}
$change.payload.events[0].observations='Edição Web · acentuação'
Request ($base+'/events') 'PUT' $change | Out-Null
$detail=Request $base
Assert ($detail.events[0].observations -eq 'Edição Web · acentuação') 'Edição de eventos conserva a codificação e grava os dados'
Request ($base+'/events') 'PUT' $change 409 | Out-Null
Assert $true 'Edição concorrente com revisão antiga é rejeitada'
$detail.contexts[0].context.Operator='Operador Web'
Request ($base+'/contexts') 'PUT' @{revision=$detail.revision;payload=@{contexts=@($detail.contexts);duration=4}} | Out-Null
$detail=Request $base
Assert ($detail.contexts[0].context.Operator -eq 'Operador Web') 'Contexto inicial pode ser editado com as regras da v366'
Request ($base+'/preferences') 'PUT' @{revision=$detail.revision;payload=@{AudioOffsetMs=125;SpectrumChannel='R'}} | Out-Null
$detail=Request $base
Assert ($detail.preferences.AudioOffsetMs -eq 125) 'Preferências de reprodução persistem por gravação'
$filterSettings=$detail.filters
$filterSettings.Enabled=$true;$filterSettings.FilterR=$true;$filterSettings.HighPass=$true
Request ($base+'/filters') 'PUT' @{revision=$detail.revision;payload=$filterSettings} | Out-Null
$detail=Request $base
Assert ($detail.filters.Enabled -and $detail.filters.FilterR -and $detail.filters.HighPass) 'Filtros de vibração persistem no formato original da v366'
$writer=[IO.File]::Open((Join-Path $fixture 'video_000000.mp4'),[IO.FileMode]::Open,[IO.FileAccess]::ReadWrite,[IO.FileShare]::ReadWrite)
try{Request ($base+'/rename') 'POST' @{name=($fixtureName+'_blocked');revision=$detail.revision} 409 | Out-Null}
finally{$writer.Dispose()}
Assert $true 'Operações de gestão são bloqueadas enquanto há um gravador a escrever'
$partName=$fixtureName+'_extraida'
$job=Request ($base+'/jobs/extract') 'POST' @{revision=$detail.revision;payload=@{duration=4;offsetMs=0;includeEvents=$true;parts=@(@{Name=$partName;Start=1;End=3;Context=$detail.contexts[0].context})}} 202
$deadline=[DateTime]::UtcNow.AddSeconds(90)
do {Start-Sleep -Milliseconds 500;$jobs=@(Request '/api/jobs');$finished=@($jobs|Where-Object id -eq $job.id)[0]}while($finished.state -in @('queued','running') -and [DateTime]::UtcNow -lt $deadline)
Assert ($finished.state -eq 'completed') ('Extração de duas câmaras, áudio e eventos: '+$finished.message)
$extracted=@(Request '/api/libraries/extracted'|Where-Object name -eq $partName)[0]
Assert ($null -ne $extracted -and [Math]::Abs($extracted.duration-2) -lt 0.01) 'Extração publicada com a duração correta'
$derived=Request ('/api/libraries/extracted/'+$extracted.id)
Assert ($derived.contexts[0].context.Operator -eq 'Operador Web') 'Extração conserva o contexto inicial'
Assert ((Test-Path -LiteralPath (Join-Path $fixture 'video_000000.mp4'))) 'Extração preserva a gravação de origem'
$durationFiles=@(Get-ChildItem -LiteralPath $fixture -Filter 'video_*.mp4' | Sort-Object Name)+@(Get-ChildItem -LiteralPath $fixture -Filter 'audio_*.wav' | Sort-Object Name)
$signatureText=(@($durationFiles|ForEach-Object {$_.Name+'|'+$_.Length+'|'+$_.LastWriteTimeUtc.Ticks}) -join "`n")
$signature=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($signatureText)))
@{Version=2;Signature=$signature;Blocks=@(@{Block=1;Start=0;Duration=2;OffsetMs=0;Status='Manual'},@{Block=2;Start=2;Duration=2;OffsetMs=0;Status='Manual'})} | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $fixture 'audio_alignment.json') -Encoding utf8
$detail=Request $base
Assert ($detail.alignment.Blocks.Count -eq 2) 'Tabela de alinhamento valida a assinatura dos ficheiros de origem'
$alignedName=$fixtureName+'_alinhada'
$alignedJob=Request ($base+'/jobs/extract') 'POST' @{revision=$detail.revision;payload=@{duration=4;offsetMs=0;alignmentEnabled=$true;includeEvents=$true;parts=@(@{Name=$alignedName;Start=1;End=3;Context=$detail.contexts[0].context})}} 202
$cancelJob=Request ($base+'/jobs/extract') 'POST' @{revision=$detail.revision;payload=@{duration=4;offsetMs=0;includeEvents=$true;parts=@(@{Name=($fixtureName+'_cancelada');Start=0;End=4;Context=$detail.contexts[0].context})}} 202
Request ('/api/jobs/'+$cancelJob.id+'/cancel') 'POST' @{} | Out-Null
$deadline=[DateTime]::UtcNow.AddSeconds(90)
do{Start-Sleep -Milliseconds 500;$jobs=@(Request '/api/jobs');$finished=@($jobs|Where-Object id -eq $alignedJob.id)[0]}while($finished.state -in @('queued','running') -and [DateTime]::UtcNow -lt $deadline)
Assert ($finished.state -eq 'completed') ('Extração usa o fluxo PCM alinhado original: '+$finished.message)
$cancelled=@($jobs|Where-Object id -eq $cancelJob.id)[0]
Assert ($cancelled.state -eq 'cancelled') 'Cancelamento retira um trabalho pendente sem publicar uma gravação incompleta'
$detail=Request $base
$priorAlignment=(Get-FileHash -LiteralPath (Join-Path $fixture 'audio_alignment.json')).Hash
$alignmentJob=Request ($base+'/jobs/align') 'POST' @{revision=$detail.revision;payload=@{}} 202
$deadline=[DateTime]::UtcNow.AddSeconds(90)
do{Start-Sleep -Milliseconds 500;$jobs=@(Request '/api/jobs');$finished=@($jobs|Where-Object id -eq $alignmentJob.id)[0]}while($finished.state -in @('queued','running') -and [DateTime]::UtcNow -lt $deadline)
Assert ($finished.state -eq 'failed' -and $finished.message -match 'referência automática confirmada|No confirmed automatic reference') 'Áudio curto e periódico é enviado para revisão em vez de inventar um alinhamento'
Assert ($priorAlignment -eq (Get-FileHash -LiteralPath (Join-Path $fixture 'audio_alignment.json')).Hash) 'Análise inconclusiva preserva a tabela de alinhamento anterior'
$detail=Request $base
Request ($base+'/rename') 'POST' @{name='../outside';revision=$detail.revision} 400 | Out-Null
Assert $true 'Renomear não permite sair da biblioteca'
$renamed=$fixtureName+'_renomeada'
$rename=Request ($base+'/rename') 'POST' @{name=$renamed;revision=$detail.revision}
$base='/api/libraries/recordings/'+$rename.id
$detail=Request $base
Assert ($detail.name -eq $renamed) 'Renomear conserva os dados e atualiza o catálogo'
$deleted=Request ($base+'/delete') 'POST' @{name=$renamed;revision=$detail.revision}
$removed=@(Request '/api/libraries/recordings/trash')
Assert (@($removed|Where-Object ticket -eq $deleted.ticket).Count -eq 1) 'A área de recuperação apresenta a gravação removida'
Request $base 'GET' $null 404 | Out-Null
Request ('/api/libraries/recordings/restore/'+$deleted.ticket) 'POST' @{} | Out-Null
$detail=Request $base
Assert ($detail.name -eq $renamed) 'Remoção e recuperação conservam a gravação completa'
$report.Add('Fixture retida para inspeção: '+$renamed)
$reportPath=Join-Path $PSScriptRoot 'VALIDACAO.txt'
$report | Set-Content -LiteralPath $reportPath -Encoding utf8
$report
