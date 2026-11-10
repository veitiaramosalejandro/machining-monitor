#Requires -Version 5.1
[CmdletBinding()]
param([Parameter(Mandatory)][string]$ServerName, [ValidateRange(1,65535)][int]$Port=7243)
$ErrorActionPreference='Stop'
if ($ServerName -notmatch '^[a-zA-Z0-9.-]+$') { throw 'Indique apenas o nome DNS do servidor.' }
$address = 'https://' + $ServerName + ':' + $Port
# Certificate validation remains enabled; HTTP success alone does not prove media capture works.
$response = Invoke-RestMethod -Uri ($address + '/health/live') -TimeoutSec 20
if ($response.status -ne 'alive') { throw 'Resposta inesperada de health/live.' }
Write-Host "OK: HTTPS validado e processo ativo. Configuracao: $address/recording"
Write-Host 'Teste ainda as fontes, o inicio/fim real da gravacao e o arranque depois de reiniciar o PC.'
