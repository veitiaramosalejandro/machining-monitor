#Requires -Version 5.1
<#
.SYNOPSIS
Starts the independent RecordingManager HTTPS host from its published directory.
#>
[CmdletBinding()]
param(
    [ValidateRange(1,65535)][int]$Port = 7445,
    [string]$ListenHost = 'localhost',
    [string]$CertificatePath
)
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot
if ($CertificatePath) {
    $env:ASPNETCORE_Kestrel__Certificates__Default__Path = (Resolve-Path -LiteralPath $CertificatePath).Path
    if (-not $env:ASPNETCORE_Kestrel__Certificates__Default__Password) {
        $secret = Read-Host 'Palavra-passe do certificado PFX' -AsSecureString
        $pointer = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secret)
        try { $env:ASPNETCORE_Kestrel__Certificates__Default__Password = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($pointer) }
        finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($pointer) }
    }
}
$address = 'https://{0}:{1}' -f $ListenHost,$Port
Write-Host ('Gestor de gravacoes: '+$address)
Write-Host 'A chave inicial encontra-se em Data\initial-access-key.txt apos o primeiro arranque.'
try {
    if (Test-Path -LiteralPath './MachiningMonitor.RecordingManager.exe') {
        & './MachiningMonitor.RecordingManager.exe' --urls $address
    } elseif (Test-Path -LiteralPath './MachiningMonitor.RecordingManager.dll') {
        & dotnet './MachiningMonitor.RecordingManager.dll' --urls $address
    } else { throw 'Publique primeiro o projeto com scripts\Publish-RecordingManager.ps1.' }
    if ($LASTEXITCODE -ne 0) { throw ('O gestor terminou com o codigo '+$LASTEXITCODE) }
} finally {
    if ($CertificatePath) { Remove-Item Env:ASPNETCORE_Kestrel__Certificates__Default__Password -ErrorAction SilentlyContinue }
}
