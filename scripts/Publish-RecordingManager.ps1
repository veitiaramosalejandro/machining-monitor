#Requires -Version 5.1
<#
.SYNOPSIS
Publishes the independent RecordingManager and its shared dependencies for Windows x64.
#>
[CmdletBinding()]
param([string]$OutputPath, [switch]$SelfContained)
$ErrorActionPreference = 'Stop'
$solutionRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
if (-not $OutputPath) { $OutputPath = Join-Path $solutionRoot 'artifacts/RecordingManager-win-x64' }
$project = Join-Path $solutionRoot 'recording-manager/MachiningMonitor.RecordingManager/MachiningMonitor.RecordingManager.csproj'
& dotnet publish $project --configuration Release --runtime win-x64 --self-contained $SelfContained.IsPresent --output $OutputPath -m:1 -nr:false
if ($LASTEXITCODE -ne 0) { throw 'Falhou a publicacao do gestor.' }
Write-Host ('Publicado em '+[IO.Path]::GetFullPath($OutputPath))
