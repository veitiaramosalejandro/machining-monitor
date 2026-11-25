# Shared deployment helpers. No actions run merely by loading this file.
Set-StrictMode -Version 2
$ErrorActionPreference = 'Stop'

<#
.SYNOPSIS
Rejects privileged deployment operations when the current token is not elevated.
#>
function Assert-Administrator {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    if (-not ([Security.Principal.WindowsPrincipal]$identity).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw 'Abra Windows PowerShell como administrador.'
    }
}
<#
.SYNOPSIS
Canonicalizes a deployment path and rejects drive roots and reparse-point ancestors.
#>
function Get-FullDirectory([string]$Path) {
    $full = [IO.Path]::GetFullPath($Path).TrimEnd('\')
    if ($full -eq [IO.Path]::GetPathRoot($full).TrimEnd('\')) { throw 'Nao usar a raiz de uma unidade.' }
    $walk = $full
    while ($walk) {
        if (Test-Path -LiteralPath $walk) {
            if ((Get-Item -LiteralPath $walk -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Ligacao de diretorio nao permitida: $walk" }
        }
        $parent = Split-Path -Parent $walk
        if ($parent -eq $walk) { break }; $walk = $parent
    }
    return $full
}
<#
.SYNOPSIS
Checks the Windows service and exclusive inbox lock before changing persistent metadata.
#>
function Assert-Stopped([string]$DataHome) {
    $service = Get-Service MachiningMonitor -ErrorAction SilentlyContinue
    if ($service -and $service.Status -ne 'Stopped') { throw 'Pare primeiro o servico MachiningMonitor.' }
    $lock = Join-Path $DataHome 'data\inbox.lock'
    if (Test-Path -LiteralPath $lock) {
        $lease = [IO.File]::Open($lock, 'Open', 'ReadWrite', 'None')
        $lease.Dispose()
    }
}
<#
.SYNOPSIS
Reads one complete JSON file into an editable configuration object.
#>
function Read-Json([string]$Path) { return ([IO.File]::ReadAllText($Path) | ConvertFrom-Json) }
<#
.SYNOPSIS
Replaces or adds one configuration property without discarding unrelated settings.
#>
function Set-Field($Object, [string]$Name, $Value) { $Object | Add-Member NoteProperty $Name $Value -Force }
<#
.SYNOPSIS
Stages serialized JSON in a unique temporary file before replacing the destination.
#>
function Write-Json([string]$Path, $Value) {
    $temporary = $Path + '.' + [guid]::NewGuid().ToString('N') + '.tmp'
    $text = $Value | ConvertTo-Json -Depth 100
    [IO.File]::WriteAllText($temporary, $text + "`r`n", (New-Object Text.UTF8Encoding($false)))
    Move-Item -LiteralPath $temporary -Destination $Path -Force
}
<#
.SYNOPSIS
Copies and verifies a known metadata subtree while rejecting links; callers exclude recording paths.
#>
function Copy-MetadataTree([string]$From, [string]$To) {
    if (-not (Test-Path -LiteralPath $From)) { return }
    $item = Get-Item -LiteralPath $From -Force
    if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Ligacao nao permitida: $From" }
    if ($item.PSIsContainer) {
        New-Item -ItemType Directory -Path $To -Force | Out-Null
        foreach ($child in Get-ChildItem -LiteralPath $From -Force) { Copy-MetadataTree $child.FullName (Join-Path $To $child.Name) }
    } else {
        Copy-Item -LiteralPath $From -Destination $To
        if ((Get-FileHash -LiteralPath $From).Hash -ne (Get-FileHash -LiteralPath $To).Hash) { throw 'Falha na verificacao do backup.' }
    }
}
<#
.SYNOPSIS
Copies only explicitly selected metadata paths and never traverses recording directories.
#>
function Backup-Metadata([string]$DataHome) {
    # Only explicit metadata paths are visited. Recording directories are never enumerated.
    $backup = Join-Path ([IO.Path]::GetDirectoryName($DataHome)) ('MachiningMonitor-install-backups\' + (Get-Date -Format yyyyMMdd-HHmmss) + '-' + [guid]::NewGuid().ToString('N').Substring(0,8))
    New-Item -ItemType Directory -Path $backup -Force | Out-Null
    foreach ($relative in @('appsettings.Local.json','web-administration.json','machine-id-map.json','MIGRATION_COMPLETE.txt','deployment-identity.json','data\keys','data\recording-config','data\inbox.db','data\inbox.db-wal','data\inbox.db-shm','data\inbox.db-journal','data\recordings.db','data\recordings.db-wal','data\recordings.db-shm','data\recordings.db-journal')) {
        $source = Join-Path $DataHome $relative
        if (Test-Path -LiteralPath $source) {
            $destination = Join-Path $backup $relative
            New-Item -ItemType Directory -Force -Path (Split-Path -Parent $destination) | Out-Null
            Copy-MetadataTree $source $destination
        }
    }
    Write-Host "Backup verificado de metadados, sem gravacoes: $backup"
    return $backup
}
<#
.SYNOPSIS
Resolves the requested service account to its permanent Windows SID.
#>
function Normalize-AccountName([string]$Account) {
    $name = $Account.Trim()
    if ([string]::IsNullOrWhiteSpace($name)) { throw 'Indique uma conta Windows valida.' }
    if ($name.StartsWith('.\', [StringComparison]::Ordinal)) {
        $name = $env:COMPUTERNAME + $name.Substring(1)
    }
    return $name
}
function Resolve-AccountSid([string]$Account) {
    # ServiceController/WMI may return .\MA even when the supplied credential uses PC\MA.
    # Normalize every lookup, including the installed service and ExistingDataOwner.
    $name = Normalize-AccountName $Account
    return (New-Object Security.Principal.NTAccount($name)).Translate([Security.Principal.SecurityIdentifier])
}
<#
.SYNOPSIS
Grants the chosen account the required directory and child-file permissions without replacing the whole ACL.
#>
function Grant-Directory([string]$Path, $Sid, [string]$Rights) {
    $acl = Get-Acl -LiteralPath $Path
    $rule = New-Object Security.AccessControl.FileSystemAccessRule($Sid, $Rights, 'ContainerInherit,ObjectInherit', 'None', 'Allow')
    $acl.AddAccessRule($rule); Set-Acl -LiteralPath $Path -AclObject $acl
    # Existing protected child ACLs need an explicit grant as well.
    & icacls.exe $Path /grant (('*' + $Sid.Value) + ':(OI)(CI)' + $(if ($Rights -eq 'Modify') { 'M' } else { 'RX' })) /T /Q | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Falha ao atribuir permissoes: $Path" }
}
