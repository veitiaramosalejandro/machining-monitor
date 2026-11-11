#Requires -Version 5.1
#Requires -RunAsAdministrator
[CmdletBinding(SupportsShouldProcess, ConfirmImpact = 'Medium')]
param([string]$ExecutablePath = 'C:\MachiningMonitor\Service\MachiningMonitor.Service.exe')
$ErrorActionPreference = 'Stop'
$exe = [IO.Path]::GetFullPath($ExecutablePath)
if ((Split-Path -Leaf $exe) -ne 'MachiningMonitor.Service.exe') { throw 'Indique o caminho completo do executavel instalado.' }
$service = Get-CimInstance Win32_Service -Filter "Name='MachiningMonitor'"
if (-not $service) { Write-Host 'O servico nao esta instalado.'; return }
if ($service.PathName -ne ('"{0}"' -f $exe) -and $service.PathName -ne $exe) {
    throw 'O caminho indicado nao corresponde ao servico instalado. Nenhuma alteracao efetuada.'
}
if ($PSCmdlet.ShouldProcess('MachiningMonitor', 'Parar e remover registo do servico Windows')) {
    $controller = Get-Service MachiningMonitor
    if ($controller.Status -ne 'Stopped') {
        Stop-Service -Name MachiningMonitor -NoWait
        $controller.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(180))
    }
    $controller.Dispose()
    & sc.exe delete MachiningMonitor
    if ($LASTEXITCODE -ne 0) { throw 'Nao foi possivel remover o registo do servico.' }
    Write-Host 'Registo removido. Se estiver pendente, feche services.msc. Executaveis, configuracoes, logs, gravacoes e SQL foram preservados.'
}
