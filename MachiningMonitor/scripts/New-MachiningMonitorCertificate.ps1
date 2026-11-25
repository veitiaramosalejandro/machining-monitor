#Requires -Version 5.1
[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)][string[]]$DnsName,
    [string]$OutputDirectory = 'C:\MachiningMonitor\Certificate',
    [ValidateRange(1,24)][int]$ValidityMonths = 12
)
. "$PSScriptRoot\Common.ps1"
$names = @($DnsName + @('localhost') | Select-Object -Unique)
foreach ($name in $names) {
    $ip = $null
    if ([Net.IPAddress]::TryParse($name, [ref]$ip) -or $name -notmatch '^(?=.{1,253}$)[a-zA-Z0-9](?:[a-zA-Z0-9.-]*[a-zA-Z0-9])?$') { throw "Indique nomes DNS validos, sem URL, IP ou porta: $name" }
}
$output = Get-FullDirectory $OutputDirectory
if ($PSCmdlet.ShouldProcess(($names -join ', '), 'Criar certificado autoassinado e confiar na parte publica neste PC')) {
    Assert-Administrator
    New-Item -ItemType Directory -Path $output -Force | Out-Null
    if (Test-Path -LiteralPath (Join-Path $output 'certificate.json')) {
        # Also preserve exports copied here from an older deployment that did not maintain issuance directories.
        $previous = Join-Path $output ('previous-' + (Get-Date -Format yyyyMMdd-HHmmss) + '-' + [guid]::NewGuid().ToString('N').Substring(0,8))
        New-Item -ItemType Directory -Path $previous | Out-Null
        Copy-Item -LiteralPath (Join-Path $output 'certificate.json') -Destination $previous
        if (Test-Path -LiteralPath (Join-Path $output 'MachiningMonitor.cer')) { Copy-Item -LiteralPath (Join-Path $output 'MachiningMonitor.cer') -Destination $previous }
    }
    # Each issuance has its own immutable public archive; the root files point to the latest issuance.
    $issuance = Join-Path $output ((Get-Date -Format yyyyMMdd-HHmmss) + '-' + [guid]::NewGuid().ToString('N').Substring(0,8))
    New-Item -ItemType Directory -Path $issuance | Out-Null
    # A unique subject avoids ambiguity when Kestrel selects a certificate by subject.
    $subjectName = 'MachiningMonitor-' + [guid]::NewGuid().ToString('N')
    $parameters = @{
        Type='SSLServerAuthentication'; Subject=('CN=' + $subjectName); DnsName=$names
        CertStoreLocation='Cert:\LocalMachine\My'; FriendlyName='MachiningMonitor HTTPS interno'
        Provider='Microsoft Software Key Storage Provider'; KeyAlgorithm='RSA'; KeyLength=3072
        HashAlgorithm='SHA256'; KeyExportPolicy='NonExportable'; NotAfter=(Get-Date).AddMonths($ValidityMonths)
    }
    $cert = New-SelfSignedCertificate @parameters
    $cer = Join-Path $issuance 'MachiningMonitor.cer'
    Export-Certificate -Cert $cert -FilePath $cer | Out-Null
    Import-Certificate -FilePath $cer -CertStoreLocation 'Cert:\LocalMachine\Root' | Out-Null
    $manifest = [ordered]@{
        Computer=$env:COMPUTERNAME; Thumbprint=$cert.Thumbprint; SubjectName=$subjectName
        DnsNames=$names; NotAfter=$cert.NotAfter.ToUniversalTime().ToString('o')
        IssuanceDirectory=$issuance
    }
    Write-Json (Join-Path $issuance 'certificate.json') $manifest
    Copy-Item -LiteralPath $cer -Destination (Join-Path $output 'MachiningMonitor.cer') -Force
    Write-Json (Join-Path $output 'certificate.json') $manifest
    Write-Host "Certificado criado. Thumbprint: $($cert.Thumbprint)"
    Write-Host "Distribua apenas $cer e confirme a impressao digital nos clientes."
    Write-Host "Manifesto atual: $(Join-Path $output 'certificate.json'). Historico desta emissao: $issuance"
}
