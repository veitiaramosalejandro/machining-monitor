[CmdletBinding(DefaultParameterSetName='Configuration')]
param(
    [Parameter(Mandatory,ParameterSetName='Pfx')][string]$Certificate,
    [Parameter(Mandatory,ParameterSetName='Store')][string]$CertificateThumbprint,
    [Parameter(ParameterSetName='Store')][ValidateSet('LocalMachine','CurrentUser')][string]$CertificateStore='LocalMachine',
    [string]$Config,
    [string]$Listen,
    [ValidateRange(1,65535)][int]$Port
)
$ErrorActionPreference='Stop'
$executable=Join-Path $PSScriptRoot 'AnalyzerSimulator.exe'
$options=New-Object 'Collections.Generic.List[string]'
if($PSBoundParameters.ContainsKey('Config')){$options.Add('--config');$options.Add($Config)}
if($PSBoundParameters.ContainsKey('Listen')){$options.Add('--listen');$options.Add($Listen)}
if($PSBoundParameters.ContainsKey('Port')){$options.Add('--port');$options.Add([string]$Port)}
if($PSCmdlet.ParameterSetName -eq 'Store'){
    $options.Add('--certificate-thumbprint');$options.Add($CertificateThumbprint)
    $options.Add('--certificate-store');$options.Add($CertificateStore)
}
if($PSCmdlet.ParameterSetName -ne 'Pfx'){
    & $executable @($options.ToArray())
    exit $LASTEXITCODE
}
if(-not (Test-Path -LiteralPath $Certificate)){throw 'Indique um ficheiro PFX existente.'}
$options.Add('--certificate');$options.Add((Resolve-Path -LiteralPath $Certificate).Path)
$previous=$env:ANALYZER_CERTIFICATE_PASSWORD
$password=Read-Host 'Palavra-passe do PFX (vazio se não tiver)' -AsSecureString
$pointer=[Runtime.InteropServices.Marshal]::SecureStringToBSTR($password)
try{
    $env:ANALYZER_CERTIFICATE_PASSWORD=[Runtime.InteropServices.Marshal]::PtrToStringBSTR($pointer)
    & $executable @($options.ToArray())
    $result=$LASTEXITCODE
}finally{[Runtime.InteropServices.Marshal]::ZeroFreeBSTR($pointer);$password.Dispose();$env:ANALYZER_CERTIFICATE_PASSWORD=$previous}
exit $result
