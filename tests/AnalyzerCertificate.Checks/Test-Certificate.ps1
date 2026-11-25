$ErrorActionPreference='Stop'
$certificate=$null
try{
    $certificate=New-SelfSignedCertificate -Type SSLServerAuthentication -DnsName localhost -CertStoreLocation Cert:\CurrentUser\My -KeyAlgorithm RSA -KeyLength 2048 -KeyExportPolicy NonExportable -NotAfter (Get-Date).AddDays(1) -FriendlyName ('Analyzer95-test-'+[guid]::NewGuid().ToString('N'))
    & dotnet (Join-Path $PSScriptRoot 'bin/Debug/net10.0/AnalyzerCertificate.Checks.dll') $certificate.Thumbprint
    if($LASTEXITCODE -ne 0){throw 'Certificate tests failed.'}
}finally{if($certificate){Remove-Item -LiteralPath ('Cert:\CurrentUser\My\'+$certificate.Thumbprint) -DeleteKey}}
