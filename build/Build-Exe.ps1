<#
.SYNOPSIS
    Baut RoyalLauncher.exe aus src\RoyalLauncher.ps1 (mit PS2EXE).

.DESCRIPTION
    Wird von GitHub Actions verwendet, funktioniert aber genauso lokal:

        powershell -ExecutionPolicy Bypass -File .\build\Build-Exe.ps1 -Version 1.7.0

    -IncludeModules legt die Royal-PowerShell-Module zusätzlich in dist\Modules ab
    (portable Variante – auf dem Ziel-PC muss dann nichts installiert werden).

    Für das Wartungsfenster werden immer die WebView2-Bibliotheken (NuGet-Paket Microsoft.Web.WebView2)
    nach dist\WebView2 und das Wartungstool nach dist\wartung gelegt.

    -WebView2Only lädt nur die WebView2-Bibliotheken nach lib\WebView2 – nötig, wenn RoyalLauncher
    direkt aus dem Quellcode (Start-RoyalLauncher.cmd) gestartet wird:

        powershell -ExecutionPolicy Bypass -File .\build\Build-Exe.ps1 -WebView2Only
#>
[CmdletBinding()]
param(
    [string]$Version = '0.0.0',
    [string]$OutDir,
    [switch]$IncludeModules,
    [switch]$WebView2Only,
    [string]$WebView2Version = '1.0.4078.44'
)
$ErrorActionPreference = 'Stop'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

$root = Split-Path -Parent $PSScriptRoot
if (-not $OutDir) { $OutDir = Join-Path $root 'dist' }
if (-not [IO.Path]::IsPathRooted($OutDir)) { $OutDir = Join-Path $root $OutDir }
$src  = Join-Path $root 'src\RoyalLauncher.ps1'
$ico  = Join-Path $root 'assets\RoyalLauncher.ico'

# --- WebView2-Bibliotheken (eingebetteter Edge für das Wartungsfenster) aus dem NuGet-Paket holen
function Install-WebView2 {
    param([string]$Target)
    $tmp = Join-Path ([IO.Path]::GetTempPath()) ("rl_wv2_" + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $tmp | Out-Null
    try {
        Write-Host "Lade Microsoft.Web.WebView2 $WebView2Version ..." -ForegroundColor Cyan
        $zip = Join-Path $tmp 'webview2.zip'
        Invoke-WebRequest -UseBasicParsing -Uri "https://www.nuget.org/api/v2/package/Microsoft.Web.WebView2/$WebView2Version" -OutFile $zip
        Expand-Archive -LiteralPath $zip -DestinationPath (Join-Path $tmp 'pkg') -Force
        $pkg = Join-Path $tmp 'pkg'
        if (-not (Test-Path $Target)) { New-Item -ItemType Directory -Path $Target -Force | Out-Null }
        foreach ($f in 'Microsoft.Web.WebView2.Core.dll', 'Microsoft.Web.WebView2.Wpf.dll') {
            Copy-Item -LiteralPath (Join-Path $pkg "lib\net462\$f") -Destination $Target -Force
        }
        foreach ($a in 'win-x64', 'win-x86', 'win-arm64') {
            $d = Join-Path $Target "runtimes\$a\native"
            New-Item -ItemType Directory -Path $d -Force | Out-Null
            Copy-Item -LiteralPath (Join-Path $pkg "runtimes\$a\native\WebView2Loader.dll") -Destination $d -Force
        }
    } finally {
        Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue
    }
}

if ($WebView2Only) {
    Install-WebView2 (Join-Path $root 'lib\WebView2')
    Write-Host "Fertig: $(Join-Path $root 'lib\WebView2')" -ForegroundColor Green
    return
}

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

# --- Oberfläche (XAML) und C#-Teil der RDP-Sitzungen vorab prüfen – Fehler fallen sonst erst beim Start auf
$srcText = [IO.File]::ReadAllText($src)
Add-Type -AssemblyName PresentationFramework, PresentationCore, WindowsBase, System.Windows.Forms, WindowsFormsIntegration
$m = [regex]::Match($srcText, '(?s)\$script:RdpHostCode = @"\r?\n(.*?)\r?\n"@')
if (-not $m.Success) { throw 'C#-Teil (RdpHostCode) nicht gefunden.' }
# einmal in eine Datei kompilieren (wird später als RoyalLauncher.Native.dll mitgeliefert)
$nativeTmp = Join-Path ([IO.Path]::GetTempPath()) ("rl_native_" + [guid]::NewGuid().ToString('N') + '.dll')
Add-Type -TypeDefinition $m.Groups[1].Value -ReferencedAssemblies System.Windows.Forms, System.Drawing -OutputAssembly $nativeTmp -OutputType Library
if (-not (Test-Path -LiteralPath $nativeTmp)) { throw 'C#-Teil wurde nicht kompiliert.' }
Write-Host 'C#-Teil (RDP-Sitzungen, Index, Eintippen) kompiliert.' -ForegroundColor Green
if ([Threading.Thread]::CurrentThread.ApartmentState -eq 'STA') {
    $xamlBlocks = New-Object System.Collections.Generic.List[string]
    foreach ($x in [regex]::Matches($srcText, "(?s)@'\r?\n(\s*<.*?)\r?\n'@")) {
        if ($x.Groups[1].Value -match 'xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"') { $xamlBlocks.Add($x.Groups[1].Value) }
    }
    # Seitenpanels: Rahmen aus Get-FlyoutXaml + Inhalt
    $frame = [regex]::Match($srcText, '(?s)function Get-FlyoutXaml \{.*?return @"\r?\n(.*?)\r?\n"@').Groups[1].Value
    foreach ($n in 'FlyConnInner', 'FlyPwInner') {
        $inner = [regex]::Match($srcText, "(?s)\`$script:$n = @'\r?\n(.*?)\r?\n'@").Groups[1].Value
        if (-not $frame -or -not $inner) { throw "XAML für $n nicht gefunden." }
        $xamlBlocks.Add($frame.Replace('$align', 'Left').Replace('$margin', '0').Replace('$bt', '0').Replace('$Inner', $inner))
    }
    foreach ($xb in $xamlBlocks) {
        try { [void][Windows.Markup.XamlReader]::Parse($xb) }
        catch {
            $first = ($xb -split "`n" | Where-Object { $_ -match 'x:Name|<Window|<Border|<Grid' } | Select-Object -First 1)
            throw "XAML-Fehler: $($_.Exception.Message)`nBlock: $first"
        }
    }
    Write-Host "XAML geprüft ($($xamlBlocks.Count) Blöcke)." -ForegroundColor Green
} else {
    Write-Host 'Hinweis: XAML-Prüfung übersprungen (kein STA-Thread).' -ForegroundColor Yellow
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
    # loadFromRemoteSources: .NET lädt die mitgelieferten DLLs auch dann, wenn Windows sie als
    # "aus dem Internet heruntergeladen" markiert hat (sonst HRESULT 0x80131515 beim Start)
    $cfg = @'
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <startup><supportedRuntime version="v4.0" sku=".NETFramework,Version=v4.0" /></startup>
  <runtime><loadFromRemoteSources enabled="true" /></runtime>
</configuration>
'@
    [IO.File]::WriteAllText("$exe.config", $cfg, (New-Object Text.UTF8Encoding($false)))
} finally {
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
}

# --- C#-Teil fertig kompiliert mitliefern (schnellerer Start); die Hash-Datei stellt sicher, dass DLL und EXE zusammenpassen
$nativeDll = Join-Path $OutDir 'RoyalLauncher.Native.dll'
Copy-Item -LiteralPath $nativeTmp -Destination $nativeDll -Force
Remove-Item -LiteralPath $nativeTmp -Force -ErrorAction SilentlyContinue
$sha = [Security.Cryptography.SHA256]::Create()
$nativeHash = (($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes(($m.Groups[1].Value -replace "`r", ''))) | ForEach-Object { $_.ToString('x2') }) -join '')
[IO.File]::WriteAllText("$nativeDll.sha256", $nativeHash)
Write-Host "RoyalLauncher.Native.dll erstellt." -ForegroundColor Green

# --- Wartungsfenster: Wartungstool + WebView2
Install-WebView2 (Join-Path $OutDir 'WebView2')
# Prüfen, dass sich die Bibliotheken laden lassen (wie später im Programm)
foreach ($f in 'Microsoft.Web.WebView2.Core.dll', 'Microsoft.Web.WebView2.Wpf.dll') { Add-Type -Path (Join-Path $OutDir "WebView2\$f") }
if (-not ('Microsoft.Web.WebView2.Wpf.WebView2' -as [type])) { throw 'WebView2-Bibliothek nicht ladbar.' }
$wDir = Join-Path $OutDir 'wartung'
if (-not (Test-Path $wDir)) { New-Item -ItemType Directory -Path $wDir | Out-Null }
Copy-Item -Path (Join-Path $root 'src\wartung\*') -Destination $wDir -Recurse -Force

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
