#Requires -Version 5.1
[CmdletBinding(SupportsShouldProcess)]
param([string]$Name='svcMachiningMonitor', [Parameter(Mandatory)][Security.SecureString]$Password)
. "$PSScriptRoot\Common.ps1"
if ($Name -notmatch '^[a-zA-Z][a-zA-Z0-9_-]{0,19}$') { throw 'Indique um nome de conta local simples, ate 20 caracteres.' }
if (Get-LocalUser -Name $Name -ErrorAction SilentlyContinue) { throw 'A conta ja existe. Use-a explicitamente; este script nao muda palavras-passe.' }
if ($PSCmdlet.ShouldProcess($Name, 'Criar conta local sem privilegios administrativos')) {
    Assert-Administrator
    New-LocalUser -Name $Name -Password $Password -Description 'Conta do servico MachiningMonitor' -AccountNeverExpires | Out-Null
    Write-Host "Conta criada: $env:COMPUTERNAME\$Name. A expiracao da palavra-passe segue a politica local/dominio."
    Write-Host 'O instalador atribui Iniciar sessao como servico. Nao adiciona esta conta a Administradores.'
}
