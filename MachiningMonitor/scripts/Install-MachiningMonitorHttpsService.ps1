#Requires -Version 5.1
[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)][System.Management.Automation.PSCredential]$ServiceCredential,
    [string]$CertificateManifest = 'C:\MachiningMonitor\Certificate\certificate.json',
    [string]$FFmpegPath,
    [string]$RecordingsDirectory,
    [Guid]$MachineId,
    [string]$InstallDirectory = 'C:\MachiningMonitor\Service',
    [string]$DataHome = 'C:\ProgramData\MachiningMonitor',
    [string]$ExistingDataOwner,
    [ValidateRange(1,65535)][int]$Port = 7243,
    [ValidateRange(1,65535)][int]$TcpPort = 7443,
    [string[]]$RemoteAddress = @('LocalSubnet'),
    [switch]$ConfigureOnly,
    [switch]$InitialSetup,
    [switch]$Start
)
. "$PSScriptRoot\Common.ps1"
if ($TcpPort -eq $Port) { throw 'As portas HTTPS e TCP TLS devem ser diferentes.' }
$install = Get-FullDirectory $InstallDirectory
$bundled = Join-Path $install 'Tools\FFmpeg\ffmpeg.exe'
if ($FFmpegPath -and [IO.Path]::GetFullPath($FFmpegPath) -ne $bundled) {
    Write-Host 'FFmpegPath externo ignorado: serao usadas as ferramentas incluidas na publicacao.'
}
$FFmpegPath = $bundled
$homePath = Get-FullDirectory $DataHome
if (-not $RecordingsDirectory) {
    if ($InitialSetup) { $RecordingsDirectory = 'C:\MachiningMonitor\Recordings' }
    else { throw 'Indique -RecordingsDirectory para a maquina existente, ou -InitialSetup para uma instalacao nova.' }
}
$recordings = Get-FullDirectory $RecordingsDirectory
$data = Get-FullDirectory (Join-Path $homePath 'data')
$exe = Join-Path $install 'MachiningMonitor.Service.exe'
$settingsPath = Join-Path $homePath 'appsettings.Local.json'
$bootstrapNeeded = -not (Test-Path -LiteralPath $settingsPath)
if ($bootstrapNeeded -and -not $InitialSetup) { throw 'ProgramData nao existe. Numa instalacao nova use -InitialSetup, sem copiar dados de outro PC.' }
foreach ($file in @($exe, $FFmpegPath, $CertificateManifest)) {
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw "Ficheiro em falta: $file" }
}
if ([IO.Path]::GetFileName($FFmpegPath) -ne 'ffmpeg.exe') { throw 'Indique o caminho completo de ffmpeg.exe.' }
$ffmpeg = (Resolve-Path -LiteralPath $FFmpegPath).Path
if (-not (Test-Path -LiteralPath (Join-Path (Split-Path -Parent $ffmpeg) 'ffprobe.exe'))) { throw 'Coloque tambem ffprobe.exe junto de ffmpeg.exe.' }
$account = $ServiceCredential.UserName
if ($account.StartsWith('.\')) { $account = $env:COMPUTERNAME + $account.Substring(1) }
$sid = Resolve-AccountSid $account
Assert-Stopped $homePath
$existing = Get-CimInstance Win32_Service -Filter "Name='MachiningMonitor'"
if ($existing) {
    if (-not $ConfigureOnly) { throw 'O servico ja existe. Para reconfigurar HTTPS, pare-o e use -ConfigureOnly.' }
    if ($existing.PathName -notin @($exe, ('"' + $exe + '"')) -or (Resolve-AccountSid $existing.StartName).Value -ne $sid.Value) { throw 'Caminho ou conta diferentes do servico existente.' }
} elseif ($ConfigureOnly) { throw '-ConfigureOnly exige um servico ja instalado.' }
$settings = $(if ($bootstrapNeeded) { [pscustomobject]@{ Ingestion=[pscustomobject]@{DataDirectory=$data}; Recording=[pscustomobject]@{} } } else { Read-Json $settingsPath })
$machineConfig = $null
if ($InitialSetup) {
    $configDirectory = Join-Path $data 'recording-config'
    if ((Test-Path -LiteralPath $configDirectory) -and @(Get-ChildItem -LiteralPath $configDirectory -Filter '*.json' -File).Count -gt 0) { throw '-InitialSetup destina-se a uma instalacao sem maquinas configuradas.' }
} else {
    if ($MachineId -eq [Guid]::Empty) { throw 'MachineId nao pode ser vazio.' }
    $hasher = [Security.Cryptography.SHA256]::Create()
    try { $configName = ([BitConverter]::ToString($hasher.ComputeHash([Text.Encoding]::UTF8.GetBytes($MachineId.ToString('D'))))).Replace('-','') + '.json' } finally { $hasher.Dispose() }
    $configPath = Join-Path (Get-FullDirectory (Join-Path $data 'recording-config')) $configName
    if (-not (Test-Path -LiteralPath $configPath)) { throw 'Configuracao da maquina nao encontrada. Confirme MachineId ou use -InitialSetup para importar pela pagina numa instalacao nova.' }
    $machineConfig = Read-Json $configPath
}
if ($settings.Ingestion.DataDirectory -and [IO.Path]::GetFullPath($settings.Ingestion.DataDirectory) -ne $data) { throw 'Ingestion.DataDirectory deve apontar para DataHome\data. Ajuste a copia primeiro.' }
$identityPath = Join-Path $homePath 'deployment-identity.json'
if (Test-Path -LiteralPath $identityPath) {
    $identity = Read-Json $identityPath
    if ($identity.Computer -ne $env:COMPUTERNAME -or $identity.AccountSid -ne $sid.Value) { throw 'Conta/PC diferentes da preparacao anterior. Reveja a transferencia dos segredos.' }
} elseif (Test-Path -LiteralPath (Join-Path $data 'keys')) {
    if (-not $ExistingDataOwner -or (Resolve-AccountSid $ExistingDataOwner).Value -ne $sid.Value) {
        throw 'Para dados existentes, indique -ExistingDataOwner com a conta ORIGINAL e use essa mesma conta. Para nova identidade, execute Prepare-NewComputer.ps1 primeiro.'
    }
}
$manifest = Read-Json $CertificateManifest
if ($manifest.Computer -ne $env:COMPUTERNAME -or $manifest.Thumbprint -notmatch '^[0-9a-fA-F]{40}$') { throw 'Crie o certificado no PC de destino.' }
$cert = Get-Item -LiteralPath ('Cert:\LocalMachine\My\' + $manifest.Thumbprint)
if (-not $cert.HasPrivateKey -or $cert.NotAfter -le (Get-Date) -or $cert.NotBefore -gt (Get-Date)) { throw 'Certificado expirado, ainda nao valido ou sem chave privada.' }
if ($cert.GetNameInfo([Security.Cryptography.X509Certificates.X509NameType]::SimpleName, $false) -ne $manifest.SubjectName) { throw 'Manifesto nao corresponde ao certificado.' }
if (-not (Test-Path -LiteralPath ('Cert:\LocalMachine\Root\' + $cert.Thumbprint))) { throw 'Falta confiar no certificado no proprio servidor.' }
$rsa = [Security.Cryptography.X509Certificates.RSACertificateExtensions]::GetRSAPrivateKey($cert)
try {
    if ($rsa -isnot [Security.Cryptography.RSACng]) { throw 'Use um certificado criado pelo script fornecido com chave CNG.' }
    $privateKeyPath = Join-Path $env:ProgramData ('Microsoft\Crypto\Keys\' + $rsa.Key.UniqueName)
} finally { if ($rsa) { $rsa.Dispose() } }
if (-not (Test-Path -LiteralPath $privateKeyPath)) { throw 'Ficheiro de chave privada CNG nao encontrado.' }
foreach ($variable in 'MACHININGMONITOR_HOME','ASPNETCORE_URLS','DOTNET_URLS','ASPNETCORE_HTTP_PORTS','ASPNETCORE_HTTPS_PORTS') {
    $machineValue = [Environment]::GetEnvironmentVariable($variable, 'Machine')
    if ($machineValue -and ($variable -ne 'MACHININGMONITOR_HOME' -or [IO.Path]::GetFullPath($machineValue) -ne $homePath)) { throw "Reveja a variavel de ambiente da maquina $variable antes da instalacao." }
}
if ($homePath -ne [IO.Path]::GetFullPath((Join-Path $env:ProgramData 'MachiningMonitor'))) { throw 'Este instalador usa a pasta padrao ProgramData\MachiningMonitor.' }
if ($PSCmdlet.ShouldProcess($exe, ('Configurar HTTPS, permissoes, firewall e servico como ' + $account))) {
    Assert-Administrator
    if ($bootstrapNeeded) {
        # Prepare only host settings; the real Windows service account will create its own DPAPI key ring at startup.
        $previousHome = $env:MACHININGMONITOR_HOME
        try {
            $env:MACHININGMONITOR_HOME = $homePath
            & $exe --prepare-local-data
            if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $settingsPath)) { throw 'Falhou a criacao dos dados locais iniciais.' }
        } finally { $env:MACHININGMONITOR_HOME = $previousHome }
        $settings = Read-Json $settingsPath
    }
    New-Item -ItemType Directory -Path $recordings -Force | Out-Null
    # Only these configuration fields change; SQL, API hashes and other settings are retained.
    Set-Field $settings.Ingestion 'DataDirectory' $data
    Set-Field $settings.Recording 'UseBundledFFmpeg' $true
    Set-Field $settings.Recording 'FFmpegPath' 'Tools/FFmpeg/ffmpeg.exe'
    Set-Field $settings 'Kestrel' @{ Endpoints=@{ Https=@{
        Url=('https://0.0.0.0:' + $Port); Certificate=@{ Subject=$manifest.SubjectName; Store='My'; Location='LocalMachine'; AllowInvalid=$false }
    } } }
    # TCP TLS reuses the certificate and account permissions already prepared for HTTPS; it does not change the service identity.
    Set-Field $settings 'DriverSocket' @{ Enabled=$true; ListenAddress='0.0.0.0'; Port=$TcpPort; MaximumConnections=100; CertificateThumbprint=$manifest.Thumbprint }
    $settings.PSObject.Properties.Remove('Urls')
    Write-Json $settingsPath $settings
    if ($machineConfig) {
        Set-Field $machineConfig 'RecordingsDirectory' $recordings
        Set-Field $machineConfig 'Revision' ([long]$machineConfig.Revision + 1)
        Write-Json $configPath $machineConfig
    }
    Grant-Directory $install $sid 'ReadAndExecute'
    Grant-Directory $homePath $sid 'Modify'
    Grant-Directory $recordings $sid 'Modify'
    $keyAcl = Get-Acl -LiteralPath $privateKeyPath
    $keyAcl.AddAccessRule((New-Object Security.AccessControl.FileSystemAccessRule($sid, 'Read', 'Allow')))
    Set-Acl -LiteralPath $privateKeyPath -AclObject $keyAcl
    if (-not ('MachiningMonitorServiceRights' -as [type])) { Add-Type -Path "$PSScriptRoot\ServiceAccountRights.cs" }
    [MachiningMonitorServiceRights]::GrantLogonAsService($sid.Value)
    if (-not $existing) {
        New-Service -Name MachiningMonitor -DisplayName 'Machining Monitor' -Description 'Machining Monitor - aquisicao e gravacao HTTPS.' -BinaryPathName ('"' + $exe + '"') -StartupType Automatic -Credential $ServiceCredential | Out-Null
    }
    & sc.exe failure MachiningMonitor reset= 86400 actions= restart/60000/restart/60000/restart/60000 | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Servico criado/configurado, mas a recuperacao falhou.' }
    $ruleName = 'MachiningMonitor-HTTPS-' + $Port
    $rule = Get-NetFirewallRule -Name $ruleName -ErrorAction SilentlyContinue
    if ($rule) {
        $filter = $rule | Get-NetFirewallPortFilter
        if ($filter.LocalPort -ne [string]$Port -or $filter.Protocol -notin @('TCP','6')) { throw 'Regra de firewall existente nao corresponde a porta/protocolo.' }
        $rule | Set-NetFirewallRule -Enabled True -Profile Domain,Private -RemoteAddress $RemoteAddress
    } else {
        New-NetFirewallRule -Name $ruleName -DisplayName ('MachiningMonitor HTTPS ' + $Port) -Direction Inbound -Action Allow -Protocol TCP -LocalPort $Port -Profile Domain,Private -RemoteAddress $RemoteAddress | Out-Null
    }
    # A separate rule preserves HTTPS for existing Drivers and applies the same network restriction to the new transport.
    $tcpRuleName = 'MachiningMonitor-TLS-' + $TcpPort
    $tcpRule = Get-NetFirewallRule -Name $tcpRuleName -ErrorAction SilentlyContinue
    if ($tcpRule) {
        $tcpFilter = $tcpRule | Get-NetFirewallPortFilter
        if ($tcpFilter.LocalPort -ne [string]$TcpPort -or $tcpFilter.Protocol -notin @('TCP','6')) { throw 'Regra TCP TLS existente nao corresponde a porta/protocolo.' }
        $tcpRule | Set-NetFirewallRule -Enabled True -Profile Domain,Private -RemoteAddress $RemoteAddress
    } else {
        New-NetFirewallRule -Name $tcpRuleName -DisplayName ('MachiningMonitor TCP TLS ' + $TcpPort) -Direction Inbound -Action Allow -Protocol TCP -LocalPort $TcpPort -Profile Domain,Private -RemoteAddress $RemoteAddress | Out-Null
    }
    Write-Json $identityPath ([ordered]@{Computer=$env:COMPUTERNAME; AccountSid=$sid.Value; Account=$account; ConfiguredAtUtc=[DateTime]::UtcNow.ToString('o')})
    if ($InitialSetup) {
        Write-Host "Servico preparado sem copiar ProgramData. Consulte a chave inicial em $homePath\initial-access-key.txt, entre na pagina e importe a configuracao."
    } else { Write-Host "Servico configurado. Pasta das proximas gravacoes da maquina $MachineId : $recordings" }
    Write-Host 'Os caminhos das gravacoes historicas nao foram alterados nem os ficheiros movidos.'
    if ($Start) {
        Start-Service MachiningMonitor
        (Get-Service MachiningMonitor).WaitForStatus('Running', [TimeSpan]::FromSeconds(60))
    }
    Get-Service MachiningMonitor
}
