#Requires -Version 5.1
[CmdletBinding(SupportsShouldProcess)]
param([string]$CertificatePath = 'C:\MachiningMonitor\Certificate\MachiningMonitor.cer', [Parameter(Mandatory)][string]$ExpectedThumbprint)
. "$PSScriptRoot\Common.ps1"
$path = (Resolve-Path -LiteralPath $CertificatePath).Path
if ([IO.Path]::GetExtension($path) -ne '.cer') { throw 'Forneca apenas o ficheiro publico .cer, nao um PFX.' }
$cert = New-Object Security.Cryptography.X509Certificates.X509Certificate2($path)
$expected = ($ExpectedThumbprint -replace '\s','').ToUpperInvariant()
if ($expected -notmatch '^[0-9A-F]{40}$' -or $cert.Thumbprint -ne $expected) { throw 'Impressao digital diferente da confirmada no servidor.' }
if ($cert.NotAfter -le (Get-Date)) { throw 'Certificado expirado.' }
if ($PSCmdlet.ShouldProcess($cert.Subject, 'Confiar no certificado publico em LocalMachine\Root')) {
    Assert-Administrator
    Import-Certificate -FilePath $path -CertStoreLocation 'Cert:\LocalMachine\Root' | Out-Null
    Write-Host 'Certificado importado. Reinicie o navegador/Driver e teste HTTPS sem ignorar validacao.'
}
