#Requires -Version 5.1
[CmdletBinding(SupportsShouldProcess)]
param([Parameter(Mandatory)][string]$SolutionDirectory, [Parameter(Mandatory)][string]$OutputDirectory)
. "$PSScriptRoot\Common.ps1"
$source = Get-FullDirectory $SolutionDirectory
$output = Get-FullDirectory $OutputDirectory
$project = Join-Path $source 'service\MachiningMonitor.Service\MachiningMonitor.Service.csproj'
if (-not (Test-Path -LiteralPath $project)) { throw 'Projeto do servico nao encontrado.' }
if (Test-Path -LiteralPath $output) { throw 'Escolha uma pasta de saida nova para nao misturar publicacoes.' }
if ($output.StartsWith($source + '\', [StringComparison]::OrdinalIgnoreCase)) { throw 'A saida deve ficar fora da arvore da solucao.' }
if ($PSCmdlet.ShouldProcess($output, 'Publicar servico independente win-x64')) {
    Push-Location $source
    try {
        & dotnet publish $project -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -p:PublishTrimmed=false -o $output
        if ($LASTEXITCODE -ne 0) { throw 'A publicacao falhou.' }
    } finally { Pop-Location }
    Write-Host "Copie TODO o conteudo de $output para C:\Services\MachiningMonitor no destino."
}
