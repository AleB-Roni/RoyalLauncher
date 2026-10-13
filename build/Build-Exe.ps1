<#
.SYNOPSIS
    Baut RoyalLauncher.exe aus src\RoyalLauncher.ps1 (mit PS2EXE).

.DESCRIPTION
    Wird von GitHub Actions verwendet, funktioniert aber genauso lokal:

        powershell -ExecutionPolicy Bypass -File .\build\Build-Exe.ps1 -Version 1.7.0

    -IncludeModules legt die Royal-PowerShell-Module zusätzlich in dist\Modules ab
    (portable Variante – auf dem Ziel-PC muss dann nichts installiert werden).
#>
[CmdletBinding()]
param(
    [string]$Version = '0.0.0',
    [string]$OutDir,
    [switch]$IncludeModules
)
$ErrorActionPreference = 'Stop'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

$root = Split-Path -Parent $PSScriptRoot
if (-not $OutDir) { $OutDir = Join-Path $root 'dist' }
if (-not [IO.Path]::IsPathRooted($OutDir)) { $OutDir = Join-Path $root $OutDir }
$src  = Join-Path $root 'src\RoyalLauncher.ps1'
$ico  = Join-Path $root 'assets\RoyalLauncher.ico'

# --- Version normalisieren (PS2EXE erwartet a.b.c.d)
$clean = ($Version -replace '^[vV]', '') -replace '[^0-9\.]', ''
$parts = @($clean.Split('.') | Where-Object { $_ -ne '' })
while ($parts.Count -lt 4) { $parts += '0' }
$fileVersion = ($parts[0..3] -join '.')
Write-Host "Version: $Version  (Dateiversion $fileVersion)" -ForegroundColor Cyan

# --- Syntax prüfen, bevor kompiliert wird
$tokens = $null; $errors = $null
[void][System.Management.Automation.Language.Parser]::ParseFile($src, [ref]$tokens, [ref]$errors)
if ($errors) {
    $errors | ForEach-Object { Write-Host "Zeile $($_.Extent.StartLineNumber): $($_.Message)" -ForegroundColor Red }
    throw 'Syntaxfehler in src\RoyalLauncher.ps1 – Build abgebrochen.'
}

# --- PS2EXE bereitstellen
if (-not (Get-Module -ListAvailable -Name ps2exe)) {
    Write-Host 'Installiere PS2EXE ...' -ForegroundColor Cyan
    if (-not (Get-PackageProvider -ListAvailable -Name NuGet -ErrorAction SilentlyContinue)) {
        Install-PackageProvider -Name NuGet -MinimumVersion 2.8.5.201 -Scope CurrentUser -Force | Out-Null
    }
    Install-Module ps2exe -Scope CurrentUser -Force -AllowClobber
}
Import-Module ps2exe

# --- Versionsnummer in eine Arbeitskopie einsetzen (Quelle bleibt unverändert)
$work = Join-Path ([IO.Path]::GetTempPath()) ("rl_build_" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work | Out-Null
try {
    $code = [IO.File]::ReadAllText($src, [Text.Encoding]::UTF8)
    $marker = "`$script:AppVersion = 'dev'"
    if (-not $code.Contains($marker)) { throw "Versions-Platzhalter ($marker) nicht gefunden." }
    $code = $code.Replace($marker, "`$script:AppVersion = '$clean'")
    $tmpSrc = Join-Path $work 'RoyalLauncher.ps1'
    [IO.File]::WriteAllText($tmpSrc, $code, (New-Object Text.UTF8Encoding($true)))

    if (-not (Test-Path $OutDir)) { New-Item -ItemType Directory -Path $OutDir -Force | Out-Null }
    $exe = Join-Path $OutDir 'RoyalLauncher.exe'

    $params = @{
        inputFile   = $tmpSrc
        outputFile  = $exe
        noConsole   = $true
        STA         = $true
        title       = 'RoyalLauncher'
        description = 'Verbindungen & Credentials aus Royal TS / Royal Server starten'
        product     = 'RoyalLauncher'
        company     = 'AleB-Roni'
        version     = $fileVersion
    }
    if (Test-Path $ico) { $params.iconFile = $ico }
    Invoke-ps2exe @params
    if (-not (Test-Path $exe)) { throw 'PS2EXE hat keine EXE erzeugt.' }
} finally {
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
}

# --- optional: Royal-Module für die portable Variante mitliefern
if ($IncludeModules) {
    $mod = Join-Path $OutDir 'Modules'
    if (-not (Test-Path $mod)) { New-Item -ItemType Directory -Path $mod | Out-Null }
    foreach ($m in 'RoyalServer.PowerShell', 'RoyalDocument.PowerShell') {
        Write-Host "Lade Modul $m ..." -ForegroundColor Cyan
        Save-Module -Name $m -Path $mod -Repository PSGallery -Force
    }
}

Write-Host ''
Write-Host "Fertig: $exe" -ForegroundColor Green
if (-not $IncludeModules) {
    Write-Host 'Hinweis: Die Royal-Module muessen installiert sein (Install-Module ... -Scope AllUsers) oder im Ordner "Modules" neben der EXE liegen.'
}
