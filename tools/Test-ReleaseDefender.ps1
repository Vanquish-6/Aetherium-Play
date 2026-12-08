[CmdletBinding()]
param(
    [string]$InstallerPath = (Join-Path $PSScriptRoot '..\artifacts\installer\AetheriumPlaySetup.exe'),
    [string]$InstalledDirectory,
    [string]$LogPath = (Join-Path $PSScriptRoot '..\artifacts\defender-scan.log')
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$payload = Join-Path $repo 'AetheriumLauncher\bin\Release\net8.0-windows\win-x86\publish'
$dgVoodoo = Join-Path $repo 'tools\dgvoodoo\extracted\MS\x86'
$bootstrap = Join-Path $repo 'Installer\Patch-SetupInxIeCheck.ps1'
if ($InstalledDirectory) {
    $payload = $InstalledDirectory
    $dgVoodoo = Join-Path $payload 'dgvoodoo\extracted\MS\x86'
    $bootstrap = Join-Path $payload 'Bootstrap\Patch-SetupInxIeCheck.ps1'
}
$extras = @((Join-Path $dgVoodoo 'DDraw.dll'), (Join-Path $dgVoodoo 'D3DImm.dll'), $bootstrap)

function Invoke-DefenderCommand([string[]]$CommandArguments) {
    # Windows PowerShell can turn a native stderr line into a terminating error.
    # Preserve all scanner output and evaluate the native exit code ourselves.
    $ErrorActionPreference = 'Continue'
    Write-Host "MpCmdRun $($CommandArguments -join ' ')"
    $output = @(& $scanner @CommandArguments 2>&1)
    $code = $LASTEXITCODE
    $output | ForEach-Object { Write-Host "$_" }
    Write-Host "MpCmdRun exit code $code"
    if ($code -eq 0 -and $output -match '\bfound\s+[1-9]\d*\s+threat') {
        throw 'Microsoft Defender reported a threat.'
    }
    return $code
}

$log = [IO.Path]::GetFullPath($LogPath)
[IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($log)) | Out-Null
Start-Transcript -LiteralPath $log | Out-Null
try {
    $required = @($InstallerPath) + $extras
    foreach ($file in 'AetheriumLauncher.exe', 'AetheriumLauncher.dll', 'SlotIsolation.dll', 'Unshield\unshield.exe', 'Unshield\zlib1.dll') {
        $required += Join-Path $payload $file
    }
    foreach ($path in $required) {
        if (!(Test-Path -LiteralPath $path -PathType Leaf) -or (Get-Item -LiteralPath $path).Length -eq 0) {
            throw "Required release payload is missing or empty: $path"
        }
    }

    $platform = Join-Path $env:ProgramData 'Microsoft\Windows Defender\Platform'
    $scanner = Get-ChildItem -Path "$platform\*\MpCmdRun.exe" -File -ErrorAction SilentlyContinue |
        Sort-Object { $_.VersionInfo.FileVersionRaw } -Descending | Select-Object -First 1 -ExpandProperty FullName
    if (!$scanner) {
        $scanner = (Get-Item -LiteralPath (Join-Path $env:ProgramFiles 'Windows Defender\MpCmdRun.exe')).FullName
    }

    if ((Invoke-DefenderCommand -CommandArguments @('-SignatureUpdate')) -ne 0) {
        if ((Invoke-DefenderCommand -CommandArguments @('-SignatureUpdate', '-MMPC')) -ne 0) {
            throw 'Microsoft Defender could not update security intelligence from either source.'
        }
    }
    $status = Get-MpComputerStatus
    if (!$status.AMEngineVersion -or !$status.AntivirusSignatureVersion -or $status.DefenderSignaturesOutOfDate) {
        throw 'Microsoft Defender engine or current security intelligence unavailable.'
    }
    Write-Host "Engine $($status.AMEngineVersion), signatures $($status.AntivirusSignatureVersion) updated $($status.AntivirusSignatureLastUpdated), mode $($status.AMRunningMode)"
    Write-Host "Installer SHA-256 $((Get-FileHash -Algorithm SHA256 -LiteralPath $InstallerPath).Hash)"
    $launcherPath = Join-Path $payload 'AetheriumLauncher.exe'
    $launcherHash = (Get-FileHash -Algorithm SHA256 -LiteralPath $launcherPath).Hash
    Write-Host "AetheriumLauncher.exe SHA-256 $launcherHash"
    $targets = @($InstallerPath, $launcherPath, $payload)
    if (!$InstalledDirectory) { $targets += $extras }
    foreach ($path in $targets) {
        $absolute = (Resolve-Path -LiteralPath $path).ProviderPath
        if ((Invoke-DefenderCommand -CommandArguments @('-Scan', '-ScanType', '3', '-File', $absolute, '-DisableRemediation')) -ne 0) {
            throw "Microsoft Defender detected a threat or could not complete its scan of $absolute."
        }
    }
} finally {
    Stop-Transcript | Out-Null
}
