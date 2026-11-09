#Requires -Version 5.1
#Requires -RunAsAdministrator
[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)][string]$ExecutablePath,
    [System.Management.Automation.PSCredential]$Credential,
    [switch]$Start
)
$ErrorActionPreference = 'Stop'
$exe = (Resolve-Path -LiteralPath $ExecutablePath).Path
if ((Split-Path -Leaf $exe) -ne 'MachiningMonitor.Service.exe' -or -not (Test-Path -LiteralPath $exe -PathType Leaf)) {
    throw 'Indique o MachiningMonitor.Service.exe da pasta publicada.'
}
if (Get-Service -Name MachiningMonitor -ErrorAction SilentlyContinue) {
    throw 'O servico MachiningMonitor ja existe. Pare-o para atualizar os ficheiros; para reinstalar use primeiro o script de desinstalacao.'
}
if ($PSCmdlet.ShouldProcess($exe, 'Instalar servico MachiningMonitor')) {
    $parameters = @{
        Name = 'MachiningMonitor'
        DisplayName = 'Machining Monitor'
        Description = 'Machining Monitor - rececao de eventos e gravacao.'
        BinaryPathName = ('"{0}"' -f $exe)
        StartupType = 'Automatic'
    }
    if ($Credential) { $parameters.Credential = $Credential }
    New-Service @parameters | Out-Null
    & sc.exe failure MachiningMonitor reset= 86400 actions= restart/60000/restart/60000/restart/60000
    if ($LASTEXITCODE -ne 0) { throw 'Servico criado, mas a configuracao de recuperacao falhou.' }
    Write-Host 'Servico instalado. Sem -Credential usa LocalSystem. Confirme a conta e os acessos antes de iniciar.'
    if ($Start) {
        Start-Service -Name MachiningMonitor
        (Get-Service MachiningMonitor).WaitForStatus('Running', [TimeSpan]::FromSeconds(60))
        Get-Service MachiningMonitor
    }
}
