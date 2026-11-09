<#
.SYNOPSIS
Generates a credential pair for one MachiningMonitor API client.
.DESCRIPTION
Creates a cryptographically random plaintext key for the calling application and
its SHA-256 hash for service configuration. Returns both values without saving
them to disk or modifying any service settings.
#>
# Generates a random API key for the caller and a SHA-256 hash for service configuration.
$apiKeyBytes = New-Object byte[] 32
$apiKeyGenerator = [Security.Cryptography.RandomNumberGenerator]::Create()
try { $apiKeyGenerator.GetBytes($apiKeyBytes) } finally { $apiKeyGenerator.Dispose() }
$apiKeyText = [BitConverter]::ToString($apiKeyBytes).Replace('-', '')
$apiKeyHasher = [Security.Cryptography.SHA256]::Create()
try { $apiKeyHash = [BitConverter]::ToString($apiKeyHasher.ComputeHash([Text.Encoding]::UTF8.GetBytes($apiKeyText))).Replace('-', '') }
finally { $apiKeyHasher.Dispose() }
[pscustomobject]@{ ApiKey = $apiKeyText; KeySha256 = $apiKeyHash }
