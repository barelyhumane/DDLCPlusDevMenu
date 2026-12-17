param(
    [string]$GameDir = ''
)

$ErrorActionPreference = 'Stop'
$exeName = 'Doki Doki Literature Club Plus.exe'

function Find-GameDir {
    # Look in every Steam library, not just the default C: location.
    $roots = @()
    foreach ($key in 'HKLM:\SOFTWARE\WOW6432Node\Valve\Steam', 'HKLM:\SOFTWARE\Valve\Steam', 'HKCU:\Software\Valve\Steam') {
        try {
            $props = Get-ItemProperty -Path $key -ErrorAction Stop
            foreach ($name in 'InstallPath', 'SteamPath') {
                if ($props.$name) { $roots += ($props.$name -replace '/', '\') }
            }
        } catch { }
    }
    $libraries = @($roots)
    foreach ($root in $roots) {
        $vdf = Join-Path $root 'steamapps\libraryfolders.vdf'
        if (Test-Path -LiteralPath $vdf) {
            foreach ($m in (Select-String -Path $vdf -Pattern '"path"\s+"([^"]+)"')) {
                $libraries += ($m.Matches[0].Groups[1].Value -replace '\\\\', '\')
            }
        }
    }
    $libraries += 'C:\Program Files (x86)\Steam'
    foreach ($library in ($libraries | Select-Object -Unique)) {
        $candidate = Join-Path $library 'steamapps\common\Doki Doki Literature Club Plus'
        if (Test-Path -LiteralPath (Join-Path $candidate $exeName)) { return $candidate }
    }
    return $null
}

if (-not $GameDir) { $GameDir = Find-GameDir }
if (-not $GameDir) { throw 'Could not find DDLC+. Re-run with -GameDir "<path to Doki Doki Literature Club Plus>".' }
$GameDir = $GameDir.TrimEnd('\')

$packageDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$managedDir = Join-Path $GameDir 'Doki Doki Literature Club Plus_Data\Managed'

if (-not (Test-Path -LiteralPath (Join-Path $GameDir $exeName))) { throw "DDLC+ executable was not found under: $GameDir" }
if (-not (Test-Path -LiteralPath $managedDir)) { throw "DDLC+ Managed folder was not found under: $managedDir" }

# A loaded DDLCPlusDevMenu.dll is locked, so the copy would fail half-way.
if (Get-Process -Name 'Doki Doki Literature Club Plus' -ErrorAction SilentlyContinue) {
    throw 'DDLC+ is running. Close it first, then run the installer again.'
}

function Install-Files {
    Copy-Item -LiteralPath (Join-Path $packageDir 'bin\DDLCPlusBootstrap.dll') -Destination (Join-Path $GameDir 'DDLCPlusBootstrap.dll') -Force
    Copy-Item -LiteralPath (Join-Path $packageDir 'bin\DDLCPlusLoader.exe') -Destination (Join-Path $GameDir 'DDLCPlusLoader.exe') -Force
    Copy-Item -LiteralPath (Join-Path $packageDir 'bin\DDLCPlusDevMenu.dll') -Destination (Join-Path $managedDir 'DDLCPlusDevMenu.dll') -Force
}

try {
    Install-Files
}
catch {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = [Security.Principal.WindowsPrincipal]::new($identity)
    if ($principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw }

    # Only ask for administrator rights when the plain copy was actually refused.
    Write-Host 'Needs administrator permission for this folder; requesting it...'
    $argumentList = "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`" -GameDir `"$GameDir`""
    $elevated = Start-Process -FilePath 'powershell.exe' -ArgumentList $argumentList -Verb RunAs -Wait -PassThru
    exit $elevated.ExitCode
}

Write-Host "Installed DDLC+ Developer Menu into: $GameDir"
Write-Host '1. Double-click DDLCPlusLoader.exe from the DDLC+ folder.'
Write-Host '2. The loader will start DDLC+ and attach automatically.'
Write-Host '3. Press F8 in-game.'
Write-Host 'If nothing appears, check DDLCPlusBootstrap.log in the DDLC+ folder.'
