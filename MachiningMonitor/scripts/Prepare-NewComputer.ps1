#Requires -Version 5.1
[CmdletBinding(SupportsShouldProcess, ConfirmImpact='High')]
param(
    [string]$DataHome = 'C:\ProgramData\MachiningMonitor',
    [Parameter(Mandatory)][string]$TargetAccount,
    [Parameter(Mandatory)][switch]$ConfirmNewIdentity
)
. "$PSScriptRoot\Common.ps1"
$homePath = Get-FullDirectory $DataHome
if (-not $ConfirmNewIdentity) { throw 'Confirme que esta a preparar a COPIA no destino ou uma mudanca deliberada de conta.' }
$sid = Resolve-AccountSid $TargetAccount
$settingsPath = Join-Path $homePath 'appsettings.Local.json'
if (-not (Test-Path -LiteralPath $settingsPath)) { throw 'Copie primeiro a pasta persistente completa para o destino.' }
Assert-Stopped $homePath
$settings = Read-Json $settingsPath
if ($settings.Ingestion.DataDirectory -and [IO.Path]::GetFullPath($settings.Ingestion.DataDirectory) -ne (Join-Path $homePath 'data')) {
    throw 'A pasta de dados difere de DataHome\data. Ajuste a copia para esse caminho antes de continuar.'
}
$configDirectory = Get-FullDirectory (Join-Path $homePath 'data\recording-config')
$drafts = @()
if (Test-Path -LiteralPath $configDirectory) {
    foreach ($file in Get-ChildItem -LiteralPath $configDirectory -Filter '*.json' -File) {
        if ($file.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Configuracao por ligacao nao suportada.' }
        $config = Read-Json $file.FullName
        # Preserve names, identities, URLs and capture settings; remove only obsolete ciphertext.
        Set-Field $config 'AudioRtspPassword' $null
        Set-Field $config 'HasAudioRtspPassword' $false
        foreach ($camera in $config.Cameras) { Set-Field $camera 'Password' $null; Set-Field $camera 'HasPassword' $false }
        foreach ($profile in $config.AudioRtspProfiles) { Set-Field $profile 'AudioRtspPassword' $null; Set-Field $profile 'HasPassword' $false }
        Set-Field $config 'Enabled' $false
        $drafts += [pscustomobject]@{ Path=$file.FullName; Value=$config }
    }
}
if ($PSCmdlet.ShouldProcess($homePath, 'Preparar copia para nova identidade Windows; retirar segredos antigos e desativar gravacao ate reconfiguracao')) {
    Assert-Administrator
    $backup = Backup-Metadata $homePath
    foreach ($draft in $drafts) { Write-Json $draft.Path $draft.Value }
    $keyPath = Join-Path $homePath 'data\keys'
    if (Test-Path -LiteralPath $keyPath) {
        # The full original ring is preserved in the verified backup outside the active data directory.
        $archiveName = 'keys-anteriores-' + [guid]::NewGuid().ToString('N')
        Rename-Item -LiteralPath $keyPath -NewName $archiveName
    }
    Write-Json (Join-Path $homePath 'deployment-identity.json') ([ordered]@{
        Computer=$env:COMPUTERNAME; AccountSid=$sid.Value; Account=$TargetAccount
        PreparedForNewIdentity=$true; PreparedAtUtc=[DateTime]::UtcNow.ToString('o'); Backup=$backup
    })
    Write-Host 'Preparacao concluida. Reintroduza as palavras-passe e ative a gravacao na pagina apos instalar.'
    Write-Host 'Chaves dos Drivers: os hashes foram preservados. Use a chave original conhecida ou substitua-a na pagina e atualize os Drivers.'
}
