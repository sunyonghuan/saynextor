# SHA256 without Get-FileHash: that cmdlet comes from Microsoft.PowerShell.Utility,
# which is unavailable when module auto-loading or PSModulePath is restricted.
# Returns the same uppercase hex string as (Get-FileHash).Hash.
function Get-Sha256([string]$Path) {
    $algorithm = [Security.Cryptography.SHA256]::Create()
    try {
        $stream = [IO.File]::OpenRead($Path)
        try { return -join ($algorithm.ComputeHash($stream) | ForEach-Object { $_.ToString('X2') }) }
        finally { $stream.Dispose() }
    } finally { $algorithm.Dispose() }
}
