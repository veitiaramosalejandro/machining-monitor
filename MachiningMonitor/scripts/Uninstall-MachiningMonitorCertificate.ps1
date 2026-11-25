#Requires -Version 5.1
[CmdletBinding(SupportsShouldProcess, ConfirmImpact='High')]
param(
    [string]$CertificateManifest = 'C:\MachiningMonitor\Certificate\certificate.json',
    [string]$Thumbprint,
    [switch]$ClientOnly,
    [string]$DataHome = 'C:\ProgramData\MachiningMonitor'
)
. "$PSScriptRoot\Common.ps1"
if ($Thumbprint) {
    $selected = ($Thumbprint -replace '\s','').ToUpperInvariant()
} else {
    if (-not (Test-Path -LiteralPath $CertificateManifest -PathType Leaf)) { throw 'Indique o manifesto do certificado a retirar ou -Thumbprint com a impressao digital exata.' }
    $manifest = Read-Json $CertificateManifest
    if (-not $ClientOnly -and $manifest.Computer -ne $env:COMPUTERNAME) { throw 'O manifesto pertence a outro servidor. Num cliente use -ClientOnly.' }
    $selected = ([string]$manifest.Thumbprint -replace '\s','').ToUpperInvariant()
}
if ($selected -notmatch '^[0-9A-F]{40}$') { throw 'Impressao digital invalida; nao sao aceites nomes, prefixos ou wildcards.' }
$personalPath = 'Cert:\LocalMachine\My\' + $selected
$rootPath = 'Cert:\LocalMachine\Root\' + $selected
$targets = @()
foreach ($path in $(if ($ClientOnly) { @($rootPath) } else { @($personalPath,$rootPath) })) {
    $cert = Get-Item -LiteralPath $path -ErrorAction SilentlyContinue
    if ($cert) {
        # Only exact certificates created by this deployment workflow may be removed.
        if ($cert.Subject -notmatch '^CN=MachiningMonitor-[0-9a-fA-F]{32}$' -or $cert.Subject -ne $cert.Issuer -or $cert.Thumbprint -ne $selected) { throw 'O certificado encontrado nao corresponde ao certificado autoassinado MachiningMonitor esperado.' }
        $targets += [pscustomobject]@{Path=$path; DeletePrivateKey=($path -eq $personalPath -and $cert.HasPrivateKey)}
    }
}
if ($targets.Count -eq 0) { Write-Host 'O certificado indicado ja nao existe nos armazens selecionados.'; return }
if (-not $ClientOnly) { Assert-Stopped (Get-FullDirectory $DataHome) }
$action = $(if ($ClientOnly) { 'Retirar confianca local do cliente; manter certificado pessoal e chave privada' } else { 'Remover certificado pessoal, respetiva chave privada e confianca local do servidor' })
if ($PSCmdlet.ShouldProcess($selected, $action)) {
    Assert-Administrator
    foreach ($target in $targets) {
        if ($target.DeletePrivateKey) {
            # DeleteKey is provided by the Windows Certificate provider; never delete crypto key files manually.
            Remove-Item -LiteralPath $target.Path -DeleteKey -Confirm:$false
        } else {
            Remove-Item -LiteralPath $target.Path -Confirm:$false
        }
    }
    Write-Host 'Certificado removido apenas dos armazens locais selecionados. Os ficheiros publicos e manifestos foram mantidos para historico.'
    Write-Host 'Nos restantes PCs clientes, executar tambem com -ClientOnly e a mesma impressao digital para retirar a confianca antiga.'
}
