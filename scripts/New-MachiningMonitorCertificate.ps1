#Requires -Version 5.1
[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)][string[]]$DnsName,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [ValidateRange(1,24)][int]$ValidityMonths = 12
)
. "$PSScriptRoot\Common.ps1"
$names = @($DnsName + @('localhost') | Select-Object -Unique)
foreach ($name in $names) {
    $ip = $null
    if ([Net.IPAddress]::TryParse($name, [ref]$ip) -or $name -notmatch '^(?=.{1,253}$)[a-zA-Z0-9](?:[a-zA-Z0-9.-]*[a-zA-Z0-9])?$') { throw "Indique nomes DNS validos, sem URL, IP ou porta: $name" }
}
$output = Get-FullDirectory $OutputDirectory
if (Test-Path -LiteralPath $output) { throw 'Escolha uma pasta nova para cada certificado; os anteriores nao sao substituidos.' }
if ($PSCmdlet.ShouldProcess(($names -join ', '), 'Criar certificado autoassinado e confiar na parte publica neste PC')) {
    Assert-Administrator
    New-Item -ItemType Directory -Path $output | Out-Null
    # A unique subject avoids ambiguity when Kestrel selects a certificate by subject.
    $subjectName = 'MachiningMonitor-' + [guid]::NewGuid().ToString('N')
    $parameters = @{
        Type='SSLServerAuthentication'; Subject=('CN=' + $subjectName); DnsName=$names
        CertStoreLocation='Cert:\LocalMachine\My'; FriendlyName='MachiningMonitor HTTPS interno'
        Provider='Microsoft Software Key Storage Provider'; KeyAlgorithm='RSA'; KeyLength=3072
        HashAlgorithm='SHA256'; KeyExportPolicy='NonExportable'; NotAfter=(Get-Date).AddMonths($ValidityMonths)
    }
    $cert = New-SelfSignedCertificate @parameters
    $cer = Join-Path $output 'MachiningMonitor.cer'
    Export-Certificate -Cert $cert -FilePath $cer | Out-Null
    Import-Certificate -FilePath $cer -CertStoreLocation 'Cert:\LocalMachine\Root' | Out-Null
    Write-Json (Join-Path $output 'certificate.json') ([ordered]@{
        Computer=$env:COMPUTERNAME; Thumbprint=$cert.Thumbprint; SubjectName=$subjectName
        DnsNames=$names; NotAfter=$cert.NotAfter.ToUniversalTime().ToString('o')
    })
    Write-Host "Certificado criado. Thumbprint: $($cert.Thumbprint)"
    Write-Host "Distribua apenas $cer e confirme a impressao digital nos clientes."
}
