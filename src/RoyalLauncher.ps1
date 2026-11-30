<#
.SYNOPSIS
    RoyalLauncher – Verbindungen und Credentials aus einem Royal-TS-Dokument (Royal Server Document Store)
    durchsuchen und RDP-, SSH- und Web-Verbindungen direkt starten. Erweiterte Kopie von RoyalCredFinder.

.DESCRIPTION
    - Lädt genau EIN Dokument aus dem Royal Server Document Store (read-only, es wird nie zurückgespeichert)
    - Live-Filter über Name, Benutzername, Pfad, Beschreibung und Verwendung
      (mehrere Suchbegriffe = UND-Verknüpfung, optional Regex)
    - Filter nach Ordner, "nur unbenutzte", inkl. Inline-Credentials von Verbindungen
    - Zeigt, welche Verbindungen/Ordner ein Credential verwenden (per ID, per Name, geerbt, direkt)
    - MFA (TOTP): Code-Feld, sofern RoyalServer.PowerShell einen MFA-Parameter anbietet (wird automatisch erkannt)
    - Fallback: lokale .rtsz-Datei öffnen
    - Benutzername / Passwort in die Zwischenablage (Passwort wird nach X Sekunden automatisch geleert)

.REQUIREMENTS
    Variante A (Admin-PowerShell, für alle Benutzer):
        Install-Module RoyalServer.PowerShell   -Scope AllUsers
        Install-Module RoyalDocument.PowerShell -Scope AllUsers
    Variante B (portabel, ohne Installation) – Module neben das Script legen:
        Save-Module RoyalServer.PowerShell   -Path "<Scriptordner>\Modules"
        Save-Module RoyalDocument.PowerShell -Path "<Scriptordner>\Modules"
    Windows PowerShell 5.1 oder PowerShell 7 (Windows, wegen WPF)

.EXAMPLE
    .\RoyalLauncher.ps1 -RoyalServer rs01.intern.local

.EXAMPLE
    # Als "External Application" in Royal TS:
    #   Command:   powershell.exe
    #   Arguments: -STA -NoProfile -ExecutionPolicy Bypass -File "C:\Tools\RoyalLauncher.ps1" -RoyalServer rs01.intern.local
#>
[CmdletBinding()]
param(
    [string]$RoyalServer,
    [int]$Port = 54899,
    [ValidateSet('true', 'false')][string]$UseSSL,
    [string]$DestinationHost,
    [string]$DocumentId,
    [int]$ClipboardClearSeconds = 20,
    [int]$ServerTimeoutSeconds = 60
)

# ---------------------------------------------------------------- Programmordner (Script oder EXE)
$script:IsExe  = -not $PSCommandPath
$script:AppDir = if ($PSScriptRoot) { $PSScriptRoot }
                 elseif ($PSCommandPath) { Split-Path $PSCommandPath -Parent }
                 else { [System.AppDomain]::CurrentDomain.BaseDirectory.TrimEnd('\') }

# ---------------------------------------------------------------- STA sicherstellen (WPF)
if (-not $script:IsExe -and [Threading.Thread]::CurrentThread.ApartmentState -ne 'STA') {
    $exe  = (Get-Process -Id $PID).Path
    $relaunch = @('-STA', '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`"")
    foreach ($kv in $PSBoundParameters.GetEnumerator()) { $relaunch += "-$($kv.Key)"; $relaunch += "`"$($kv.Value)`"" }
    Start-Process -FilePath $exe -ArgumentList $relaunch
    return
}

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationFramework, PresentationCore, WindowsBase

# Portable Module im Unterordner "Modules" neben dem Script bevorzugen (per Save-Module abgelegt)
$localModules = Join-Path $script:AppDir 'Modules'

# Aus dem Internet geladene ZIPs markieren jede entpackte Datei als "aus dem Internet" (Zone.Identifier).
# .NET verweigert dann das Laden der DLLs (HRESULT 0x80131515) – Markierung bei den mitgelieferten Ordnern entfernen.
foreach ($d in 'Modules', 'WebView2', 'wartung') {
    $p = Join-Path $script:AppDir $d
    if (Test-Path -LiteralPath $p) {
        try { Get-ChildItem -LiteralPath $p -Recurse -File -ErrorAction SilentlyContinue | Unblock-File -ErrorAction SilentlyContinue } catch { }
    }
}
if ((Test-Path $localModules) -and ($env:PSModulePath -split ';' -notcontains $localModules)) {
    $env:PSModulePath = "$localModules;$env:PSModulePath"
}

$missing = @('RoyalServer.PowerShell', 'RoyalDocument.PowerShell') | Where-Object { -not (Get-Module -ListAvailable -Name $_) }
if ($missing) {
    $list = ($missing | ForEach-Object { "  - $_" }) -join "`n"
    $msg  = "Folgende PowerShell-Module fehlen:`n$list`n`n" +
            "Variante A – Admin-PowerShell (für alle Benutzer):`n" +
            (($missing | ForEach-Object { "  Install-Module $_ -Scope AllUsers" }) -join "`n") + "`n`n" +
            "Variante B – portabel (Ordner 'Modules' neben Script/EXE):`n" +
            (($missing | ForEach-Object { "  Save-Module $_ -Path `"$localModules`"" }) -join "`n")
    [System.Windows.MessageBox]::Show($msg, 'RoyalLauncher – Module fehlen', 'OK', 'Warning') | Out-Null
    return
}
# Royal-Module laden. Schlägt das mit den mitgelieferten Modulen fehl (meist: Windows blockiert DLLs aus einem
# heruntergeladenen ZIP und der Programmordner ist schreibgeschützt), werden sie ohne Internet-Markierung nach
# %LOCALAPPDATA%\RoyalLauncher\Modules kopiert und von dort geladen; zuletzt werden installierte Module versucht.
function Copy-ModulesPlain {
    param([string]$From, [string]$To)
    foreach ($f in Get-ChildItem -LiteralPath $From -Recurse -File) {
        $dst = Join-Path $To $f.FullName.Substring($From.Length).TrimStart('\')
        $di = Split-Path $dst -Parent
        if (-not (Test-Path -LiteralPath $di)) { New-Item -ItemType Directory -Path $di -Force | Out-Null }
        if ((Test-Path -LiteralPath $dst) -and (Get-Item -LiteralPath $dst).Length -eq $f.Length) { continue }
        # Byte-Kopie: übernimmt anders als Copy-Item keine Zone.Identifier-Markierung
        [IO.File]::WriteAllBytes($dst, [IO.File]::ReadAllBytes($f.FullName))
    }
}
$royalModules = 'RoyalServer.PowerShell', 'RoyalDocument.PowerShell'
$modErrors = @()
$modLoaded = $false
try { Import-Module $royalModules; $modLoaded = $true } catch { $modErrors += "Mitgelieferte Module: $($_.Exception.Message)" }
if (-not $modLoaded -and (Test-Path -LiteralPath $localModules)) {
    try {
        $safeModules = Join-Path $env:LOCALAPPDATA 'RoyalLauncher\Modules'
        Copy-ModulesPlain $localModules $safeModules
        Remove-Module $royalModules -Force -ErrorAction SilentlyContinue
        $env:PSModulePath = (@($safeModules) + @($env:PSModulePath -split ';' | Where-Object { $_ -and $_ -ne $localModules })) -join ';'
        Import-Module $royalModules
        $modLoaded = $true
    } catch { $modErrors += "Kopie unter %LOCALAPPDATA%: $($_.Exception.Message)" }
}
if (-not $modLoaded) {
    try {
        Remove-Module $royalModules -Force -ErrorAction SilentlyContinue
        $env:PSModulePath = (@($env:PSModulePath -split ';' | Where-Object { $_ -and $_ -ne $localModules -and $_ -notlike '*RoyalLauncher\Modules' })) -join ';'
        Import-Module $royalModules
        $modLoaded = $true
    } catch { $modErrors += "Installierte Module: $($_.Exception.Message)" }
}
if (-not $modLoaded) {
    $msg = "Die Royal-PowerShell-Module konnten nicht geladen werden.`n`n" + ($modErrors -join "`n`n") +
           "`n`nAbhilfe: ZIP vor dem Entpacken entsperren (Rechtsklick → Eigenschaften → Zulassen) oder in einer Admin-PowerShell:`n" +
           "  Install-Module RoyalServer.PowerShell -Scope AllUsers`n  Install-Module RoyalDocument.PowerShell -Scope AllUsers"
    try { Add-Content -Path (Join-Path $env:TEMP 'RoyalLauncher.log') -Value $msg -Encoding UTF8 } catch { }
    [System.Windows.MessageBox]::Show($msg, 'RoyalLauncher – Startfehler', 'OK', 'Error') | Out-Null
    return
}
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

# ---------------------------------------------------------------- Einstellungen (ohne Passwörter)
$settingsDir  = Join-Path $env:APPDATA 'RoyalLauncher'
$settingsFile = Join-Path $settingsDir 'settings.json'
$settings = [pscustomobject]@{
    RoyalServer = ''; Port = 54899; UseSSL = $true; DestinationHost = ''; UserName = ''; DocumentId = ''
    Theme = 'System'; Zoom = 1.0; MouseLeft = 'User'; MouseRight = 'Password'; Hotkeys = $null
    MouseLeftConn = 'Connect'; RdpFullscreen = $true; RdpMultimon = $false; RdpAutoLogin = $true
    RdpCredSeconds = 45; SshClient = 'Auto'; WebCopyPassword = $true; LastTab = 'Conn'
    CredLinks = $true; CredLinkCopyPassword = $true
    MainAdmins = $null; DefaultLogin = 'Main'; AskLoginOnConnect = $false
    Favorites = @(); DiskCache = $true
    Layouts = $null; ConnView = 'Royal'
    AutoLoadFavs = $false; TileColumns = 5; ConnIcons = $null; AutoIcons = $true; ConnLayoutMode = 'List'; ConnFavs = @(); FavOnly = $false
}
if (Test-Path $settingsFile) {
    try {
        $loaded = Get-Content $settingsFile -Raw | ConvertFrom-Json
        foreach ($p in $loaded.PSObject.Properties) { $settings | Add-Member -NotePropertyName $p.Name -NotePropertyValue $p.Value -Force }
    } catch { }
}
if ($RoyalServer)     { $settings.RoyalServer     = $RoyalServer }
if ($PSBoundParameters.ContainsKey('Port')) { $settings.Port = $Port }
if ($UseSSL) { $settings.UseSSL = ($UseSSL -eq 'true') }
if ($DestinationHost) { $settings.DestinationHost = $DestinationHost }
if ($DocumentId)      { $settings.DocumentId      = $DocumentId }

function Save-Settings {
    if (-not (Test-Path $settingsDir)) { New-Item -ItemType Directory -Path $settingsDir | Out-Null }
    $settings | ConvertTo-Json -Depth 40 | Set-Content -Path $settingsFile -Encoding UTF8
}

# ---------------------------------------------------------------- Hilfsfunktionen
function Get-Prop {
    param($Object, [string[]]$Names)
    if ($null -eq $Object) { return $null }
    foreach ($n in $Names) {
        $v = $Object.$n
        if ($null -ne $v -and "$v" -ne '') { return $v }
    }
    return $null
}

function Get-ObjId { param($o) "$(Get-Prop $o 'ID','Id')" }

function ConvertTo-PlainText {
    param($Value)
    if ($null -eq $Value) { return '' }
    if ($Value -is [System.Security.SecureString]) {
        $b = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($Value)
        try { return [Runtime.InteropServices.Marshal]::PtrToStringBSTR($b) } finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($b) }
    }
    return [string]$Value
}

function Get-FriendlyType {
    param($o)
    $t = $o.GetType().Name -replace '^Royal', ''
    if ($t -ne 'Connection') { $t = $t -replace 'Connection$', '' }
    return $t
}

$script:AppVersion = 'dev'   # wird beim EXE-Build automatisch ersetzt

$script:ParentMap = @{}

$script:ObjById   = @{}
$script:PathCache = @{}
$script:LogFile   = Join-Path $env:TEMP 'RoyalLauncher.log'

function Write-Log {
    param([string]$Message)
    try { Add-Content -Path $script:LogFile -Value ("{0:HH:mm:ss.fff}  {1}" -f (Get-Date), $Message) -Encoding UTF8 } catch { }
}

function Get-ParentObj {
    param($o)
    $p = Get-Prop $o 'ParentFolder', 'Parent'
    if ($p) { return $p }
    $parentId = "$(Get-Prop $o 'ParentID', 'ParentId')"
    if ($parentId -and $script:ObjById.ContainsKey($parentId)) { return $script:ObjById[$parentId] }
    return $script:ParentMap[(Get-ObjId $o)]
}

function Get-ParentIdOf {
    param($o)
    $p = Get-Prop $o 'ParentFolder', 'Parent'
    if ($p) { return (Get-ObjId $p) }
    return "$(Get-Prop $o 'ParentID', 'ParentId')"
}

function Test-IsDocument { param($o) $null -eq $o -or $o.GetType().Name -eq 'RoyalDocument' }

# Vollständiger Pfad eines Ordners (mit Cache -> jeder Ordner wird nur einmal aufgelöst)
function Get-FolderFullPath {
    param($Folder, [int]$Depth = 0)
    if ((Test-IsDocument $Folder) -or $Depth -gt 64) { return '' }
    $id = Get-ObjId $Folder
    if ($id -and $script:PathCache.ContainsKey($id)) { return $script:PathCache[$id] }
    $path = (Get-FolderFullPath (Get-ParentObj $Folder) ($Depth + 1)) + '\' + [string]$Folder.Name
    if ($id) { $script:PathCache[$id] = $path }
    return $path
}

function Get-ObjPath {
    param($o)
    $p = Get-FolderFullPath (Get-ParentObj $o)
    # Normalisieren: leere Segmente (Ordner ohne Namen, doppelte \) entfernen
    $parts = @(([string]$p).Split('\') | ForEach-Object { $_.Trim() } | Where-Object { $_ })
    if ($parts.Count -eq 0) { return '\' }
    return '\' + ($parts -join '\')
}

$script:UsePerType = $false
function Get-ChildObjects {
    param($Folder)
    if (-not $script:UsePerType) {
        return @(Get-RoyalObject -Folder $Folder -ErrorAction SilentlyContinue)
    }
    $typeParam = (Get-Command Get-RoyalObject).Parameters['Type'].ParameterType
    $u = [Nullable]::GetUnderlyingType($typeParam); if ($u) { $typeParam = $u }
    $res = foreach ($t in [enum]::GetNames($typeParam)) { Get-RoyalObject -Folder $Folder -Type $t -ErrorAction SilentlyContinue }
    return @($res)
}

function Get-AllRoyalObjects {
    param($Root)
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $script:ObjById   = @{}
    $script:PathCache = @{}
    $script:UsePerType = $false

    $items = Get-ChildObjects $Root
    Write-Log "Get-RoyalObject -Folder <Dokument>: $($items.Count) Objekte ($($sw.ElapsedMilliseconds) ms)"
    if ($items.Count -eq 0) {
        # Manche Modulversionen liefern ohne -Type nichts -> pro Objekttyp abfragen
        $script:UsePerType = $true
        $items = Get-ChildObjects $Root
        Write-Log "Fallback pro Typ: $($items.Count) Objekte ($($sw.ElapsedMilliseconds) ms)"
    }

    $list = New-Object System.Collections.Generic.List[object]
    foreach ($c in $items) {
        Invoke-UiPump
        if ($null -eq $c) { continue }
        $id = Get-ObjId $c
        if (-not $id -or $script:ObjById.ContainsKey($id)) { continue }
        $script:ObjById[$id] = $c
        $script:ParentMap[$id] = $Root
        $list.Add($c)
    }

    # Liefert Get-RoyalObject bereits rekursiv? Dann hat mindestens ein Objekt einen Ordner aus der Liste als Parent.
    $recursive = $false
    foreach ($c in $list) {
        $pid_ = Get-ParentIdOf $c
        if ($pid_ -and $script:ObjById.ContainsKey($pid_)) { $recursive = $true; break }
    }
    if ($recursive) {
        # Parent-Zuordnung aus ParentID übernehmen
        foreach ($c in $list) {
            $pid_ = Get-ParentIdOf $c
            if ($pid_ -and $script:ObjById.ContainsKey($pid_)) { $script:ParentMap[(Get-ObjId $c)] = $script:ObjById[$pid_] }
        }
    } else {
        $stack = New-Object System.Collections.Stack
        foreach ($c in $list.ToArray()) { if ($c.GetType().Name -eq 'RoyalFolder') { $stack.Push($c) } }
        while ($stack.Count -gt 0) {
            $folder = $stack.Pop()
            Invoke-UiPump
            foreach ($c in (Get-ChildObjects $folder)) {
                if ($null -eq $c) { continue }
                $id = Get-ObjId $c
                if (-not $id -or $script:ObjById.ContainsKey($id)) { continue }
                $script:ObjById[$id] = $c
                $script:ParentMap[$id] = $folder
                $list.Add($c)
                if ($c.GetType().Name -eq 'RoyalFolder') { $stack.Push($c) }
            }
        }
    }
    $types = ($list | Group-Object { $_.GetType().Name } | Sort-Object Count -Descending | ForEach-Object { "$($_.Name)=$($_.Count)" }) -join ', '
    Write-Log "Objekte gesamt: $($list.Count), rekursiv=$recursive, proTyp=$($script:UsePerType), $($sw.ElapsedMilliseconds) ms"
    Write-Log "Typen: $types"
    $script:TypeSummary = $types
    return ,$list
}

# ---------------------------------------------------------------- Royal Server
# ---- MFA (TOTP): prüfen, ob die installierte Modulversion einen Parameter für den Code anbietet
$script:MfaParam = $null
$mfaPattern = '(?i)mfa|totp|otp|twofactor|2fa|secondfactor|multifactor|verificationcode|authcode'
foreach ($cmdName in 'New-RoyalServerConfig', 'Invoke-RoyalServerCommand') {
    $cmd = Get-Command $cmdName -ErrorAction SilentlyContinue
    if (-not $cmd) { continue }
    $hit = $cmd.Parameters.Values | Where-Object { $_.Name -match $mfaPattern } | Select-Object -First 1
    if ($hit) { $script:MfaParam = @{ Cmd = $cmdName; Name = $hit.Name; Type = $hit.ParameterType }; break }
}

function Get-MfaCode {
    if (-not $ui -or -not $ui.TxtMfa) { return $null }
    $c = $ui.TxtMfa.Text.Trim() -replace '\s', ''
    if (-not $c) { return $null }
    if ($c -notmatch '^\d{6,8}$') { throw 'Der MFA-Code muss aus 6 Ziffern bestehen.' }
    return $c
}

function ConvertTo-MfaValue {
    param([string]$Code, [type]$Type)
    if ($Type -eq [System.Security.SecureString]) { return (ConvertTo-SecureString $Code -AsPlainText -Force) }
    if ($Type -eq [int] -or $Type -eq [long]) { return [long]$Code }
    return $Code
}

function Get-DestinationHost { if ($settings.DestinationHost) { $settings.DestinationHost } else { $settings.RoyalServer } }

function Get-ResponseRows {
    param($Response)
    $r = @($Response.Responses)[0]
    if ($null -eq $r) { throw "Leere Antwort vom Royal Server." }
    $err = Get-Prop $r 'Error', 'ErrorMessage', 'Message'
    $rows = $null
    if ($r.Result) { $rows = $r.Result.Rows }
    if (-not $rows) {
        $msg = if ($err) { $err } else { ($r | ConvertTo-Json -Depth 5 -Compress) }
        throw "Royal Server lieferte keine Daten: $msg"
    }
    return @($rows)
}

# ---- Royal-Server-Aufrufe laufen im Hintergrund (eigener Runspace), damit das Fenster nicht einfriert
$script:Pending    = $null
$script:BgRunspace = $null
$script:HasTimeoutParam = (Get-Command Invoke-RoyalServerCommand).Parameters.ContainsKey('Timeout')

function Get-ServerCredential {
    $user = $ui.TxtUser.Text.Trim()
    if (-not $user) { throw 'Bitte Benutzername für den Royal Server angeben (DOMÄNE\benutzer).' }
    $pw = $ui.PwdServer.SecurePassword
    if ($pw.Length -eq 0) { throw 'Bitte Passwort für den Royal Server eingeben.' }
    $settings.UserName = $user
    return (New-Object System.Management.Automation.PSCredential($user, $pw.Copy()))
}

function Get-InnerMessage {
    param($Exception)
    $ex = $Exception
    while ($ex.InnerException) { $ex = $ex.InnerException }
    return $ex.Message
}

function Set-UiBusy {
    param([bool]$Busy)
    foreach ($b in 'BtnList', 'BtnOpen', 'BtnLocal') { $ui[$b].IsEnabled = -not $Busy }
    $ui.BtnCancel.Visibility = if ($Busy) { 'Visible' } else { 'Collapsed' }
    $ui.PrgBusy.Visibility   = if ($Busy) { 'Visible' } else { 'Collapsed' }
    $window.Cursor = if ($Busy) { [System.Windows.Input.Cursors]::AppStarting } else { $null }
}

function Show-Error {
    param([string]$Message)
    Set-Status "Fehler: $Message"
    Write-Log "FEHLER: $Message"
    [System.Windows.MessageBox]::Show($Message, 'RoyalLauncher – Fehler', 'OK', 'Error') | Out-Null
}

$script:ServerCallScript = {
    param($cfgArgs, $invArgs, $modulePath)
    $ErrorActionPreference = 'Stop'
    if ($modulePath) { $env:PSModulePath = $modulePath }
    if (-not (Get-Module RoyalServer.PowerShell)) { Import-Module RoyalServer.PowerShell }
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    $cfg = New-RoyalServerConfig @cfgArgs
    $invArgs.RoyalServerConfig = $cfg
    Invoke-RoyalServerCommand @invArgs
}.ToString()

function Start-ServerCall {
    param([string]$Command, [hashtable]$Arguments = @{}, [string]$Label, [hashtable]$Context = @{})
    if ($script:Pending) { throw 'Es läuft bereits eine Anfrage an den Royal Server.' }

    $cred    = Get-ServerCredential
    $cfgArgs = @{ Host = $settings.RoyalServer; UseSSL = [bool]$settings.UseSSL; Port = [int]$settings.Port; Credential = $cred }
    $invArgs = @{ ModuleID = 'RoyalDocumentStore'; Command = $Command; Arguments = $Arguments; DestinationHost = (Get-DestinationHost) }
    if ($script:HasTimeoutParam) { $invArgs.Timeout = $ServerTimeoutSeconds * 1000 }

    $mfaUsed = $false
    $code = Get-MfaCode
    if ($code) {
        if (-not $script:MfaParam) {
            throw ("Die installierte Version von RoyalServer.PowerShell bietet keinen Parameter für einen MFA-Code an.`n`n" +
                   "Feld 'MFA-Code' leer lassen oder 'Lokale Datei...' verwenden.")
        }
        $val = ConvertTo-MfaValue $code $script:MfaParam.Type
        if ($script:MfaParam.Cmd -eq 'New-RoyalServerConfig') { $cfgArgs[$script:MfaParam.Name] = $val } else { $invArgs[$script:MfaParam.Name] = $val }
        $mfaUsed = $true
        $ui.TxtMfa.Clear()   # TOTP-Codes sind einmalig gültig
    }

    if (-not $script:BgRunspace -or $script:BgRunspace.RunspaceStateInfo.State -ne 'Opened') {
        $script:BgRunspace = [runspacefactory]::CreateRunspace()
        $script:BgRunspace.Open()
    }
    $ps = [powershell]::Create()
    $ps.Runspace = $script:BgRunspace
    [void]$ps.AddScript($script:ServerCallScript).AddArgument($cfgArgs).AddArgument($invArgs).AddArgument($env:PSModulePath)

    Write-Log "Start $Command -> $($settings.RoyalServer):$($settings.Port) SSL=$($settings.UseSSL) Ziel=$(Get-DestinationHost) Benutzer=$($cred.UserName) Timeout=$($ServerTimeoutSeconds)s"
    $script:Pending = @{
        PS = $ps; Handle = $ps.BeginInvoke(); Started = [DateTime]::Now
        Command = $Command; Label = $Label; Context = $Context; MfaUsed = $mfaUsed
    }
    Set-UiBusy $true
    Set-Connection 'busy' "Verbinde mit $($settings.RoyalServer) …"
    Set-Status "$Label ..."
    $script:PollTimer.Start()
}

function Stop-ServerCall {
    param([string]$Reason = 'Abgebrochen.')
    $p = $script:Pending
    if (-not $p) { return }
    $script:PollTimer.Stop()
    $script:Pending = $null
    try { [void]$p.PS.BeginStop($null, $null) } catch { }
    # Runspace verwerfen – ein hängender Aufruf soll den nächsten nicht blockieren
    try { $script:BgRunspace.CloseAsync() } catch { }
    $script:BgRunspace = $null
    Set-UiBusy $false
    Set-Connection 'idle' 'Nicht verbunden'
    Write-Log "Abbruch $($p.Command): $Reason"
    Set-Status $Reason
}

function Convert-ServerRows {
    param($Output, [bool]$MfaUsed)
    $resp = @($Output)[0]
    if ($null -eq $resp) { throw 'Keine Antwort vom Royal Server erhalten.' }
    try { return (Get-ResponseRows $resp) }
    catch {
        $m = $_.Exception.Message
        if ($m -match '(?i)mfa|multi.?factor|two.?factor|second factor|totp|otp|verification') {
            if ($script:MfaParam) { throw "Royal Server verlangt einen (neuen) MFA-Code. Bitte aktuellen Code eintragen und erneut versuchen.`n`nServer: $m" }
            throw "Royal Server verlangt MFA, diese Modulversion kann keinen Code übergeben. Nutze 'Lokale Datei...'.`n`nServer: $m"
        }
        throw
    }
}

function Complete-ServerCall {
    param($p, $rows)
    switch ($p.Command) {
        'GetDocumentList' {
            if ($rows.Count) { Write-Log ("Spalten Dokumentliste: " + (($rows[0].PSObject.Properties | ForEach-Object { $_.Name }) -join ', ')) }
            $docs = @(foreach ($row in $rows) {
                $id   = "$(Get-Prop $row 'DocumentId', 'DocumentID', 'ID', 'Id', 'Guid')"
                $name = "$(Get-Prop $row 'DocumentName', 'Name', 'Title', 'DisplayName', 'FileName')"
                if (-not $name) { $name = $id }
                [pscustomobject]@{ Id = $id; Name = $name }
            }) | Sort-Object Name
            $docs = @($docs)
            $ui.CmbDoc.ItemsSource = $docs
            $pre = $docs | Where-Object { $_.Id -eq $settings.DocumentId } | Select-Object -First 1
            $ui.CmbDoc.SelectedItem = if ($pre) { $pre } else { $docs | Select-Object -First 1 }
            Save-Settings
            Set-Status "$($docs.Count) Dokumente verfügbar – Dokument wählen und 'Öffnen' klicken."
            Set-Connection 'ok' "Verbunden · $($settings.RoyalServer)"
            if ($script:FavQueue -and $script:FavQueue.Count) {
                [void]$window.Dispatcher.BeginInvoke([action] { Continue-FavoriteQueue })
            } elseif ($script:PendingFav) {
                $pf = $script:PendingFav; $script:PendingFav = $null
                [void]$window.Dispatcher.BeginInvoke([action] { Start-FavoriteServerLoad $pf (Unprotect-Text $pf.DocPw) })
            }
            $ui.TxtConnSummary.Text = "$($settings.UserName) @ $($settings.RoyalServer)"
            $ui.CmbDoc.Focus() | Out-Null
        }
        'LoadDocument' {
            $d = $p.Context.Doc
            if ($rows.Count) { Write-Log ("Spalten LoadDocument: " + (($rows[0].PSObject.Properties | ForEach-Object { $_.Name }) -join ', ')) }
            $row0 = $rows[0]
            $content = "$(Get-Prop $row0 'DocumentContent', 'Content', 'Document')"
            if (-not $content) {
                # Fallback: DataRow-Indexer direkt abfragen
                try { if ($row0 -is [System.Data.DataRow] -and $row0.Table.Columns.Contains('DocumentContent')) { $content = [string]$row0['DocumentContent'] } } catch { }
            }
            if (-not $content) {
                $rowErr = ''
                try { $rowErr = [string]$row0.RowError } catch { }
                $diag = @()
                foreach ($pp in $row0.PSObject.Properties) {
                    if ($pp.Name -in 'Table', 'ItemArray') { continue }
                    $v = $null; try { $v = $pp.Value } catch { }
                    $diag += "$($pp.Name)=" + $(if ($null -eq $v -or $v -is [System.DBNull]) { '<leer>' } elseif ("$v".Length -gt 80) { "<$("$v".Length) Zeichen>" } else { "$v" })
                }
                Write-Log ("LoadDocument ohne Inhalt – " + ($diag -join '; '))
                $hint = if ($rowErr) { "`n`nMeldung des Royal Servers: $rowErr" } else { '' }
                throw "Dokument '$($d.Name)' hat keinen Inhalt geliefert.$hint`n`nMögliche Ursachen: abgelaufene Anmeldung/MFA am Royal Server, fehlende Berechtigung oder das Dokument wird gerade gespeichert.`n`nDetails: $script:LogFile"
            }
            $bytes = [Convert]::FromBase64String($content)
            Write-Log "Dokumentinhalt: $($bytes.Length) Bytes empfangen"
            $settings.DocumentId = $d.Id
            Save-Settings
            Open-DocumentBytes -Bytes $bytes -Name $d.Name -Key "srv:$($d.Id)" -DocPassword $p.Context.DocPassword -Source 'Server'
            if ($script:FavQueue -and $script:FavQueue.Count) { [void]$window.Dispatcher.BeginInvoke([action] { Continue-FavoriteQueue }) }
        }
    }
}

$script:PollTimer = New-Object System.Windows.Threading.DispatcherTimer
$script:PollTimer.Interval = [TimeSpan]::FromMilliseconds(200)
$script:PollTimer.Add_Tick({
    $p = $script:Pending
    if (-not $p) { $script:PollTimer.Stop(); return }
    $elapsed = ([DateTime]::Now - $p.Started).TotalSeconds
    if (-not $p.Handle.IsCompleted) {
        if ($elapsed -gt ($ServerTimeoutSeconds + 15)) {
            Stop-ServerCall "Zeitüberschreitung: Royal Server hat nach $([int]$elapsed) s nicht geantwortet."
            Show-Error "Royal Server hat nach $([int]$elapsed) Sekunden nicht geantwortet.`n`nServer, Port ($($settings.Port)) und SSL-Einstellung prüfen.`nProtokoll: $script:LogFile"
            return
        }
        Set-Status ("{0} ... {1} s   (Abbrechen möglich)" -f $p.Label, [int]$elapsed)
        return
    }

    $script:PollTimer.Stop()
    $script:Pending = $null
    Set-UiBusy $false
    try {
        $out = $null
        try { $out = $p.PS.EndInvoke($p.Handle) }
        catch { throw (Get-InnerMessage $_.Exception) }
        if ((-not $out -or $out.Count -eq 0) -and $p.PS.Streams.Error.Count -gt 0) {
            throw (Get-InnerMessage $p.PS.Streams.Error[0].Exception)
        }
        Write-Log ("{0}: Antwort nach {1:N1} s" -f $p.Command, $elapsed)
        $rows = @(Convert-ServerRows $out $p.MfaUsed)
        Write-Log "$($p.Command): $($rows.Count) Zeilen"
        $window.Cursor = [System.Windows.Input.Cursors]::Wait
        Complete-ServerCall $p $rows
    } catch {
        Set-Connection 'error' 'Fehler bei der Verbindung'
        Show-Error $_.Exception.Message
    } finally {
        $window.Cursor = $null
        try { $p.PS.Dispose() } catch { }
    }
})

# Open-RoyalDocument dauert bei großen Dokumenten spürbar – im eigenen Runspace ausführen, solange hält
# Invoke-UiPump das Fenster am Leben. Das Dokument ist ein normales .NET-Objekt und wird danach hier verwendet.
$script:DocOpenScript = {
    param($path, $pw, $user, $modulePath)
    $ErrorActionPreference = 'Stop'
    if ($modulePath) { $env:PSModulePath = $modulePath }
    if (-not (Get-Module RoyalDocument.PowerShell)) { Import-Module RoyalDocument.PowerShell }
    $store = New-RoyalStore -UserName $user
    $a = @{ Store = $store; FileName = $path }
    if ($pw -and $pw.Length -gt 0) { $a.Password = $pw }
    $doc = Open-RoyalDocument @a
    [pscustomobject]@{ Store = $store; Doc = $doc }
}.ToString()

function Open-RoyalDocumentAsync {
    param([string]$Path, [System.Security.SecureString]$DocPassword)
    if (-not $script:DocRunspace -or $script:DocRunspace.RunspaceStateInfo.State -ne 'Opened') {
        $script:DocRunspace = [runspacefactory]::CreateRunspace()
        $script:DocRunspace.Open()
    }
    $ps = [powershell]::Create()
    $ps.Runspace = $script:DocRunspace
    [void]$ps.AddScript($script:DocOpenScript).AddArgument($Path).AddArgument($DocPassword).AddArgument("$env:USERDOMAIN\$env:USERNAME").AddArgument($env:PSModulePath)
    try {
        $h = $ps.BeginInvoke()
        while (-not $h.IsCompleted) { Invoke-UiPump -Force; Start-Sleep -Milliseconds 25 }
        $out = $ps.EndInvoke($h)
        if ($ps.Streams.Error.Count) { throw $ps.Streams.Error[0].Exception }
        $r = @($out)[0]
        if (-not $r) { throw 'Open-RoyalDocument hat nichts zurückgegeben.' }
        $script:Store = Get-Base $r.Store
        $script:Doc = Get-Base $r.Doc
    } finally {
        $ps.Dispose()
    }
}

function Open-LocalDocument {
    param([string]$Path, [System.Security.SecureString]$DocPassword)
    # Dokumente im Zwischenspeicher bleiben geöffnet; nur ungespeicherte werden geschlossen
    if ($script:Doc -and -not (Test-DocCached $script:Doc)) { try { Close-RoyalDocument -Document $script:Doc } catch { } }
    $sw = [Diagnostics.Stopwatch]::StartNew()
    try {
        Open-RoyalDocumentAsync -Path $Path -DocPassword $DocPassword
    } catch {
        # Fallback: wie bisher direkt öffnen (z. B. falls das Modul im Hintergrund nicht lädt)
        Write-Log "Öffnen im Hintergrund fehlgeschlagen, öffne direkt: $($_.Exception.Message)"
        $script:Store = New-RoyalStore -UserName "$env:USERDOMAIN\$env:USERNAME"
        $openArgs = @{ Store = $script:Store; FileName = $Path }
        if ($DocPassword -and $DocPassword.Length -gt 0) { $openArgs.Password = $DocPassword }
        $script:Doc = Open-RoyalDocument @openArgs
    }
    Write-Log "Open-RoyalDocument: $($sw.ElapsedMilliseconds) ms, Typ=$(if ($script:Doc) { $script:Doc.GetType().FullName } else { 'NULL' })"
    if (-not $script:Doc) { throw "Open-RoyalDocument hat kein Dokument zurückgegeben (Dokument-Passwort?). Details: $script:LogFile" }
}

function Get-ConnProto {
    param($o)
    $t = $o.GetType().Name
    if ($t -match 'RDS|RDP|RemoteDesktop') { return 'RDP' }
    if ($t -match 'SSH|Terminal') { return 'SSH' }
    if ($t -match 'Web') { return 'Web' }
    if ($t -match 'VNC') { return 'VNC' }
    return 'Andere'
}

# Browser-Link eines Credentials: URL-Feld, sonst erster http(s)-/www-Link aus der Beschreibung
function Get-CredLink {
    param([string]$Url, [string]$Description)
    if ($Url -and $Url.Trim()) { return $Url.Trim() }
    if ($Description -match '(?i)\b(https?://[^\s<>"'']+|www\.[^\s<>"'']+)') { return $Matches[1].TrimEnd('.', ',', ';', ')', ']') }
    return ''
}

# Nur echte Web-Adressen öffnen – keine Dateipfade oder Programme aus den Serverdaten starten
function ConvertTo-WebUrl {
    param([string]$Value)
    $url = "$Value".Trim()
    if (-not $url) { return $null }
    if ($url -notmatch '^[a-z][a-z0-9+\-.]*://') { $url = "https://$url" }
    $u = $null
    if (-not [Uri]::TryCreate($url, [UriKind]::Absolute, [ref]$u) -or $u.Scheme -notin 'http', 'https') { return $null }
    return $u.AbsoluteUri
}

# Hält das Fenster bei langen Schleifen am Leben: zeichnet neu und verarbeitet Windows-Nachrichten
# (kein "Keine Rückmeldung"), Klicks werden aber erst danach ausgeführt – daher keine Überschneidungen.
$script:PumpSw = [Diagnostics.Stopwatch]::StartNew()
function Invoke-UiPump {
    param([switch]$Force)
    if (-not $Force -and $script:PumpSw.ElapsedMilliseconds -lt 120) { return }
    $script:PumpSw.Restart()
    if (-not $window) { return }
    try { $window.Dispatcher.Invoke([action] {}, [System.Windows.Threading.DispatcherPriority]::Render) } catch { }
}

# ---------------------------------------------------------------- Index aufbauen
function Build-Index {
    $script:ParentMap = @{}
    $swIdx = [Diagnostics.Stopwatch]::StartNew()
    $all = Get-AllRoyalObjects -Root $script:Doc

    $entries = New-Object System.Collections.Generic.List[object]
    $byId    = @{}
    $byName  = @{}
    $inlineById = @{}

    foreach ($o in $all) {
        Invoke-UiPump
        if ($o.GetType().Name -ne 'RoyalCredential') { continue }
        $desc = [string](Get-Prop $o 'Description')
        $e = [pscustomobject]@{
            Kind        = 'Credential'
            Name        = [string]$o.Name
            Username    = [string](Get-Prop $o 'UserName', 'Username')
            Path        = Get-ObjPath $o
            Description = $desc
            Url         = Get-CredLink ([string](Get-Prop $o 'URL', 'Url', 'URI', 'Uri')) $desc
            HasPassword = ''
            UsageCount  = 0
            Usages      = New-Object System.Collections.Generic.List[object]
            Source      = $o
            PwProps     = @('Password')
            Search      = ''
        }
        $entries.Add($e)
        $byId[(Get-ObjId $o)] = $e
        $key = $e.Name.ToLowerInvariant()
        if (-not $byName.ContainsKey($key)) { $byName[$key] = New-Object System.Collections.Generic.List[object] }
        $byName[$key].Add($e)
    }

    # Inline-Credentials (CredentialMode 2) an Verbindungen/Ordnern
    foreach ($o in $all) {
        Invoke-UiPump
        if ($o.GetType().Name -eq 'RoyalCredential') { continue }
        if ([int](Get-Prop $o 'CredentialMode') -ne 2) { continue }
        $user = [string](Get-Prop $o 'CredentialUsername', 'CredentialUserName')
        if (-not $user) { continue }
        $desc = [string](Get-Prop $o 'Description')
        # Bei Web-Verbindungen ist die URI selbst der Link
        $link = if ((Get-ConnProto $o) -eq 'Web') { [string](Get-Prop $o 'URI', 'Uri', 'URL') } else { '' }
        $e = [pscustomobject]@{
            Kind        = 'Inline'
            Name        = "$($o.Name)  [inline]"
            Username    = $user
            Path        = Get-ObjPath $o
            Description = $desc
            Url         = Get-CredLink $link $desc
            HasPassword = ''
            UsageCount  = 0
            Usages      = New-Object System.Collections.Generic.List[object]
            Source      = $o
            PwProps     = @('CredentialPassword')
            Search      = ''
        }
        $entries.Add($e)
        $inlineById[(Get-ObjId $o)] = $e
    }

    # Effektives Credential eines Objekts auflösen (inkl. Vererbung)
    $resolve = $null
    $resolve = {
        param($obj, $depth)
        if ($depth -gt 64) { return $null }
        if ((Get-Prop $obj 'CredentialFromParent') -eq $true) {
            $p = Get-ParentObj $obj
            if (Test-IsDocument $p) { return $null }
            $r = & $resolve $p ($depth + 1)
            if ($r) { return @{ Entries = $r.Entries; Via = "geerbt von '$($p.Name)'" } }
            return $null
        }
        switch ([int](Get-Prop $obj 'CredentialMode')) {
            2 { $e = $inlineById[(Get-ObjId $obj)]; if ($e) { return @{ Entries = @($e); Via = 'direkt (inline)' } } }
            3 { $e = $byId["$(Get-Prop $obj 'CredentialId', 'CredentialID')"]; if ($e) { return @{ Entries = @($e); Via = 'per ID' } } }
            4 {
                $n = "$(Get-Prop $obj 'CredentialName')".ToLowerInvariant()
                if ($byName.ContainsKey($n)) { return @{ Entries = $byName[$n].ToArray(); Via = 'per Name' } }
            }
        }
        return $null
    }

    $conns = New-Object System.Collections.Generic.List[object]
    foreach ($o in $all) {
        Invoke-UiPump
        $t = $o.GetType().Name
        if ($t -eq 'RoyalCredential') { continue }
        $hasCredProps = $o.PSObject.Properties['CredentialMode'] -or $o.PSObject.Properties['CredentialFromParent']
        $r = if ($hasCredProps) { & $resolve $o 0 } else { $null }

        # Verbindungen für den Reiter "Verbindungen" sammeln
        if ($t -like 'Royal*Connection') {
            $cred = if ($r) { @($r.Entries)[0] } else { $null }
            $hostVal = [string](Get-Prop $o 'URI', 'Uri', 'URL')
            $portVal = 0
            $pv = Get-Prop $o 'Port', 'RDPPort'
            if ($pv) { [void][int]::TryParse("$pv", [ref]$portVal) }
            $c = [pscustomobject]@{
                Kind        = 'Conn'
                Id          = Get-ObjId $o
                IconKey     = ''; IconGlyph = ''; IconColor = '#64748B'; IconBg = '#2264748B'; IconImage = $null
                GlyphVis    = 'Visible'; ImageVis = 'Collapsed'
                IsFav       = $false; StarGlyph = ''; StarOpacity = 0.35; StarVis = 'Visible'; TileGroup = ''
                Name        = [string]$o.Name
                Proto       = Get-ConnProto $o
                Typ         = Get-FriendlyType $o
                Host        = $hostVal
                Port        = $portVal
                Path        = Get-ObjPath $o
                Description = [string](Get-Prop $o 'Description')
                Cred        = $cred
                Username    = if ($cred) { $cred.Username } else { '' }
                CredName    = if ($cred) { $cred.Name } else { '' }
                CredVia     = if ($r) { $r.Via } else { 'keine' }
                Source      = $o
                Search      = $null
            }
            $c.Search = @{
                Name = $c.Name; Username = $c.Username; Path = $c.Path; Desc = $c.Description
                Usage = "$($c.Host) $($c.Proto) $($c.Typ)"
            }
            $c.Search.All = ($c.Name, $c.Host, $c.Username, $c.Path, $c.Description, $c.Proto, $c.CredName) -join ' | '
            $conns.Add($c)
        }

        if (-not $r) { continue }
        foreach ($e in $r.Entries) {
            $e.Usages.Add([pscustomobject]@{
                Name = [string]$o.Name
                Typ  = Get-FriendlyType $o
                Host = [string](Get-Prop $o 'URI', 'Uri', 'URL')
                Pfad = Get-ObjPath $o
                Via  = $r.Via
            })
        }
    }

    foreach ($e in $entries) {
        Invoke-UiPump
        $e.UsageCount  = $e.Usages.Count
        $pw = Get-Prop $e.Source $e.PwProps
        $e.HasPassword = if ($pw) { 'ja' } else { '–' }
        $usageText = ($e.Usages | ForEach-Object { "$($_.Name) $($_.Host) $($_.Pfad)" }) -join ' '
        $e.Search = @{
            Name     = $e.Name
            Username = $e.Username
            Path     = $e.Path
            Desc     = $e.Description
            Usage    = $usageText
        }
        $e.Search.All = ($e.Name, $e.Username, $e.Path, $e.Description, $e.Url, $usageText) -join ' | '
    }
    # Als einfache Arrays ablegen: @() auf generische Listen löst in PowerShell 5.1
    # "Die Argumenttypen stimmen nicht überein" aus
    $script:Entries = [object[]]$entries.ToArray()
    $script:ConnEntries = [object[]]$conns.ToArray()
    foreach ($c in $script:ConnEntries) { Update-ConnDecor $c }
    # Dokument-Zuordnung (für "Alle Kunden durchsuchen")
    foreach ($x in @($script:Entries) + @($script:ConnEntries)) {
        if (-not $x) { continue }
        $dn = ([string]$script:DocName) -replace '\\', '/'
        $full = if ($x.Path -eq '\') { "\$dn" } else { "\$dn$($x.Path)" }
        $x | Add-Member -NotePropertyName DocKey  -NotePropertyValue $script:DocKey  -Force
        $x | Add-Member -NotePropertyName DocName -NotePropertyValue $script:DocName -Force
        $x | Add-Member -NotePropertyName FullPath -NotePropertyValue $full -Force
    }
    $connTypes = ($all | Where-Object { $_.GetType().Name -like '*Connection*' } | Group-Object { $_.GetType().Name } | ForEach-Object { "$($_.Name)=$($_.Count)" }) -join ', '
    Write-Log "Verbindungstypen im Dokument: $connTypes"
    Write-Log ("Erste Verbindungen: " + (($conns | Select-Object -First 3 | ForEach-Object { "$($_.Name) [$($_.Proto)] $($_.Host) $($_.Path)" }) -join ' ; '))
    Write-Log "Index: $($entries.Count) Credentials, $($conns.Count) Verbindungen, $($swIdx.ElapsedMilliseconds) ms gesamt"
    $script:IndexMs = $swIdx.ElapsedMilliseconds
    $script:ObjCount = $all.Count
}

# ---------------------------------------------------------------- UI
[xml]$xaml = @'
<Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        xmlns:sys="clr-namespace:System;assembly=mscorlib"
        Title="RoyalLauncher" Height="880" Width="1460" MinWidth="900" MinHeight="560"
        WindowStartupLocation="CenterScreen" FontFamily="Segoe UI" FontSize="13"
        Background="{DynamicResource Bg}" Foreground="{DynamicResource Text}"
        UseLayoutRounding="True" TextOptions.TextFormattingMode="Display">
  <Window.Resources>
    <FontFamily x:Key="IconFont">Segoe Fluent Icons, Segoe MDL2 Assets</FontFamily>
    <sys:Int32 x:Key="TileCols">5</sys:Int32>

    <!-- Farben (werden beim Theme-Wechsel zur Laufzeit ersetzt) -->
    <SolidColorBrush x:Key="Bg" Color="#F3F5F9"/>
    <SolidColorBrush x:Key="CardBg" Color="#FFFFFF"/>
    <SolidColorBrush x:Key="Text" Color="#1F2937"/>
    <SolidColorBrush x:Key="Muted" Color="#6B7280"/>
    <SolidColorBrush x:Key="Line" Color="#E2E6EE"/>
    <SolidColorBrush x:Key="Hover" Color="#F1F4F9"/>
    <SolidColorBrush x:Key="Accent" Color="#2563EB"/>
    <SolidColorBrush x:Key="AccentHover" Color="#1D4ED8"/>
    <SolidColorBrush x:Key="AccentLight" Color="#E8F0FE"/>
    <SolidColorBrush x:Key="OnAccent" Color="#FFFFFF"/>
    <SolidColorBrush x:Key="InputBg" Color="#FFFFFF"/>
    <SolidColorBrush x:Key="FieldBg" Color="#F8FAFC"/>
    <SolidColorBrush x:Key="AltRow" Color="#FAFBFD"/>
    <SolidColorBrush x:Key="SearchBg" Color="#FAFBFD"/>
    <SolidColorBrush x:Key="Badge" Color="#EEF2F7"/>
    <SolidColorBrush x:Key="Placeholder" Color="#9CA3AF"/>
    <SolidColorBrush x:Key="ToastBg" Color="#1F2937"/>
    <SolidColorBrush x:Key="ToastText" Color="#FFFFFF"/>
    <SolidColorBrush x:Key="DangerFg" Color="#B91C1C"/>
    <SolidColorBrush x:Key="DangerLine" Color="#FCA5A5"/>
    <SolidColorBrush x:Key="SelText" Color="#1F2937"/>
    <SolidColorBrush x:Key="ScrollThumb" Color="#C7CDD8"/>
    <SolidColorBrush x:Key="KeyIcon" Color="#D97706"/>

    <Style x:Key="Card" TargetType="Border">
      <Setter Property="Background" Value="{DynamicResource CardBg}"/>
      <Setter Property="BorderBrush" Value="{DynamicResource Line}"/>
      <Setter Property="BorderThickness" Value="1"/>
      <Setter Property="CornerRadius" Value="10"/>
      <Setter Property="Padding" Value="14"/>
    </Style>

    <Style x:Key="Label" TargetType="TextBlock">
      <Setter Property="Foreground" Value="{DynamicResource Muted}"/>
      <Setter Property="FontSize" Value="11.5"/>
      <Setter Property="Margin" Value="1,0,0,4"/>
    </Style>

    <Style x:Key="SectionTitle" TargetType="TextBlock">
      <Setter Property="FontSize" Value="13"/>
      <Setter Property="FontWeight" Value="SemiBold"/>
      <Setter Property="Margin" Value="0,0,0,8"/>
    </Style>

    <Style x:Key="Icon" TargetType="TextBlock">
      <Setter Property="FontFamily" Value="{StaticResource IconFont}"/>
      <Setter Property="VerticalAlignment" Value="Center"/>
      <Setter Property="FontSize" Value="14"/>
    </Style>

    <Style TargetType="ToolTip">
      <Setter Property="Background" Value="{DynamicResource CardBg}"/>
      <Setter Property="Foreground" Value="{DynamicResource Text}"/>
      <Setter Property="BorderBrush" Value="{DynamicResource Line}"/>
    </Style>

    <Style TargetType="Button">
      <Setter Property="Background" Value="{DynamicResource CardBg}"/>
      <Setter Property="Foreground" Value="{DynamicResource Text}"/>
      <Setter Property="BorderBrush" Value="{DynamicResource Line}"/>
      <Setter Property="BorderThickness" Value="1"/>
      <Setter Property="Padding" Value="14,7"/>
      <Setter Property="Cursor" Value="Hand"/>
      <Setter Property="FontWeight" Value="SemiBold"/>
      <Setter Property="HorizontalContentAlignment" Value="Center"/>
      <Setter Property="VerticalContentAlignment" Value="Center"/>
      <Setter Property="Template">
        <Setter.Value>
          <ControlTemplate TargetType="Button">
            <Border x:Name="Bd" Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}"
                    BorderThickness="{TemplateBinding BorderThickness}" CornerRadius="6" Padding="{TemplateBinding Padding}">
              <ContentPresenter HorizontalAlignment="{TemplateBinding HorizontalContentAlignment}"
                                VerticalAlignment="{TemplateBinding VerticalContentAlignment}"/>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property="IsEnabled" Value="False">
                <Setter TargetName="Bd" Property="Opacity" Value="0.45"/>
              </Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
      <Style.Triggers>
        <Trigger Property="IsMouseOver" Value="True">
          <Setter Property="Background" Value="{DynamicResource Hover}"/>
        </Trigger>
      </Style.Triggers>
    </Style>

    <Style x:Key="Primary" TargetType="Button" BasedOn="{StaticResource {x:Type Button}}">
      <Setter Property="Background" Value="{DynamicResource Accent}"/>
      <Setter Property="BorderBrush" Value="{DynamicResource Accent}"/>
      <Setter Property="Foreground" Value="{DynamicResource OnAccent}"/>
      <Style.Triggers>
        <Trigger Property="IsMouseOver" Value="True">
          <Setter Property="Background" Value="{DynamicResource AccentHover}"/>
        </Trigger>
      </Style.Triggers>
    </Style>

    <Style x:Key="Danger" TargetType="Button" BasedOn="{StaticResource {x:Type Button}}">
      <Setter Property="Foreground" Value="{DynamicResource DangerFg}"/>
      <Setter Property="BorderBrush" Value="{DynamicResource DangerLine}"/>
    </Style>

    <Style x:Key="Ghost" TargetType="Button" BasedOn="{StaticResource {x:Type Button}}">
      <Setter Property="Background" Value="Transparent"/>
      <Setter Property="BorderBrush" Value="Transparent"/>
      <Setter Property="Padding" Value="8,6"/>
      <Setter Property="FontWeight" Value="Normal"/>
    </Style>

    <Style x:Key="TabOff" TargetType="Button" BasedOn="{StaticResource Ghost}">
      <Setter Property="Foreground" Value="{DynamicResource Muted}"/>
      <Setter Property="FontWeight" Value="SemiBold"/>
      <Setter Property="Padding" Value="12,6"/>
    </Style>
    <Style x:Key="TabOn" TargetType="Button" BasedOn="{StaticResource Ghost}">
      <Setter Property="Background" Value="{DynamicResource AccentLight}"/>
      <Setter Property="Foreground" Value="{DynamicResource Accent}"/>
      <Setter Property="FontWeight" Value="SemiBold"/>
      <Setter Property="Padding" Value="12,6"/>
      <Style.Triggers>
        <Trigger Property="IsMouseOver" Value="True">
          <Setter Property="Background" Value="{DynamicResource AccentLight}"/>
        </Trigger>
      </Style.Triggers>
    </Style>

    <Style TargetType="TextBox">
      <Setter Property="Padding" Value="8,6"/>
      <Setter Property="Foreground" Value="{DynamicResource Text}"/>
      <Setter Property="CaretBrush" Value="{DynamicResource Text}"/>
      <Setter Property="BorderBrush" Value="{DynamicResource Line}"/>
      <Setter Property="BorderThickness" Value="1"/>
      <Setter Property="Background" Value="{DynamicResource InputBg}"/>
      <Setter Property="VerticalContentAlignment" Value="Center"/>
      <Setter Property="Template">
        <Setter.Value>
          <ControlTemplate TargetType="TextBox">
            <Border x:Name="Bd" Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}"
                    BorderThickness="{TemplateBinding BorderThickness}" CornerRadius="6">
              <ScrollViewer x:Name="PART_ContentHost" Margin="{TemplateBinding Padding}" VerticalAlignment="Center"/>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property="IsKeyboardFocused" Value="True">
                <Setter TargetName="Bd" Property="BorderBrush" Value="{DynamicResource Accent}"/>
              </Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>

    <Style TargetType="PasswordBox">
      <Setter Property="Padding" Value="8,6"/>
      <Setter Property="Foreground" Value="{DynamicResource Text}"/>
      <Setter Property="CaretBrush" Value="{DynamicResource Text}"/>
      <Setter Property="BorderBrush" Value="{DynamicResource Line}"/>
      <Setter Property="BorderThickness" Value="1"/>
      <Setter Property="Background" Value="{DynamicResource InputBg}"/>
      <Setter Property="Template">
        <Setter.Value>
          <ControlTemplate TargetType="PasswordBox">
            <Border x:Name="Bd" Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}"
                    BorderThickness="{TemplateBinding BorderThickness}" CornerRadius="6">
              <ScrollViewer x:Name="PART_ContentHost" Margin="{TemplateBinding Padding}" VerticalAlignment="Center"/>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property="IsKeyboardFocused" Value="True">
                <Setter TargetName="Bd" Property="BorderBrush" Value="{DynamicResource Accent}"/>
              </Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>

    <Style TargetType="ComboBoxItem">
      <Setter Property="Foreground" Value="{DynamicResource Text}"/>
      <Setter Property="Cursor" Value="Hand"/>
      <Setter Property="Template">
        <Setter.Value>
          <ControlTemplate TargetType="ComboBoxItem">
            <Border x:Name="Bd" Background="Transparent" Padding="10,6" CornerRadius="4" Margin="2,1">
              <ContentPresenter/>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property="IsHighlighted" Value="True">
                <Setter TargetName="Bd" Property="Background" Value="{DynamicResource Hover}"/>
              </Trigger>
              <Trigger Property="IsSelected" Value="True">
                <Setter TargetName="Bd" Property="Background" Value="{DynamicResource AccentLight}"/>
              </Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>

    <Style TargetType="ComboBox">
      <Setter Property="Height" Value="32"/>
      <Setter Property="Foreground" Value="{DynamicResource Text}"/>
      <Setter Property="Cursor" Value="Hand"/>
      <Setter Property="Template">
        <Setter.Value>
          <ControlTemplate TargetType="ComboBox">
            <Grid>
              <ToggleButton Focusable="False" ClickMode="Press"
                            IsChecked="{Binding IsDropDownOpen, Mode=TwoWay, RelativeSource={RelativeSource TemplatedParent}}">
                <ToggleButton.Template>
                  <ControlTemplate TargetType="ToggleButton">
                    <Border x:Name="Bd" Background="{DynamicResource InputBg}" BorderBrush="{DynamicResource Line}" BorderThickness="1" CornerRadius="6">
                      <TextBlock Text="&#xE70D;" FontFamily="{StaticResource IconFont}" FontSize="10" HorizontalAlignment="Right"
                                 VerticalAlignment="Center" Margin="0,0,10,0" Foreground="{DynamicResource Muted}"/>
                    </Border>
                    <ControlTemplate.Triggers>
                      <Trigger Property="IsMouseOver" Value="True">
                        <Setter TargetName="Bd" Property="BorderBrush" Value="{DynamicResource Accent}"/>
                      </Trigger>
                    </ControlTemplate.Triggers>
                  </ControlTemplate>
                </ToggleButton.Template>
              </ToggleButton>
              <ContentPresenter IsHitTestVisible="False" Margin="10,0,28,0" VerticalAlignment="Center" HorizontalAlignment="Left"
                                Content="{TemplateBinding SelectionBoxItem}"
                                ContentTemplate="{TemplateBinding SelectionBoxItemTemplate}"
                                ContentTemplateSelector="{TemplateBinding ItemTemplateSelector}"
                                ContentStringFormat="{TemplateBinding SelectionBoxItemStringFormat}"/>
              <Popup x:Name="PART_Popup" Placement="Bottom" AllowsTransparency="True" Focusable="False"
                     IsOpen="{TemplateBinding IsDropDownOpen}" PopupAnimation="Fade">
                <Border Background="{DynamicResource CardBg}" BorderBrush="{DynamicResource Line}" BorderThickness="1"
                        CornerRadius="6" Margin="0,4,0,0" Padding="2"
                        MinWidth="{Binding ActualWidth, RelativeSource={RelativeSource TemplatedParent}}"
                        MaxHeight="{TemplateBinding MaxDropDownHeight}">
                  <ScrollViewer SnapsToDevicePixels="True">
                    <ItemsPresenter KeyboardNavigation.DirectionalNavigation="Contained"/>
                  </ScrollViewer>
                </Border>
              </Popup>
            </Grid>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>

    <Style TargetType="CheckBox">
      <Setter Property="VerticalAlignment" Value="Center"/>
      <Setter Property="VerticalContentAlignment" Value="Center"/>
      <Setter Property="Foreground" Value="{DynamicResource Text}"/>
      <Setter Property="Margin" Value="0,0,14,0"/>
      <Setter Property="Cursor" Value="Hand"/>
    </Style>

    <Style TargetType="ScrollBar">
      <Setter Property="Width" Value="10"/>
      <Setter Property="MinWidth" Value="10"/>
      <Setter Property="Background" Value="Transparent"/>
      <Setter Property="Template">
        <Setter.Value>
          <ControlTemplate TargetType="ScrollBar">
            <Track x:Name="PART_Track" IsDirectionReversed="True">
              <Track.Thumb>
                <Thumb>
                  <Thumb.Template>
                    <ControlTemplate TargetType="Thumb">
                      <Border Background="{DynamicResource ScrollThumb}" CornerRadius="4" Margin="2"/>
                    </ControlTemplate>
                  </Thumb.Template>
                </Thumb>
              </Track.Thumb>
            </Track>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
      <Style.Triggers>
        <Trigger Property="Orientation" Value="Horizontal">
          <Setter Property="Width" Value="Auto"/>
          <Setter Property="MinWidth" Value="0"/>
          <Setter Property="Height" Value="10"/>
          <Setter Property="MinHeight" Value="10"/>
          <Setter Property="Template">
            <Setter.Value>
              <ControlTemplate TargetType="ScrollBar">
                <Track x:Name="PART_Track">
                  <Track.Thumb>
                    <Thumb>
                      <Thumb.Template>
                        <ControlTemplate TargetType="Thumb">
                          <Border Background="{DynamicResource ScrollThumb}" CornerRadius="4" Margin="2"/>
                        </ControlTemplate>
                      </Thumb.Template>
                    </Thumb>
                  </Track.Thumb>
                </Track>
              </ControlTemplate>
            </Setter.Value>
          </Setter>
        </Trigger>
      </Style.Triggers>
    </Style>

    <Style TargetType="DataGrid">
      <Setter Property="Background" Value="{DynamicResource CardBg}"/>
      <Setter Property="RowBackground" Value="{DynamicResource CardBg}"/>
      <Setter Property="AlternatingRowBackground" Value="{DynamicResource AltRow}"/>
      <Setter Property="Foreground" Value="{DynamicResource Text}"/>
      <Setter Property="BorderThickness" Value="0"/>
      <Setter Property="RowHeight" Value="32"/>
      <Setter Property="GridLinesVisibility" Value="None"/>
      <Setter Property="HeadersVisibility" Value="Column"/>
      <Setter Property="SelectionMode" Value="Single"/>
      <Setter Property="IsReadOnly" Value="True"/>
      <Setter Property="AutoGenerateColumns" Value="False"/>
      <Setter Property="CanUserResizeRows" Value="False"/>
      <Setter Property="RowHeaderWidth" Value="0"/>
    </Style>
    <Style TargetType="DataGridColumnHeader">
      <Setter Property="Background" Value="{DynamicResource CardBg}"/>
      <Setter Property="Foreground" Value="{DynamicResource Muted}"/>
      <Setter Property="FontWeight" Value="SemiBold"/>
      <Setter Property="FontSize" Value="12"/>
      <Setter Property="Padding" Value="10,8"/>
      <Setter Property="BorderBrush" Value="{DynamicResource Line}"/>
      <Setter Property="BorderThickness" Value="0,0,0,1"/>
    </Style>
    <Style TargetType="DataGridCell">
      <Setter Property="BorderThickness" Value="0"/>
      <Setter Property="FocusVisualStyle" Value="{x:Null}"/>
      <Setter Property="Template">
        <Setter.Value>
          <ControlTemplate TargetType="DataGridCell">
            <Border Background="{TemplateBinding Background}" Padding="10,0">
              <ContentPresenter VerticalAlignment="Center"/>
            </Border>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
      <Style.Triggers>
        <Trigger Property="IsSelected" Value="True">
          <Setter Property="Background" Value="{DynamicResource AccentLight}"/>
          <Setter Property="Foreground" Value="{DynamicResource SelText}"/>
        </Trigger>
      </Style.Triggers>
    </Style>
    <Style TargetType="DataGridRow">
      <Style.Triggers>
        <Trigger Property="IsMouseOver" Value="True">
          <Setter Property="Background" Value="{DynamicResource Hover}"/>
        </Trigger>
      </Style.Triggers>
    </Style>

    <Style TargetType="TreeView">
      <Setter Property="BorderThickness" Value="0"/>
      <Setter Property="Background" Value="{DynamicResource CardBg}"/>
      <Setter Property="Foreground" Value="{DynamicResource Text}"/>
    </Style>
    <Style TargetType="TreeViewItem">
      <Setter Property="Padding" Value="3,3"/>
      <Setter Property="Foreground" Value="{DynamicResource Text}"/>
      <Setter Property="Cursor" Value="Hand"/>
    </Style>
  </Window.Resources>

  <Grid x:Name="RootGrid">
    <Grid.LayoutTransform>
      <ScaleTransform x:Name="ZoomTransform" ScaleX="1" ScaleY="1"/>
    </Grid.LayoutTransform>

    <DockPanel Margin="16,12,16,10">

      <!-- Kopfzeile -->
      <Grid DockPanel.Dock="Top" Margin="0,0,0,12">
        <Grid.ColumnDefinitions>
          <ColumnDefinition Width="Auto"/>
          <ColumnDefinition Width="*"/>
          <ColumnDefinition Width="Auto"/>
          <ColumnDefinition Width="Auto"/>
        </Grid.ColumnDefinitions>
        <Border Width="40" Height="40" CornerRadius="10" Background="{DynamicResource Accent}" Margin="0,0,12,0">
          <TextBlock Text="&#xE7F4;" Style="{StaticResource Icon}" FontSize="20" Foreground="White" HorizontalAlignment="Center"/>
        </Border>
        <StackPanel Grid.Column="1" VerticalAlignment="Center">
          <TextBlock Text="RoyalLauncher" FontSize="20" FontWeight="SemiBold"/>
          <TextBlock x:Name="TxtDocTitle" Text="Kein Dokument geöffnet" Foreground="{DynamicResource Muted}"/>
        </StackPanel>
        <Border Grid.Column="2" x:Name="PillConn" CornerRadius="14" Padding="12,5" Background="#22808080" VerticalAlignment="Center" Margin="0,0,14,0">
          <StackPanel Orientation="Horizontal">
            <Ellipse x:Name="DotConn" Width="9" Height="9" Fill="#9CA3AF" Margin="0,0,8,0" VerticalAlignment="Center"/>
            <TextBlock x:Name="TxtConn" Text="Nicht verbunden" FontSize="12"/>
          </StackPanel>
        </Border>
        <Border Grid.Column="3" Style="{StaticResource Card}" Padding="3" CornerRadius="8" VerticalAlignment="Center">
          <StackPanel Orientation="Horizontal">
            <Button x:Name="BtnZoomOut" Style="{StaticResource Ghost}" ToolTip="Verkleinern">
              <TextBlock Text="&#xE71F;" Style="{StaticResource Icon}"/>
            </Button>
            <TextBlock x:Name="TxtZoom" Text="100 %" Width="48" TextAlignment="Center" VerticalAlignment="Center" FontSize="12"
                       Foreground="{DynamicResource Muted}" Cursor="Hand" ToolTip="Klick = 100 %"/>
            <Button x:Name="BtnZoomIn" Style="{StaticResource Ghost}" ToolTip="Vergrößern">
              <TextBlock Text="&#xE8A3;" Style="{StaticResource Icon}"/>
            </Button>
            <Border Width="1" Background="{DynamicResource Line}" Margin="4,4"/>
            <Button x:Name="BtnTheme" Style="{StaticResource Ghost}" ToolTip="Hell / Dunkel umschalten">
              <TextBlock x:Name="TxtThemeGlyph" Text="&#xE708;" Style="{StaticResource Icon}"/>
            </Button>
            <Button x:Name="BtnWartung" Style="{StaticResource Ghost}" ToolTip="Wartung">
              <TextBlock Text="&#xE90F;" Style="{StaticResource Icon}"/>
            </Button>
            <Button x:Name="BtnSettings" Style="{StaticResource Ghost}" ToolTip="Einstellungen: Hotkeys, Maus, Darstellung">
              <TextBlock Text="&#xE713;" Style="{StaticResource Icon}"/>
            </Button>
          </StackPanel>
        </Border>
      </Grid>

      <!-- Statusleiste -->
      <Grid DockPanel.Dock="Bottom" Margin="2,8,0,0">
        <Grid.ColumnDefinitions>
          <ColumnDefinition Width="Auto"/>
          <ColumnDefinition Width="*"/>
        </Grid.ColumnDefinitions>
        <ProgressBar x:Name="PrgBusy" Width="110" Height="4" IsIndeterminate="True" Margin="0,0,10,0"
                     Visibility="Collapsed" Foreground="{DynamicResource Accent}" BorderThickness="0" Background="{DynamicResource Line}"/>
        <TextBlock Grid.Column="1" x:Name="TxtStatus" Foreground="{DynamicResource Muted}" FontSize="12" TextTrimming="CharacterEllipsis"/>
      </Grid>

      <!-- Verbindung -->
      <Border DockPanel.Dock="Top" Style="{StaticResource Card}" Margin="0,0,0,12" Padding="14,10">
        <StackPanel>
          <Grid x:Name="HdrConn" Background="Transparent" Cursor="Hand">
            <Grid.ColumnDefinitions>
              <ColumnDefinition Width="Auto"/>
              <ColumnDefinition Width="*"/>
              <ColumnDefinition Width="Auto"/>
            </Grid.ColumnDefinitions>
            <StackPanel Orientation="Horizontal">
              <TextBlock Text="&#xE774;" Style="{StaticResource Icon}" Foreground="{DynamicResource Accent}" Margin="0,0,8,0"/>
              <TextBlock Text="Verbindung &amp; Dokument" FontWeight="SemiBold"/>
            </StackPanel>
            <TextBlock Grid.Column="1" x:Name="TxtConnSummary" Foreground="{DynamicResource Muted}" Margin="12,0,0,0" TextTrimming="CharacterEllipsis"/>
            <TextBlock Grid.Column="2" x:Name="TxtConnChevron" Text="&#xE70E;" Style="{StaticResource Icon}" FontSize="11" Foreground="{DynamicResource Muted}"/>
          </Grid>
          <StackPanel x:Name="PnlConn" Margin="0,12,0,2">
            <WrapPanel>
              <StackPanel Margin="0,0,12,8">
                <TextBlock Text="Royal Server" Style="{StaticResource Label}"/>
                <TextBox x:Name="TxtServer" Width="210"/>
              </StackPanel>
              <StackPanel Margin="0,0,12,8">
                <TextBlock Text="Port" Style="{StaticResource Label}"/>
                <TextBox x:Name="TxtPort" Width="70"/>
              </StackPanel>
              <StackPanel Margin="0,0,16,8" VerticalAlignment="Bottom">
                <CheckBox x:Name="ChkSsl" Content="SSL" Margin="0,0,0,8"/>
              </StackPanel>
              <StackPanel Margin="0,0,12,8">
                <TextBlock Text="Benutzer" Style="{StaticResource Label}"/>
                <TextBox x:Name="TxtUser" Width="190" ToolTip="DOMÄNE\benutzer – wie bei der Royal-Server-Anmeldung in Royal TS"/>
              </StackPanel>
              <StackPanel Margin="0,0,12,8">
                <TextBlock Text="Passwort" Style="{StaticResource Label}"/>
                <PasswordBox x:Name="PwdServer" Width="170" ToolTip="Enter = Dokumentliste laden"/>
              </StackPanel>
              <StackPanel Margin="0,0,12,8">
                <TextBlock Text="MFA-Code" Style="{StaticResource Label}"/>
                <TextBox x:Name="TxtMfa" Width="90" MaxLength="8" FontFamily="Consolas"
                         ToolTip="Nur falls die Modulversion MFA unterstützt – sonst leer lassen"/>
              </StackPanel>
              <StackPanel Margin="0,0,0,8" VerticalAlignment="Bottom">
                <Button x:Name="BtnList" Style="{StaticResource Primary}">
                  <StackPanel Orientation="Horizontal">
                    <TextBlock Text="&#xE72C;" Style="{StaticResource Icon}" Margin="0,0,8,0"/>
                    <TextBlock Text="Anmelden &amp; Liste laden"/>
                  </StackPanel>
                </Button>
              </StackPanel>
            </WrapPanel>
            <Border Height="1" Background="{DynamicResource Line}" Margin="0,4,0,10"/>
            <WrapPanel>
              <StackPanel Margin="0,0,12,4">
                <TextBlock Text="Dokument" Style="{StaticResource Label}"/>
                <ComboBox x:Name="CmbDoc" Width="300" DisplayMemberPath="Name"/>
              </StackPanel>
              <StackPanel Margin="0,0,12,4">
                <TextBlock Text="Dokument-Passwort (optional)" Style="{StaticResource Label}"/>
                <PasswordBox x:Name="PwdDoc" Width="190" ToolTip="Nur nötig, wenn das Dokument verschlüsselt ist"/>
              </StackPanel>
              <StackPanel Orientation="Horizontal" VerticalAlignment="Bottom" Margin="0,0,0,4">
                <Button x:Name="BtnOpen" Style="{StaticResource Primary}" Margin="0,0,8,0">
                  <StackPanel Orientation="Horizontal">
                    <TextBlock Text="&#xE8A5;" Style="{StaticResource Icon}" Margin="0,0,8,0"/>
                    <TextBlock Text="Öffnen"/>
                  </StackPanel>
                </Button>
                <Button x:Name="BtnLocal" Margin="0,0,8,0" ToolTip="Lokale .rtsz-Datei öffnen">
                  <StackPanel Orientation="Horizontal">
                    <TextBlock Text="&#xE8E5;" Style="{StaticResource Icon}" Margin="0,0,8,0"/>
                    <TextBlock Text="Lokale Datei…"/>
                  </StackPanel>
                </Button>
                <Button x:Name="BtnCancel" Style="{StaticResource Danger}" Visibility="Collapsed">
                  <StackPanel Orientation="Horizontal">
                    <TextBlock Text="&#xE711;" Style="{StaticResource Icon}" Margin="0,0,8,0"/>
                    <TextBlock Text="Abbrechen"/>
                  </StackPanel>
                </Button>
              </StackPanel>
            </WrapPanel>
          </StackPanel>
        </StackPanel>
      </Border>

      <!-- Favoriten -->
      <Border DockPanel.Dock="Top" x:Name="CardFavs" Style="{StaticResource Card}" Margin="0,0,0,12" Padding="10,6">
        <Grid>
          <Grid.ColumnDefinitions>
            <ColumnDefinition Width="Auto"/>
            <ColumnDefinition Width="*"/>
            <ColumnDefinition Width="Auto"/>
          </Grid.ColumnDefinitions>
          <StackPanel Orientation="Horizontal" VerticalAlignment="Center" Margin="2,0,10,0">
            <TextBlock Text="&#xE735;" Style="{StaticResource Icon}" Foreground="#F59E0B" Margin="0,0,8,0"/>
            <TextBlock Text="Favoriten" FontWeight="SemiBold"/>
          </StackPanel>
          <Grid Grid.Column="1" VerticalAlignment="Center">
            <WrapPanel x:Name="PnlFavs"/>
            <TextBlock x:Name="TxtFavHint" Foreground="{DynamicResource Muted}" VerticalAlignment="Center" FontSize="12"
                       Text="Noch keine Favoriten – Dokument öffnen und mit ☆ merken. Wechsel danach ohne erneutes Laden (Strg+1 … 9)."/>
          </Grid>
          <StackPanel Grid.Column="2" Orientation="Horizontal" VerticalAlignment="Center">
            <Button x:Name="BtnFavToggle" Style="{StaticResource Ghost}" IsEnabled="False">
              <StackPanel Orientation="Horizontal">
                <TextBlock x:Name="TxtFavGlyph" Text="&#xE734;" Style="{StaticResource Icon}" Foreground="#F59E0B" Margin="0,0,6,0"/>
                <TextBlock x:Name="TxtFavToggle" Text="Als Favorit"/>
              </StackPanel>
            </Button>
            <Button x:Name="BtnRefreshDoc" Style="{StaticResource Ghost}" IsEnabled="False" ToolTip="Aktuelles Dokument neu vom Royal Server laden">
              <StackPanel Orientation="Horizontal">
                <TextBlock Text="&#xE72C;" Style="{StaticResource Icon}" Margin="0,0,6,0"/>
                <TextBlock Text="Aktualisieren"/>
              </StackPanel>
            </Button>
          </StackPanel>
        </Grid>
      </Border>

      <!-- Suche -->
      <Border DockPanel.Dock="Top" Style="{StaticResource Card}" Margin="0,0,0,12" Padding="10">
        <Grid>
          <Grid.ColumnDefinitions>
            <ColumnDefinition Width="*"/>
            <ColumnDefinition Width="Auto"/>
          </Grid.ColumnDefinitions>
          <Border BorderBrush="{DynamicResource Line}" BorderThickness="1" CornerRadius="8" Background="{DynamicResource SearchBg}">
            <Grid>
              <Grid.ColumnDefinitions>
                <ColumnDefinition Width="Auto"/>
                <ColumnDefinition Width="*"/>
              </Grid.ColumnDefinitions>
              <TextBlock Text="&#xE721;" Style="{StaticResource Icon}" FontSize="16" Foreground="{DynamicResource Muted}" Margin="12,0,4,0"/>
              <TextBox Grid.Column="1" x:Name="TxtSearch" FontSize="15" BorderThickness="0" Background="Transparent" Padding="6,9"/>
              <TextBlock Grid.Column="1" x:Name="TxtPlaceholder" IsHitTestVisible="False" FontSize="15" Margin="13,0,0,0"
                         VerticalAlignment="Center" Foreground="{DynamicResource Placeholder}"
                         Text="Credentials durchsuchen …  (mehrere Begriffe = UND)"/>
            </Grid>
          </Border>
          <StackPanel Grid.Column="1" Orientation="Horizontal" Margin="12,0,4,0" VerticalAlignment="Center">
            <ComboBox x:Name="CmbScope" Width="150" Margin="0,0,14,0" SelectedIndex="0">
              <ComboBoxItem Content="Alle Felder"/>
              <ComboBoxItem Content="Name"/>
              <ComboBoxItem Content="Benutzername"/>
              <ComboBoxItem Content="Pfad"/>
              <ComboBoxItem Content="Beschreibung"/>
              <ComboBoxItem Content="Verwendung"/>
            </ComboBox>
            <ComboBox x:Name="CmbConnType" Width="120" Margin="0,0,14,0" SelectedIndex="0" ToolTip="Verbindungstyp filtern">
              <ComboBoxItem Content="Alle Typen" Tag=""/>
              <ComboBoxItem Content="RDP" Tag="RDP"/>
              <ComboBoxItem Content="SSH" Tag="SSH"/>
              <ComboBoxItem Content="Web" Tag="Web"/>
              <ComboBoxItem Content="Andere" Tag="Andere"/>
            </ComboBox>
            <CheckBox x:Name="ChkRegex" Content="Regex"/>
            <CheckBox x:Name="ChkInline" Content="Inline-Credentials" ToolTip="Direkt an Verbindungen hinterlegte Zugangsdaten einbeziehen"/>
            <CheckBox x:Name="ChkUnused" Content="Nur unbenutzte" Margin="0"/>
            <CheckBox x:Name="ChkAllDocs" Content="Alle Kunden durchsuchen" Margin="0,0,14,0" Visibility="Collapsed"
                      ToolTip="Verbindungen und Credentials aller geladenen Favoriten-Dokumente gemeinsam durchsuchen"/>
            <CheckBox x:Name="ChkFavOnly" Content="&#x2605; Nur Favoriten" Margin="0" ToolTip="Nur als Favorit markierte Verbindungen anzeigen"/>
          </StackPanel>
        </Grid>
      </Border>

      <!-- Hauptbereich -->
      <DockPanel>
      <Border DockPanel.Dock="Left" x:Name="CardDocs" Style="{StaticResource Card}" Padding="8,12,8,8" Width="220" Margin="0,0,12,0" Visibility="Collapsed">
        <DockPanel>
          <StackPanel DockPanel.Dock="Top" Orientation="Horizontal" Margin="6,0,0,8">
            <TextBlock Text="&#xE716;" Style="{StaticResource Icon}" Foreground="{DynamicResource Accent}" Margin="0,0,8,0"/>
            <TextBlock Text="Kunden" Style="{StaticResource SectionTitle}" Margin="0"/>
          </StackPanel>
          <TextBlock DockPanel.Dock="Bottom" x:Name="TxtDocsInfo" Foreground="{DynamicResource Muted}" FontSize="11.5" TextWrapping="Wrap" Margin="6,8,0,0"/>
          <StackPanel DockPanel.Dock="Bottom" Margin="0,8,0,0">
            <Border Height="1" Background="{DynamicResource Line}" Margin="2,0,2,8"/>
            <Button x:Name="BtnSideFav" Style="{StaticResource Ghost}" HorizontalContentAlignment="Left" HorizontalAlignment="Stretch" IsEnabled="False"
                    ToolTip="Aktuell geöffnetes Dokument als Favorit merken bzw. entfernen">
              <StackPanel Orientation="Horizontal">
                <TextBlock x:Name="TxtSideFavGlyph" Text="&#xE734;" Style="{StaticResource Icon}" Foreground="#F59E0B" Margin="0,0,8,0"/>
                <TextBlock x:Name="TxtSideFav" Text="Als Favorit"/>
              </StackPanel>
            </Button>
            <Button x:Name="BtnSideRefresh" Style="{StaticResource Ghost}" HorizontalContentAlignment="Left" HorizontalAlignment="Stretch" IsEnabled="False"
                    ToolTip="Aktuellen Kunden neu vom Royal Server laden">
              <StackPanel Orientation="Horizontal">
                <TextBlock Text="&#xE72C;" Style="{StaticResource Icon}" Margin="0,0,8,0"/>
                <TextBlock Text="Aktualisieren"/>
              </StackPanel>
            </Button>
          </StackPanel>
          <ScrollViewer VerticalScrollBarVisibility="Auto">
            <StackPanel x:Name="PnlDocs"/>
          </ScrollViewer>
        </DockPanel>
      </Border>
      <Grid>
        <Grid.ColumnDefinitions>
          <ColumnDefinition Width="330" MinWidth="180"/>
          <ColumnDefinition Width="12"/>
          <ColumnDefinition Width="*"/>
        </Grid.ColumnDefinitions>

        <Border Style="{StaticResource Card}" Padding="8,12,8,8">
          <DockPanel>
            <Grid DockPanel.Dock="Top" Margin="6,0,0,6">
              <Grid.ColumnDefinitions>
                <ColumnDefinition Width="*"/>
                <ColumnDefinition Width="Auto"/>
              </Grid.ColumnDefinitions>
              <StackPanel Orientation="Horizontal" VerticalAlignment="Center">
                <TextBlock x:Name="TxtTreeGlyph" Text="&#xE8B7;" Style="{StaticResource Icon}" Foreground="{DynamicResource Accent}" Margin="0,0,8,0"/>
                <TextBlock x:Name="TxtTreeTitle" Text="Ordner" Style="{StaticResource SectionTitle}" Margin="0"/>
              </StackPanel>
              <StackPanel Grid.Column="1" x:Name="PnlViewSwitch" Orientation="Horizontal">
                <Button x:Name="BtnViewRoyal" Style="{StaticResource TabOn}" Padding="8,3" FontSize="11.5" Content="Royal TS"
                        ToolTip="Ordnerstruktur wie in Royal TS"/>
                <Button x:Name="BtnViewCustom" Style="{StaticResource TabOff}" Padding="8,3" FontSize="11.5" Content="Eigene" Margin="2,0,0,0"
                        ToolTip="Eigene Gruppen und Reihenfolge (Drag &amp; Drop, Rechtsklick für Optionen)"/>
              </StackPanel>
            </Grid>
            <Button DockPanel.Dock="Bottom" x:Name="BtnNewGroup" Style="{StaticResource Ghost}" HorizontalAlignment="Left" Margin="2,6,0,0" Visibility="Collapsed">
              <StackPanel Orientation="Horizontal">
                <TextBlock Text="&#xE710;" Style="{StaticResource Icon}" Margin="0,0,6,0"/>
                <TextBlock Text="Neue Gruppe"/>
              </StackPanel>
            </Button>
            <TreeView x:Name="TreeFolders" AllowDrop="True"/>
          </DockPanel>
        </Border>

        <GridSplitter Grid.Column="1" HorizontalAlignment="Stretch" Background="Transparent" Cursor="SizeWE"/>

        <Grid Grid.Column="2">
          <Grid.RowDefinitions>
            <RowDefinition Height="*" MinHeight="150"/>
            <RowDefinition Height="12"/>
            <RowDefinition Height="310" MinHeight="160"/>
          </Grid.RowDefinitions>

          <Border Style="{StaticResource Card}" Padding="4,8,4,4">
            <DockPanel>
              <Grid DockPanel.Dock="Top" Margin="6,0,10,6">
                <Grid.ColumnDefinitions>
                  <ColumnDefinition Width="Auto"/>
                  <ColumnDefinition Width="*"/>
                </Grid.ColumnDefinitions>
                <StackPanel Orientation="Horizontal">
                  <Button x:Name="BtnTabConn" Style="{StaticResource TabOn}" Margin="0,0,4,0">
                    <StackPanel Orientation="Horizontal">
                      <TextBlock Text="&#xE7F4;" Style="{StaticResource Icon}" Margin="0,0,8,0"/>
                      <TextBlock x:Name="TxtTabConn" Text="Verbindungen"/>
                    </StackPanel>
                  </Button>
                  <Button x:Name="BtnTabCred" Style="{StaticResource TabOff}">
                    <StackPanel Orientation="Horizontal">
                      <TextBlock Text="&#xE8D7;" Style="{StaticResource Icon}" Margin="0,0,8,0"/>
                      <TextBlock x:Name="TxtTabCred" Text="Credentials"/>
                    </StackPanel>
                  </Button>
                </StackPanel>
                <StackPanel Grid.Column="1" Orientation="Horizontal" HorizontalAlignment="Right" VerticalAlignment="Center">
                  <TextBlock x:Name="TxtResultHeader" VerticalAlignment="Center" Margin="0,0,10,0"
                             Foreground="{DynamicResource Muted}" FontSize="12" TextTrimming="CharacterEllipsis"/>
                  <StackPanel x:Name="PnlLayoutSwitch" Orientation="Horizontal">
                    <Button x:Name="BtnLayoutList" Style="{StaticResource TabOn}" Padding="7,4" ToolTip="Listenansicht">
                      <TextBlock Text="&#xE8FD;" Style="{StaticResource Icon}" FontSize="13"/>
                    </Button>
                    <Button x:Name="BtnLayoutTiles" Style="{StaticResource TabOff}" Padding="7,4" Margin="2,0,0,0" ToolTip="Kachelansicht">
                      <TextBlock Text="&#xE80A;" Style="{StaticResource Icon}" FontSize="13"/>
                    </Button>
                  </StackPanel>
                </StackPanel>
              </Grid>
              <Border DockPanel.Dock="Top" x:Name="BarCrumbs" Visibility="Collapsed" Margin="6,0,10,4" Padding="4,3"
                      CornerRadius="8" Background="{DynamicResource FieldBg}">
                <WrapPanel x:Name="PnlCrumbs" VerticalAlignment="Center"/>
              </Border>
              <Grid>
              <TextBlock x:Name="TxtListEmpty" Visibility="Collapsed" Panel.ZIndex="1" TextWrapping="Wrap" TextAlignment="Center"
                         HorizontalAlignment="Center" VerticalAlignment="Center" MaxWidth="520" Foreground="{DynamicResource Muted}"/>
              <DataGrid x:Name="GridConn" SelectionMode="Extended">
                <DataGrid.Columns>
                  <DataGridTemplateColumn Header="" Width="34" CanUserSort="False">
                    <DataGridTemplateColumn.CellTemplate>
                      <DataTemplate>
                        <Grid>
                          <TextBlock Text="{Binding IconGlyph}" FontFamily="{StaticResource IconFont}" FontSize="15"
                                     Foreground="{Binding IconColor}" VerticalAlignment="Center" Visibility="{Binding GlyphVis}"/>
                          <Image Source="{Binding IconImage}" Width="16" Height="16" Visibility="{Binding ImageVis}"/>
                        </Grid>
                      </DataTemplate>
                    </DataGridTemplateColumn.CellTemplate>
                  </DataGridTemplateColumn>
                  <DataGridTemplateColumn Header="&#x2605;" Width="30" CanUserSort="False">
                    <DataGridTemplateColumn.CellTemplate>
                      <DataTemplate>
                        <TextBlock Text="{Binding StarGlyph}" FontFamily="{StaticResource IconFont}" FontSize="13" Foreground="#F59E0B" VerticalAlignment="Center"/>
                      </DataTemplate>
                    </DataGridTemplateColumn.CellTemplate>
                  </DataGridTemplateColumn>
                  <DataGridTextColumn Header="Typ" Binding="{Binding Proto}" Width="60"/>
                  <DataGridTextColumn Header="Kunde" Binding="{Binding DocName}" Width="1.3*" Visibility="Collapsed"/>
                  <DataGridTextColumn Header="Name" Binding="{Binding Name}" Width="2*"/>
                  <DataGridTextColumn Header="Host" Binding="{Binding Host}" Width="2*"/>
                  <DataGridTextColumn Header="Benutzer" Binding="{Binding Username}" Width="1.5*"/>
                  <DataGridTextColumn Header="Pfad" Binding="{Binding Path}" Width="2*"/>
                  <DataGridTextColumn Header="Beschreibung" Binding="{Binding Description}" Width="2*"/>
                </DataGrid.Columns>
              </DataGrid>
              <ListBox x:Name="LstTiles" Visibility="Collapsed" SelectionMode="Extended" Background="Transparent" BorderThickness="0"
                       Foreground="{DynamicResource Text}"
                       ScrollViewer.HorizontalScrollBarVisibility="Disabled" ScrollViewer.CanContentScroll="False" Padding="2">
                <ListBox.ItemsPanel>
                  <ItemsPanelTemplate>
                    <StackPanel/>
                  </ItemsPanelTemplate>
                </ListBox.ItemsPanel>
                <ListBox.GroupStyle>
                  <GroupStyle>
                    <GroupStyle.HeaderTemplate>
                      <DataTemplate>
                        <StackPanel Orientation="Horizontal" Margin="6,14,0,4">
                          <TextBlock Text="{Binding Name}" FontWeight="SemiBold" FontSize="13.5" Foreground="{DynamicResource Text}"/>
                          <Border CornerRadius="9" Padding="7,1" Margin="8,0,0,0" VerticalAlignment="Center" Background="{DynamicResource Badge}">
                            <TextBlock Text="{Binding ItemCount}" FontSize="11" Foreground="{DynamicResource Muted}"/>
                          </Border>
                        </StackPanel>
                      </DataTemplate>
                    </GroupStyle.HeaderTemplate>
                    <GroupStyle.Panel>
                      <ItemsPanelTemplate>
                        <UniformGrid Columns="{DynamicResource TileCols}" VerticalAlignment="Top"/>
                      </ItemsPanelTemplate>
                    </GroupStyle.Panel>
                  </GroupStyle>
                </ListBox.GroupStyle>
                <ListBox.ItemContainerStyle>
                  <Style TargetType="ListBoxItem">
                    <Setter Property="Margin" Value="5"/>
                    <Setter Property="HorizontalContentAlignment" Value="Stretch"/>
                    <Setter Property="Foreground" Value="{DynamicResource Text}"/>
                    <Setter Property="Cursor" Value="Hand"/>
                    <Setter Property="Template">
                      <Setter.Value>
                        <ControlTemplate TargetType="ListBoxItem">
                          <Border x:Name="Bd" MinWidth="150" Height="132" CornerRadius="10" BorderThickness="1"
                                  Background="{DynamicResource CardBg}" BorderBrush="{DynamicResource Line}" Padding="12,10">
                            <ContentPresenter/>
                          </Border>
                          <ControlTemplate.Triggers>
                            <Trigger Property="IsMouseOver" Value="True">
                              <Setter TargetName="Bd" Property="Background" Value="{DynamicResource Hover}"/>
                            </Trigger>
                            <Trigger Property="IsSelected" Value="True">
                              <Setter TargetName="Bd" Property="Background" Value="{DynamicResource AccentLight}"/>
                              <Setter TargetName="Bd" Property="BorderBrush" Value="{DynamicResource Accent}"/>
                            </Trigger>
                          </ControlTemplate.Triggers>
                        </ControlTemplate>
                      </Setter.Value>
                    </Setter>
                  </Style>
                </ListBox.ItemContainerStyle>
                <ListBox.ItemTemplate>
                  <DataTemplate>
                    <Grid ToolTip="{Binding Name}">
                      <Grid.RowDefinitions>
                        <RowDefinition Height="Auto"/>
                        <RowDefinition Height="Auto"/>
                        <RowDefinition Height="Auto"/>
                        <RowDefinition Height="*"/>
                      </Grid.RowDefinitions>
                      <Grid>
                        <Border Width="44" Height="44" CornerRadius="10" HorizontalAlignment="Left" Background="{Binding IconBg}">
                          <Grid>
                            <TextBlock Text="{Binding IconGlyph}" FontFamily="{StaticResource IconFont}" FontSize="22" Foreground="{Binding IconColor}"
                                       HorizontalAlignment="Center" VerticalAlignment="Center" Visibility="{Binding GlyphVis}"/>
                            <Image Source="{Binding IconImage}" Width="28" Height="28" Visibility="{Binding ImageVis}"/>
                          </Grid>
                        </Border>
                        <StackPanel Orientation="Horizontal" HorizontalAlignment="Right" VerticalAlignment="Top">
                          <Border CornerRadius="8" Padding="6,1" Background="{DynamicResource Badge}" VerticalAlignment="Center">
                            <TextBlock Text="{Binding Proto}" FontSize="10.5" Foreground="{DynamicResource Muted}"/>
                          </Border>
                          <Button Tag="star" Style="{StaticResource Ghost}" Padding="4,2" Margin="2,0,0,0" ToolTip="Favorit an/aus" Opacity="{Binding StarOpacity}" Visibility="{Binding StarVis}">
                            <TextBlock Text="{Binding StarGlyph}" FontFamily="{StaticResource IconFont}" FontSize="14" Foreground="#F59E0B"/>
                          </Button>
                        </StackPanel>
                      </Grid>
                      <TextBlock Grid.Row="1" Text="{Binding Name}" FontWeight="SemiBold" Margin="0,8,0,0" TextTrimming="CharacterEllipsis"
                                 Foreground="{DynamicResource Text}"/>
                      <TextBlock Grid.Row="2" Text="{Binding Host}" FontSize="11.5" Foreground="{DynamicResource Muted}" TextTrimming="CharacterEllipsis"/>
                      <TextBlock Grid.Row="3" Text="{Binding Username}" FontSize="11.5" Foreground="{DynamicResource Placeholder}"
                                 TextTrimming="CharacterEllipsis" VerticalAlignment="Bottom"/>
                    </Grid>
                  </DataTemplate>
                </ListBox.ItemTemplate>
              </ListBox>
              <DataGrid x:Name="GridCred" Visibility="Collapsed">
                <DataGrid.Columns>
                  <DataGridTextColumn Header="Kunde" Binding="{Binding DocName}" Width="1.3*" Visibility="Collapsed"/>
                  <DataGridTextColumn Header="Name" Binding="{Binding Name}" Width="2*"/>
                  <DataGridTextColumn Header="Benutzername" Binding="{Binding Username}" Width="2*"/>
                  <DataGridTextColumn Header="Pfad" Binding="{Binding Path}" Width="2*"/>
                  <DataGridTextColumn Header="Verwendet" Binding="{Binding UsageCount}" Width="85"/>
                  <DataGridTextColumn Header="PW" Binding="{Binding HasPassword}" Width="50"/>
                  <DataGridTextColumn Header="Typ" Binding="{Binding Kind}" Width="90"/>
                  <DataGridTextColumn Header="Beschreibung" Binding="{Binding Description}" Width="2*"/>
                </DataGrid.Columns>
              </DataGrid>
              </Grid>
            </DockPanel>
          </Border>

          <GridSplitter Grid.Row="1" HorizontalAlignment="Stretch" Background="Transparent" Cursor="SizeNS"/>

          <!-- Verbindungsdetails -->
          <Border Grid.Row="2" x:Name="BottomConn" Style="{StaticResource Card}">
            <Grid>
              <TextBlock x:Name="TxtConnEmpty" Text="Verbindung auswählen – Doppelklick startet sie."
                         Foreground="{DynamicResource Muted}" VerticalAlignment="Center" HorizontalAlignment="Center"/>
              <Grid x:Name="PnlConnDetail" Visibility="Collapsed">
                <Grid.ColumnDefinitions>
                  <ColumnDefinition Width="*"/>
                  <ColumnDefinition Width="20"/>
                  <ColumnDefinition Width="250"/>
                </Grid.ColumnDefinitions>
                <StackPanel>
                  <StackPanel Orientation="Horizontal" Margin="0,0,0,2">
                    <TextBlock x:Name="TxtConnGlyph" Text="&#xE7F4;" Style="{StaticResource Icon}" FontSize="18" Foreground="{DynamicResource Accent}" Margin="0,0,10,0"/>
                    <TextBlock x:Name="TxtConnName" FontSize="17" FontWeight="SemiBold" TextTrimming="CharacterEllipsis" MaxWidth="520"/>
                    <Border CornerRadius="9" Padding="8,1" Margin="10,0,0,0" VerticalAlignment="Center" Background="{DynamicResource Badge}">
                      <TextBlock x:Name="TxtConnProto" FontSize="11" Foreground="{DynamicResource Muted}"/>
                    </Border>
                  </StackPanel>
                  <TextBlock x:Name="TxtConnPath" Foreground="{DynamicResource Muted}" FontSize="12" TextTrimming="CharacterEllipsis" Margin="0,0,0,14"/>
                  <Grid>
                    <Grid.ColumnDefinitions>
                      <ColumnDefinition Width="110"/>
                      <ColumnDefinition Width="*"/>
                    </Grid.ColumnDefinitions>
                    <Grid.RowDefinitions>
                      <RowDefinition Height="Auto"/>
                      <RowDefinition Height="Auto"/>
                      <RowDefinition Height="Auto"/>
                      <RowDefinition Height="Auto"/>
                    </Grid.RowDefinitions>
                    <TextBlock Text="Host" Style="{StaticResource Label}" VerticalAlignment="Center"/>
                    <TextBlock Grid.Column="1" x:Name="TxtConnHost" FontFamily="Consolas" Margin="0,0,0,8" TextTrimming="CharacterEllipsis"/>
                    <TextBlock Grid.Row="1" Text="Port" Style="{StaticResource Label}" VerticalAlignment="Center"/>
                    <TextBlock Grid.Row="1" Grid.Column="1" x:Name="TxtConnPort" FontFamily="Consolas" Margin="0,0,0,8"/>
                    <TextBlock Grid.Row="2" Text="Anmeldung" Style="{StaticResource Label}" VerticalAlignment="Center"/>
                    <TextBlock Grid.Row="2" Grid.Column="1" x:Name="TxtConnCred" Margin="0,0,0,8" TextTrimming="CharacterEllipsis"/>
                    <TextBlock Grid.Row="3" Text="Beschreibung" Style="{StaticResource Label}" VerticalAlignment="Top"/>
                    <TextBlock Grid.Row="3" Grid.Column="1" x:Name="TxtConnDesc" Foreground="{DynamicResource Muted}" TextWrapping="Wrap" MaxHeight="40" TextTrimming="CharacterEllipsis"/>
                  </Grid>
                </StackPanel>
                <StackPanel Grid.Column="2">
                  <TextBlock Text="Anmelden als" Style="{StaticResource Label}"/>
                  <Grid Margin="0,0,0,8">
                    <Grid.ColumnDefinitions>
                      <ColumnDefinition Width="*"/>
                      <ColumnDefinition Width="Auto"/>
                    </Grid.ColumnDefinitions>
                    <ComboBox x:Name="CmbLoginAs"/>
                    <Button Grid.Column="1" x:Name="BtnMainAdmin" Style="{StaticResource Ghost}" Margin="4,0,0,0"
                            ToolTip="Hauptadmin für dieses Dokument festlegen">
                      <TextBlock Text="&#xE7EF;" Style="{StaticResource Icon}"/>
                    </Button>
                  </Grid>
                  <Button x:Name="BtnConnect" Style="{StaticResource Primary}" Padding="14,10" Margin="0,0,0,10">
                    <StackPanel Orientation="Horizontal">
                      <TextBlock Text="&#xE768;" Style="{StaticResource Icon}" Margin="0,0,10,0"/>
                      <TextBlock x:Name="TxtConnectLabel" Text="Verbinden" FontSize="14"/>
                    </StackPanel>
                  </Button>
                  <StackPanel x:Name="PnlRdpOpts" Margin="2,0,0,10">
                    <CheckBox x:Name="ChkRdpFull" Content="Vollbild" Margin="0,0,0,6"/>
                    <CheckBox x:Name="ChkRdpMulti" Content="Alle Monitore verwenden" Margin="0,0,0,6"/>
                    <CheckBox x:Name="ChkRdpAdmin" Content="Admin-Sitzung (/admin)" Margin="0"/>
                  </StackPanel>
                  <UniformGrid Columns="3">
                    <Button x:Name="BtnCopyHost" Padding="6,6" Margin="0,0,4,0" ToolTip="Host kopieren">
                      <StackPanel Orientation="Horizontal">
                        <TextBlock Text="&#xE8C8;" Style="{StaticResource Icon}" FontSize="12" Margin="0,0,5,0"/>
                        <TextBlock Text="Host" FontSize="12"/>
                      </StackPanel>
                    </Button>
                    <Button x:Name="BtnConnCopyUser" Padding="6,6" Margin="2,0,2,0">
                      <StackPanel Orientation="Horizontal">
                        <TextBlock Text="&#xE8C8;" Style="{StaticResource Icon}" FontSize="12" Margin="0,0,5,0"/>
                        <TextBlock Text="Benutzer" FontSize="12"/>
                      </StackPanel>
                    </Button>
                    <Button x:Name="BtnConnCopyPw" Padding="6,6" Margin="4,0,0,0">
                      <StackPanel Orientation="Horizontal">
                        <TextBlock Text="&#xE8C8;" Style="{StaticResource Icon}" FontSize="12" Margin="0,0,5,0"/>
                        <TextBlock Text="Passwort" FontSize="12"/>
                      </StackPanel>
                    </Button>
                  </UniformGrid>
                </StackPanel>
              </Grid>
            </Grid>
          </Border>

          <Grid Grid.Row="2" x:Name="BottomCred" Visibility="Collapsed">
            <Grid.ColumnDefinitions>
              <ColumnDefinition Width="360"/>
              <ColumnDefinition Width="12"/>
              <ColumnDefinition Width="*"/>
            </Grid.ColumnDefinitions>

            <!-- Details -->
            <Border Style="{StaticResource Card}">
              <Grid>
                <TextBlock x:Name="TxtDetailEmpty" Text="Credential auswählen, um Details zu sehen."
                           Foreground="{DynamicResource Muted}" VerticalAlignment="Center" HorizontalAlignment="Center"/>
                <StackPanel x:Name="PnlDetail" Visibility="Collapsed">
                  <StackPanel Orientation="Horizontal" Margin="0,0,0,2">
                    <TextBlock Text="&#xE8D7;" Style="{StaticResource Icon}" Foreground="{DynamicResource KeyIcon}" FontSize="16" Margin="0,0,8,0"/>
                    <TextBlock x:Name="TxtDetailName" FontSize="16" FontWeight="SemiBold" TextTrimming="CharacterEllipsis" MaxWidth="290"/>
                  </StackPanel>
                  <TextBlock x:Name="TxtDetailPath" Foreground="{DynamicResource Muted}" FontSize="12" TextTrimming="CharacterEllipsis" Margin="0,0,0,12"/>

                  <TextBlock Text="Benutzername" Style="{StaticResource Label}"/>
                  <Grid Margin="0,0,0,10">
                    <Grid.ColumnDefinitions>
                      <ColumnDefinition Width="*"/>
                      <ColumnDefinition Width="Auto"/>
                    </Grid.ColumnDefinitions>
                    <Border Background="{DynamicResource FieldBg}" CornerRadius="6" Padding="10,7" Margin="0,0,8,0">
                      <TextBlock x:Name="TxtDetailUser" FontFamily="Consolas" TextTrimming="CharacterEllipsis"/>
                    </Border>
                    <Button Grid.Column="1" x:Name="BtnCopyUser" Padding="10,6">
                      <StackPanel Orientation="Horizontal">
                        <TextBlock Text="&#xE8C8;" Style="{StaticResource Icon}" Margin="0,0,6,0"/>
                        <TextBlock Text="Kopieren"/>
                      </StackPanel>
                    </Button>
                  </Grid>

                  <TextBlock Text="Passwort" Style="{StaticResource Label}"/>
                  <Grid Margin="0,0,0,10">
                    <Grid.ColumnDefinitions>
                      <ColumnDefinition Width="*"/>
                      <ColumnDefinition Width="Auto"/>
                    </Grid.ColumnDefinitions>
                    <Border Background="{DynamicResource FieldBg}" CornerRadius="6" Padding="10,7" Margin="0,0,8,0">
                      <TextBlock x:Name="TxtDetailPw" Text="••••••••••" FontFamily="Consolas"/>
                    </Border>
                    <Button Grid.Column="1" x:Name="BtnCopyPw" Style="{StaticResource Primary}" Padding="10,6">
                      <StackPanel Orientation="Horizontal">
                        <TextBlock Text="&#xE8C8;" Style="{StaticResource Icon}" Margin="0,0,6,0"/>
                        <TextBlock Text="Kopieren"/>
                      </StackPanel>
                    </Button>
                  </Grid>
                  <StackPanel x:Name="PnlDetailLink" Visibility="Collapsed">
                    <TextBlock Text="Link" Style="{StaticResource Label}"/>
                    <Grid Margin="0,0,0,10">
                      <Grid.ColumnDefinitions>
                        <ColumnDefinition Width="*"/>
                        <ColumnDefinition Width="Auto"/>
                      </Grid.ColumnDefinitions>
                      <Border Background="{DynamicResource FieldBg}" CornerRadius="6" Padding="10,7" Margin="0,0,8,0">
                        <TextBlock x:Name="TxtDetailLink" FontFamily="Consolas" TextTrimming="CharacterEllipsis"/>
                      </Border>
                      <Button Grid.Column="1" x:Name="BtnOpenLink" Padding="10,6">
                        <StackPanel Orientation="Horizontal">
                          <TextBlock Text="&#xE8A7;" Style="{StaticResource Icon}" Margin="0,0,6,0"/>
                          <TextBlock Text="Öffnen"/>
                        </StackPanel>
                      </Button>
                    </Grid>
                  </StackPanel>
                  <TextBlock x:Name="TxtDetailDesc" TextWrapping="Wrap" Foreground="{DynamicResource Muted}" MaxHeight="40" TextTrimming="CharacterEllipsis"/>
                </StackPanel>
              </Grid>
            </Border>

            <!-- Verwendung -->
            <Border Grid.Column="2" Style="{StaticResource Card}" Padding="4,10,4,4">
              <DockPanel>
                <TextBlock DockPanel.Dock="Top" x:Name="TxtUsageHeader" Text="Verwendet in" Style="{StaticResource SectionTitle}" Margin="10,0,0,6"/>
                <DataGrid x:Name="GridUsage">
                  <DataGrid.Columns>
                    <DataGridTextColumn Header="Name" Binding="{Binding Name}" Width="2*"/>
                    <DataGridTextColumn Header="Typ" Binding="{Binding Typ}" Width="90"/>
                    <DataGridTextColumn Header="Host / URI" Binding="{Binding Host}" Width="2*"/>
                    <DataGridTextColumn Header="Pfad" Binding="{Binding Pfad}" Width="2*"/>
                    <DataGridTextColumn Header="Zuordnung" Binding="{Binding Via}" Width="1.5*"/>
                  </DataGrid.Columns>
                </DataGrid>
              </DockPanel>
            </Border>
          </Grid>
        </Grid>
      </Grid>
      </DockPanel>
    </DockPanel>

    <!-- Toast -->
    <Border x:Name="BrdToast" HorizontalAlignment="Center" VerticalAlignment="Bottom" Margin="0,0,0,48"
            Background="{DynamicResource ToastBg}" CornerRadius="8" Padding="16,10" Visibility="Collapsed" IsHitTestVisible="False">
      <StackPanel Orientation="Horizontal">
        <TextBlock Text="&#xE73E;" Style="{StaticResource Icon}" Foreground="#4ADE80" Margin="0,0,10,0"/>
        <TextBlock x:Name="TxtToast" Foreground="{DynamicResource ToastText}"/>
      </StackPanel>
    </Border>
  </Grid>
</Window>
'@

try {
    $window = [Windows.Markup.XamlReader]::Load((New-Object System.Xml.XmlNodeReader $xaml))
} catch {
    $msg = $_.Exception.Message
    $ex = $_.Exception; while ($ex.InnerException) { $ex = $ex.InnerException; $msg += "`n" + $ex.Message }
    try { Add-Content -Path (Join-Path $env:TEMP 'RoyalLauncher.log') -Value "XAML-Fehler: $msg" } catch { }
    [System.Windows.MessageBox]::Show("Die Oberfläche konnte nicht geladen werden:`n`n$msg", 'RoyalLauncher – Startfehler', 'OK', 'Error') | Out-Null
    return
}
$ui = @{}
$xaml.SelectNodes('//*[@*[local-name()="Name"]]') | ForEach-Object {
    $n = $_.Attributes | Where-Object { $_.LocalName -eq 'Name' } | Select-Object -First 1
    if ($n) { $ui[$n.Value] = $window.FindName($n.Value) }
}

$ui.TxtServer.Text = $settings.RoyalServer
$ui.TxtPort.Text   = [string]$settings.Port
$ui.ChkSsl.IsChecked = [bool]$settings.UseSSL
$ui.TxtUser.Text     = if ($settings.UserName) { $settings.UserName } else { "$env:USERDOMAIN\$env:USERNAME" }

function Set-Status { param([string]$Text) $ui.TxtStatus.Text = $Text }

# Sicherheitsnetz: Fehler in Ereignis-Handlern beenden das Programm nicht mehr, sondern werden angezeigt
$window.Dispatcher.Add_UnhandledException({
    param($s, $e)
    $e.Handled = $true
    $ex = $e.Exception
    $pos = ''
    if ($ex -is [System.Management.Automation.RuntimeException] -and $ex.ErrorRecord) { $pos = $ex.ErrorRecord.InvocationInfo.PositionMessage }
    while ($ex.InnerException) { $ex = $ex.InnerException }
    try { Add-Content -Path $script:LogFile -Value ("{0:HH:mm:ss.fff}  UNBEHANDELT: {1}`n{2}`n{3}" -f (Get-Date), $ex.Message, $pos, $ex.StackTrace) -Encoding UTF8 } catch { }
    try {
        $ui.TxtStatus.Text = "Fehler: $($ex.Message)"
        [System.Windows.MessageBox]::Show("Unerwarteter Fehler:`n`n$($ex.Message)`n`n$pos`n`nDetails im Protokoll: $script:LogFile", 'RoyalLauncher – Fehler', 'OK', 'Error') | Out-Null
    } catch { }
})

# EXE-Icon auch als Fenster-Icon verwenden
if ($script:IsExe) {
    try {
        Add-Type -AssemblyName System.Drawing
        $exePath = [System.Diagnostics.Process]::GetCurrentProcess().MainModule.FileName
        $ico = [System.Drawing.Icon]::ExtractAssociatedIcon($exePath)
        $window.Icon = [System.Windows.Interop.Imaging]::CreateBitmapSourceFromHIcon(
            $ico.Handle, [System.Windows.Int32Rect]::Empty, [System.Windows.Media.Imaging.BitmapSizeOptions]::FromEmptyOptions())
    } catch { }
}

# Kurze Bestätigung unten im Fenster
$script:ToastTimer = New-Object System.Windows.Threading.DispatcherTimer
$script:ToastTimer.Interval = [TimeSpan]::FromSeconds(2.2)
$script:ToastTimer.Add_Tick({ $script:ToastTimer.Stop(); $ui.BrdToast.Visibility = 'Collapsed' })
function Show-Toast {
    param([string]$Text)
    $ui.TxtToast.Text = $Text
    $ui.BrdToast.Visibility = 'Visible'
    $script:ToastTimer.Stop(); $script:ToastTimer.Start()
}

function Set-Connection {
    param([string]$State, [string]$Text)
    $color = switch ($State) { 'ok' { '#22C55E' } 'busy' { '#F59E0B' } 'error' { '#EF4444' } default { '#9CA3AF' } }
    $bg    = switch ($State) { 'ok' { '#3322C55E' } 'busy' { '#33F59E0B' } 'error' { '#33EF4444' } default { '#22808080' } }
    $ui.DotConn.Fill = (New-Object System.Windows.Media.BrushConverter).ConvertFromString($color)
    $ui.PillConn.Background = (New-Object System.Windows.Media.BrushConverter).ConvertFromString($bg)
    $ui.TxtConn.Text = $Text
}

function Update-Detail {
    param($e)
    if (-not $e) {
        $ui.PnlDetail.Visibility = 'Collapsed'; $ui.TxtDetailEmpty.Visibility = 'Visible'
        $ui.GridUsage.ItemsSource = $null
        $ui.TxtUsageHeader.Text = 'Verwendet in'
        return
    }
    $ui.PnlDetail.Visibility = 'Visible'; $ui.TxtDetailEmpty.Visibility = 'Collapsed'
    $ui.TxtDetailName.Text = $e.Name
    $ui.TxtDetailPath.Text = $e.Path
    $ui.TxtDetailUser.Text = if ($e.Username) { $e.Username } else { '–' }
    $ui.TxtDetailPw.Text   = if ($e.HasPassword -eq 'ja') { '••••••••••' } else { 'kein Passwort gespeichert' }
    $ui.BtnCopyPw.IsEnabled = ($e.HasPassword -eq 'ja')
    $ui.BtnCopyUser.IsEnabled = [bool]$e.Username
    $ui.TxtDetailDesc.Text = $e.Description
    $ui.TxtDetailLink.Text = $e.Url
    $ui.TxtDetailLink.ToolTip = if ($e.Url) { $e.Url } else { $null }
    $ui.PnlDetailLink.Visibility = if ($settings.CredLinks -and $e.Url) { 'Visible' } else { 'Collapsed' }
    $ui.GridUsage.ItemsSource = @($e.Usages | Sort-Object Pfad, Name)
    $ui.TxtUsageHeader.Text = "Verwendet in  ·  $($e.UsageCount)"
}

function Invoke-Busy {
    param([scriptblock]$Action)
    $window.Cursor = [System.Windows.Input.Cursors]::Wait
    $window.Dispatcher.Invoke([action] {}, [System.Windows.Threading.DispatcherPriority]::Render)
    try { & $Action }
    catch {
        Set-Status "Fehler: $($_.Exception.Message)"
        [System.Windows.MessageBox]::Show($_.Exception.Message, 'RoyalLauncher – Fehler', 'OK', 'Error') | Out-Null
    }
    finally { $window.Cursor = $null }
}

function Read-ServerFields {
    $settings.RoyalServer = $ui.TxtServer.Text.Trim()
    $settings.Port        = [int]$ui.TxtPort.Text
    $settings.UseSSL      = [bool]$ui.ChkSsl.IsChecked
    if (-not $settings.RoyalServer) { throw 'Bitte Royal-Server-Host angeben.' }
}


# ================================================================ Theme, Größe, Hotkeys, Maus
$script:Palettes = @{
    Light = @{
        Bg = '#F3F5F9'; CardBg = '#FFFFFF'; Text = '#1F2937'; Muted = '#6B7280'; Line = '#E2E6EE'; Hover = '#F1F4F9'
        Accent = '#2563EB'; AccentHover = '#1D4ED8'; AccentLight = '#E8F0FE'; OnAccent = '#FFFFFF'
        InputBg = '#FFFFFF'; FieldBg = '#F8FAFC'; AltRow = '#FAFBFD'; SearchBg = '#FAFBFD'; Badge = '#EEF2F7'
        Placeholder = '#9CA3AF'; ToastBg = '#1F2937'; ToastText = '#FFFFFF'; DangerFg = '#B91C1C'; DangerLine = '#FCA5A5'
        SelText = '#1F2937'; ScrollThumb = '#C7CDD8'; KeyIcon = '#D97706'
    }
    Dark = @{
        Bg = '#111318'; CardBg = '#1A1D24'; Text = '#E5E7EB'; Muted = '#9CA3AF'; Line = '#2C313C'; Hover = '#242936'
        Accent = '#3B82F6'; AccentHover = '#2563EB'; AccentLight = '#1E3A6E'; OnAccent = '#FFFFFF'
        InputBg = '#14171D'; FieldBg = '#22262F'; AltRow = '#1D2028'; SearchBg = '#14171D'; Badge = '#2A2F3A'
        Placeholder = '#6B7280'; ToastBg = '#374151'; ToastText = '#FFFFFF'; DangerFg = '#F87171'; DangerLine = '#7F1D1D'
        SelText = '#F9FAFB'; ScrollThumb = '#3A404D'; KeyIcon = '#F59E0B'
    }
}
$script:EffectiveTheme = 'Light'

function Get-SystemTheme {
    try {
        $v = Get-ItemPropertyValue 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize' -Name AppsUseLightTheme -ErrorAction Stop
        if ($v -eq 0) { return 'Dark' }
    } catch { }
    return 'Light'
}

function New-Brush {
    param([string]$Color)
    $c = [System.Windows.Media.Color][System.Windows.Media.ColorConverter]::ConvertFromString($Color)
    $b = [System.Windows.Media.SolidColorBrush]::new($c)
    $b.Freeze()
    return $b
}

# WICHTIG: Werte, die aus PowerShell-Funktionen kommen, sind in ein PSObject verpackt.
# In ResourceDictionaries muss das echte .NET-Objekt landen, sonst meldet WPF
# "'#FF...' ist kein gültiger Wert für die Eigenschaft 'Foreground'".
function Get-Base { param($Value) if ($Value -is [psobject]) { return $Value.PSObject.BaseObject } return $Value }

function Set-TitleBarTheme {
    # Windows 10 (20H1+) / 11: dunkle Titelleiste
    try {
        if (-not ('Rcf.Dwm' -as [type])) {
            Add-Type -Namespace 'Rcf' -Name 'Dwm' -MemberDefinition '[System.Runtime.InteropServices.DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(System.IntPtr hwnd, int attr, ref int value, int size);'
        }
        $hwnd = (New-Object System.Windows.Interop.WindowInteropHelper($window)).Handle
        if ($hwnd -eq [IntPtr]::Zero) { return }
        $val = if ($script:EffectiveTheme -eq 'Dark') { 1 } else { 0 }
        $dwm = 'Rcf.Dwm' -as [type]
        if ($dwm::DwmSetWindowAttribute($hwnd, 20, [ref]$val, 4) -ne 0) { [void]$dwm::DwmSetWindowAttribute($hwnd, 19, [ref]$val, 4) }
    } catch { }
}

function Set-Theme {
    param([string]$Mode = 'System')
    if ($Mode -notin 'System', 'Light', 'Dark') { $Mode = 'System' }
    $eff = if ($Mode -eq 'System') { Get-SystemTheme } else { $Mode }
    $script:EffectiveTheme = $eff
    $pal = $script:Palettes[$eff]
    foreach ($k in @($pal.Keys)) { $window.Resources[$k] = (New-Brush $pal[$k]).PSObject.BaseObject }
    # Auswahlfarben im Ordnerbaum (auch wenn der Baum nicht fokussiert ist)
    $sel = (New-Brush $pal.AccentLight).PSObject.BaseObject
    $selText = (New-Brush $pal.SelText).PSObject.BaseObject
    $r = $ui.TreeFolders.Resources
    $r[[System.Windows.SystemColors]::HighlightBrushKey] = $sel
    $r[[System.Windows.SystemColors]::InactiveSelectionHighlightBrushKey] = $sel
    $r[[System.Windows.SystemColors]::HighlightTextBrushKey] = $selText
    $r[[System.Windows.SystemColors]::InactiveSelectionHighlightTextBrushKey] = $selText
    # Symbol zeigt, wohin umgeschaltet wird: Sonne im Dunkelmodus, Mond im Hellmodus
    $ui.TxtThemeGlyph.Text = if ($eff -eq 'Dark') { [string][char]0xE706 } else { [string][char]0xE708 }
    $settings.Theme = $Mode
    Set-TitleBarTheme
}

$script:ZoomLevels = @(0.8, 0.9, 1.0, 1.1, 1.25, 1.4, 1.6, 1.8, 2.0)
function Set-Zoom {
    param([double]$Value, [switch]$NoSave)
    if ($Value -le 0) { $Value = 1.0 }
    $Value = $script:ZoomLevels | Sort-Object { [Math]::Abs($_ - $Value) } | Select-Object -First 1
    $ui.RootGrid.LayoutTransform = [System.Windows.Media.ScaleTransform]::new($Value, $Value)
    $ui.TxtZoom.Text = '{0:0} %' -f ($Value * 100)
    $settings.Zoom = $Value
    if (-not $NoSave) { Save-Settings }
}
function Step-Zoom {
    param([int]$Direction)
    $cur = [double]$settings.Zoom
    $idx = [array]::IndexOf($script:ZoomLevels, ($script:ZoomLevels | Sort-Object { [Math]::Abs($_ - $cur) } | Select-Object -First 1))
    $idx = [Math]::Max(0, [Math]::Min($script:ZoomLevels.Count - 1, $idx + $Direction))
    Set-Zoom $script:ZoomLevels[$idx]
}

function Set-ConnExpanded {
    param([bool]$Expanded)
    $ui.PnlConn.Visibility = if ($Expanded) { 'Visible' } else { 'Collapsed' }
    $ui.TxtConnChevron.Text = if ($Expanded) { [string][char]0xE70E } else { [string][char]0xE70D }
}

$script:HotkeyActions = [ordered]@{
    Connect      = 'Verbindung starten'
    ConnectAs    = 'Verbinden als … (Konto wählen)'
    ToggleFav    = 'Verbindung als Favorit an/aus'
    ChangeIcon   = 'Symbol der Verbindung ändern'
    ToggleLayout = 'Liste / Kacheln umschalten'
    CopyHost     = 'Host kopieren'
    SwitchTab    = 'Reiter wechseln (Verbindungen / Credentials)'
    CopyUser     = 'Benutzer kopieren'
    CopyPassword = 'Passwort kopieren'
    OpenLink     = 'Link des Credentials im Browser öffnen'
    FocusSearch  = 'Suche fokussieren'
    ZoomIn       = 'Oberfläche vergrößern'
    ZoomOut      = 'Oberfläche verkleinern'
    ZoomReset    = 'Größe zurücksetzen (100 %)'
    ToggleTheme  = 'Hell / Dunkel umschalten'
    OpenSettings = 'Einstellungen öffnen'
    OpenWartung  = 'Wartungstool öffnen'
}
$script:DefaultHotkeys = @{
    Connect = 'Ctrl+Return'; ConnectAs = 'Ctrl+Shift+Return'; ToggleFav = 'Ctrl+D'; ChangeIcon = 'Ctrl+I'; ToggleLayout = 'Ctrl+L'; CopyHost = 'Ctrl+H'; SwitchTab = 'Ctrl+T'
    CopyUser = 'Ctrl+B'; CopyPassword = 'Ctrl+P'; OpenLink = 'Ctrl+O'; FocusSearch = 'Ctrl+F'
    ZoomIn = 'Ctrl+OemPlus'; ZoomOut = 'Ctrl+OemMinus'; ZoomReset = 'Ctrl+D0'
    ToggleTheme = 'Ctrl+Shift+D'; OpenSettings = 'Ctrl+OemComma'; OpenWartung = 'Ctrl+M'
}
$script:KeyConv  = New-Object System.Windows.Input.KeyGestureConverter
$script:Gestures = @{}

function Get-HotkeyString {
    param([string]$Action)
    if ($settings.Hotkeys -and $settings.Hotkeys.PSObject.Properties[$Action]) { return [string]$settings.Hotkeys.$Action }
    return $script:DefaultHotkeys[$Action]
}

function Format-Hotkey {
    param([string]$Text)
    if (-not $Text) { return '–' }
    $t = $Text -replace 'Ctrl', 'Strg' -replace 'Shift', 'Umschalt' -replace 'OemPlus', '+' -replace 'OemMinus', '-' -replace 'OemComma', ',' -replace 'OemPeriod', '.' -replace 'Return', 'Enter'
    $t = [regex]::Replace($t, '(?<=\+|^)D(\d)$', '$1')
    return $t
}

function Apply-Hotkeys {
    $script:Gestures = @{}
    foreach ($a in $script:HotkeyActions.Keys) {
        $str = Get-HotkeyString $a
        if (-not $str) { continue }
        try { $script:Gestures[$a] = $script:KeyConv.ConvertFromInvariantString($str) } catch { Write-Log "Ungültiges Kürzel für ${a}: $str" }
    }
    $ui.BtnCopyUser.ToolTip = "Benutzer kopieren ($(Format-Hotkey (Get-HotkeyString 'CopyUser')))"
    $ui.BtnCopyPw.ToolTip   = "Passwort kopieren ($(Format-Hotkey (Get-HotkeyString 'CopyPassword')))"
    $ui.BtnOpenLink.ToolTip = "Im Browser öffnen ($(Format-Hotkey (Get-HotkeyString 'OpenLink')))"
    $ui.BtnConnect.ToolTip      = "Verbinden ($(Format-Hotkey (Get-HotkeyString 'Connect')) oder Doppelklick)"
    $ui.BtnCopyHost.ToolTip     = "Host kopieren ($(Format-Hotkey (Get-HotkeyString 'CopyHost')))"
    $ui.BtnConnCopyUser.ToolTip = "Benutzer kopieren ($(Format-Hotkey (Get-HotkeyString 'CopyUser')))"
    $ui.BtnConnCopyPw.ToolTip   = "Passwort kopieren ($(Format-Hotkey (Get-HotkeyString 'CopyPassword')) oder Doppel-Rechtsklick)"
    $ui.BtnTabConn.ToolTip = "Reiter wechseln: $(Format-Hotkey (Get-HotkeyString 'SwitchTab'))"
    $ui.BtnTabCred.ToolTip = $ui.BtnTabConn.ToolTip
    $ui.BtnZoomIn.ToolTip   = "Vergrößern ($(Format-Hotkey (Get-HotkeyString 'ZoomIn')) oder Strg + Mausrad)"
    $ui.BtnZoomOut.ToolTip  = "Verkleinern ($(Format-Hotkey (Get-HotkeyString 'ZoomOut')))"
    $ui.BtnTheme.ToolTip    = "Hell / Dunkel ($(Format-Hotkey (Get-HotkeyString 'ToggleTheme')))"
    $ui.BtnSettings.ToolTip = "Einstellungen ($(Format-Hotkey (Get-HotkeyString 'OpenSettings')))"
    $ui.BtnWartung.ToolTip  = "Wartungstool – Geräte werden automatisch den Royal-Verbindungen zugeordnet ($(Format-Hotkey (Get-HotkeyString 'OpenWartung')))"
    $ui.TxtPlaceholder.Text = "Credentials durchsuchen …  (mehrere Begriffe = UND, $(Format-Hotkey (Get-HotkeyString 'FocusSearch')))"
}

function Invoke-AppAction {
    param([string]$Action)
    switch ($Action) {
        'Connect'      { if ($script:ActiveTab -eq 'Conn') { Start-SelectedConnection } }
        'ConnectAs'    { if ($script:ActiveTab -eq 'Conn') { Start-SelectedConnection -Choose } }
        'ToggleFav'    { if ($script:ActiveTab -eq 'Conn') { $ids = Get-SelectedConnIds; if ($ids.Count) { Toggle-ConnFav $ids } } }
        'ChangeIcon'   { if ($script:ActiveTab -eq 'Conn') { $ids = Get-SelectedConnIds; if ($ids.Count) { Show-IconPicker $ids } } }
        'ToggleLayout' { if ($script:ActiveTab -eq 'Conn') { Set-ConnLayout $(if ($settings.ConnLayoutMode -eq 'Tiles') { 'List' } else { 'Tiles' }) } }
        'CopyHost'     { Copy-Host }
        'SwitchTab'    { if ($script:ActiveTab -eq 'Conn') { Set-ActiveTab 'Cred' } else { Set-ActiveTab 'Conn' } }
        'CopyUser'     { Copy-User }
        'CopyPassword' { Copy-Password }
        'OpenLink'     { if ($script:ActiveTab -eq 'Cred') { Open-CredLink } }
        'FocusSearch'  { $ui.TxtSearch.Focus() | Out-Null; $ui.TxtSearch.SelectAll() }
        'ZoomIn'       { Step-Zoom 1 }
        'ZoomOut'      { Step-Zoom -1 }
        'ZoomReset'    { Set-Zoom 1.0 }
        'ToggleTheme'  { if ($script:EffectiveTheme -eq 'Dark') { Set-Theme 'Light' } else { Set-Theme 'Dark' }; Save-Settings }
        'OpenSettings' { Show-SettingsDialog }
        'OpenWartung'  { Show-WartungWindow }
    }
}

function Invoke-MouseAction {
    param($Button)
    if ("$Button" -notin 'Left', 'Right') { return }
    $mode = if ("$Button" -eq 'Right') { $settings.MouseRight }
            elseif ($script:ActiveTab -eq 'Conn') { $settings.MouseLeftConn }
            else { $settings.MouseLeft }
    switch ($mode) {
        'Connect'  { if ($script:ActiveTab -eq 'Conn') { Start-SelectedConnection } else { Copy-User } }
        'User'     { Copy-User }
        'Password' { Copy-Password }
        'OpenLink' { if ($script:ActiveTab -eq 'Cred') { Open-CredLink } else { Copy-Password } }
    }
}

function Find-Ancestor {
    param($Element, [type]$Type)
    $cur = $Element
    while ($cur) {
        if ($cur -is $Type) { return $cur }
        if ($cur -is [System.Windows.Media.Visual] -or $cur -is [System.Windows.Media.Media3D.Visual3D]) {
            $cur = [System.Windows.Media.VisualTreeHelper]::GetParent($cur)
        } elseif ($cur -is [System.Windows.FrameworkContentElement]) {
            $cur = $cur.Parent
        } else { return $null }
    }
    return $null
}

# ---------------------------------------------------------------- Einstellungsdialog
$script:SettingsXaml = @'
<DockPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
           xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" LastChildFill="True">
  <StackPanel DockPanel.Dock="Top" Orientation="Horizontal" Margin="22,18,22,12">
    <TextBlock Text="&#xE713;" Style="{DynamicResource Icon}" FontSize="18" Foreground="{DynamicResource Accent}" Margin="0,0,10,0"/>
    <TextBlock Text="Einstellungen" FontSize="18" FontWeight="SemiBold"/>
    <TextBlock Text="  ·  Fenster frei vergrößerbar" FontSize="12" Foreground="{DynamicResource Muted}" VerticalAlignment="Bottom" Margin="0,0,0,3"/>
  </StackPanel>
    <Border DockPanel.Dock="Bottom" BorderThickness="0,1,0,0" BorderBrush="{DynamicResource Line}" Padding="22,12">
    <Grid>
      <Grid.ColumnDefinitions>
        <ColumnDefinition Width="Auto"/>
        <ColumnDefinition Width="*"/>
        <ColumnDefinition Width="Auto"/>
        <ColumnDefinition Width="Auto"/>
      </Grid.ColumnDefinitions>
      <Button x:Name="BtnDefaults" Content="Standard wiederherstellen"/>
      <Button Grid.Column="2" x:Name="BtnDlgCancel" Content="Abbrechen" IsCancel="True" Margin="0,0,8,0"/>
      <Button Grid.Column="3" x:Name="BtnDlgSave" Content="Speichern" Style="{DynamicResource Primary}"/>
    </Grid>
    </Border>
  <ScrollViewer VerticalScrollBarVisibility="Auto" HorizontalScrollBarVisibility="Disabled" Padding="22,0,22,8">
    <StackPanel>

    <Border Style="{DynamicResource Card}" Margin="0,0,0,12">
      <StackPanel>
        <TextBlock Text="Tastenkürzel" Style="{DynamicResource SectionTitle}"/>
        <TextBlock Text="Feld anklicken und die neue Tastenkombination drücken. Entf oder Rücktaste entfernt das Kürzel."
                   Foreground="{DynamicResource Muted}" FontSize="12" TextWrapping="Wrap" Margin="0,0,0,10"/>
        <Grid x:Name="GridKeys">
          <Grid.ColumnDefinitions>
            <ColumnDefinition Width="*"/>
            <ColumnDefinition Width="200"/>
            <ColumnDefinition Width="Auto"/>
          </Grid.ColumnDefinitions>
        </Grid>
        <TextBlock x:Name="TxtKeyHint" Foreground="{DynamicResource DangerFg}" FontSize="12" Margin="0,6,0,0" TextWrapping="Wrap"/>
      </StackPanel>
    </Border>

    <Border Style="{DynamicResource Card}" Margin="0,0,0,12">
      <StackPanel>
        <TextBlock Text="Maus" Style="{DynamicResource SectionTitle}"/>
        <Grid>
          <Grid.ColumnDefinitions>
            <ColumnDefinition Width="*"/>
            <ColumnDefinition Width="200"/>
          </Grid.ColumnDefinitions>
          <Grid.RowDefinitions>
            <RowDefinition Height="Auto"/>
            <RowDefinition Height="Auto"/>
          </Grid.RowDefinitions>
          <TextBlock Text="Doppelklick links" VerticalAlignment="Center"/>
          <ComboBox Grid.Column="1" x:Name="CmbMouseLeft" Margin="0,0,0,6"/>
          <TextBlock Grid.Row="1" Text="Doppelklick rechts" VerticalAlignment="Center"/>
          <ComboBox Grid.Row="1" Grid.Column="1" x:Name="CmbMouseRight"/>
        </Grid>
      </StackPanel>
    </Border>

    <Border Style="{DynamicResource Card}" Margin="0,0,0,12">
      <StackPanel>
        <TextBlock Text="Verbindungen" Style="{DynamicResource SectionTitle}"/>
        <Grid>
          <Grid.ColumnDefinitions>
            <ColumnDefinition Width="*"/>
            <ColumnDefinition Width="200"/>
          </Grid.ColumnDefinitions>
          <Grid.RowDefinitions>
            <RowDefinition Height="Auto"/>
            <RowDefinition Height="Auto"/>
          </Grid.RowDefinitions>
          <TextBlock Text="Doppelklick links auf Verbindung" VerticalAlignment="Center"/>
          <ComboBox Grid.Column="1" x:Name="CmbMouseLeftConn" Margin="0,0,0,6"/>
          <TextBlock Grid.Row="1" Text="SSH-Client" VerticalAlignment="Center"/>
          <ComboBox Grid.Row="1" Grid.Column="1" x:Name="CmbSsh"/>
        </Grid>
        <CheckBox x:Name="ChkSetAutoLogin" Margin="0,10,0,0"
                  Content="RDP: Anmeldedaten automatisch übergeben (kurzzeitig im Windows-Anmeldeinformationsspeicher)"/>
        <CheckBox x:Name="ChkSetWebPw" Margin="0,6,0,0" Content="Web: Passwort beim Öffnen in die Zwischenablage kopieren"/>
        <CheckBox x:Name="ChkSetCredLinks" Margin="0,10,0,0"
                  Content="Credentials: Links (URL-Feld oder Link in der Beschreibung) im Browser öffnen können"/>
        <CheckBox x:Name="ChkSetCredLinkPw" Margin="22,6,0,0"
                  Content="Beim Öffnen eines Links das Passwort in die Zwischenablage kopieren"/>
        <Grid Margin="0,10,0,0">
          <Grid.ColumnDefinitions>
            <ColumnDefinition Width="*"/>
            <ColumnDefinition Width="200"/>
          </Grid.ColumnDefinitions>
          <TextBlock Text="Standard-Konto beim Verbinden" VerticalAlignment="Center"/>
          <ComboBox Grid.Column="1" x:Name="CmbDefaultLogin"/>
        </Grid>
        <CheckBox x:Name="ChkSetAskLogin" Margin="0,8,0,0" Content="Vor jedem Verbinden fragen, mit welchem Konto"/>
        <CheckBox x:Name="ChkSetAutoLoadFavs" Margin="0,8,0,0"
                  Content="Favoriten als Kundenliste an der Seite anzeigen und beim Start fragen, ob alle geöffnet werden sollen"/>
        <CheckBox x:Name="ChkSetAutoIcons" Margin="0,8,0,0" Content="Symbole automatisch anhand des Namens wählen (z. B. DC, Exchange, SQL)"/>
        <CheckBox x:Name="ChkSetDiskCache" Margin="0,8,0,0"
                  Content="Favoriten auch nach Programmneustart verfügbar halten (verschlüsselter Zwischenspeicher)"/>
      </StackPanel>
    </Border>

    <Border Style="{DynamicResource Card}" Margin="0,0,0,16">
      <StackPanel>
        <TextBlock Text="Darstellung" Style="{DynamicResource SectionTitle}"/>
        <Grid>
          <Grid.ColumnDefinitions>
            <ColumnDefinition Width="*"/>
            <ColumnDefinition Width="200"/>
          </Grid.ColumnDefinitions>
          <Grid.RowDefinitions>
            <RowDefinition Height="Auto"/>
            <RowDefinition Height="Auto"/>
            <RowDefinition Height="Auto"/>
          </Grid.RowDefinitions>
          <TextBlock Text="Design" VerticalAlignment="Center"/>
          <ComboBox Grid.Column="1" x:Name="CmbTheme" Margin="0,0,0,6"/>
          <TextBlock Grid.Row="1" Text="Größe der Oberfläche" VerticalAlignment="Center"/>
          <ComboBox Grid.Row="1" Grid.Column="1" x:Name="CmbZoom" Margin="0,0,0,6"/>
          <TextBlock Grid.Row="2" Text="Kacheln pro Zeile" VerticalAlignment="Center"/>
          <ComboBox Grid.Row="2" Grid.Column="1" x:Name="CmbTileCols"/>
        </Grid>
      </StackPanel>
    </Border>

    </StackPanel>
  </ScrollViewer>
</DockPanel>
'@

function Select-ComboByTag {
    param($Combo, $Value)
    foreach ($it in $Combo.Items) { if ("$($it.Tag)" -eq "$Value") { $Combo.SelectedItem = $it; return } }
    $Combo.SelectedIndex = 0
}
function Add-ComboItems {
    param($Combo, [object[]]$Pairs)   # @( @('Tag','Text'), ... )
    foreach ($p in $Pairs) {
        $ci = New-Object System.Windows.Controls.ComboBoxItem
        $ci.Tag = $p[0]; $ci.Content = $p[1]
        [void]$Combo.Items.Add($ci)
    }
}

function Show-SettingsDialog {
    $dlg = New-Object System.Windows.Window
    $dlg.Title = 'RoyalLauncher – Einstellungen'
    $dlg.Owner = $window
    $dlg.WindowStartupLocation = 'CenterOwner'
    # frei vergrößerbar; Inhalt scrollt, Knöpfe bleiben unten sichtbar
    $dlg.SizeToContent = 'Manual'
    $dlg.ResizeMode = 'CanResizeWithGrip'
    $wa = [System.Windows.SystemParameters]::WorkArea
    $z = [Math]::Max(0.8, [double]$settings.Zoom)
    $dlg.MinWidth = 480; $dlg.MinHeight = 320
    $sz = $settings.PSObject.Properties['SettingsSize']
    if ($sz -and $sz.Value -and $sz.Value.W -gt 0) { $dlg.Width = [double]$sz.Value.W; $dlg.Height = [double]$sz.Value.H }
    else { $dlg.Width = [Math]::Min(640 * $z, $wa.Width * 0.9); $dlg.Height = [Math]::Min(820 * $z, $wa.Height * 0.9) }
    $dlg.Add_Closing({ param($s, $e) $settings | Add-Member -NotePropertyName SettingsSize -NotePropertyValue ([pscustomobject]@{ W = $s.ActualWidth; H = $s.ActualHeight }) -Force })
    $dlg.ShowInTaskbar = $false
    $dlg.FontFamily = $window.FontFamily
    $dlg.FontSize = $window.FontSize
    # Styles + aktuelle Farben übernehmen, BEVOR der Inhalt geladen wird
    foreach ($k in @($window.Resources.Keys)) { $dlg.Resources[$k] = (Get-Base $window.Resources[$k]) }
    $dlg.SetResourceReference([System.Windows.Window]::BackgroundProperty, 'Bg')
    $dlg.SetResourceReference([System.Windows.Window]::ForegroundProperty, 'Text')
    if ($window.Icon) { $dlg.Icon = $window.Icon }

    $content = [Windows.Markup.XamlReader]::Parse($script:SettingsXaml)
    $content.LayoutTransform = [System.Windows.Media.ScaleTransform]::new([double]$settings.Zoom, [double]$settings.Zoom)
    $dlg.Content = $content
    $d = @{}
    $script:Dlg = $d
    $script:DlgWindow = $dlg
    foreach ($n in 'ChkSetAutoLoadFavs', 'CmbTileCols', 'ChkSetAutoIcons', 'ChkSetDiskCache', 'CmbDefaultLogin', 'ChkSetAskLogin', 'CmbMouseLeftConn', 'CmbSsh', 'ChkSetAutoLogin', 'ChkSetWebPw', 'ChkSetCredLinks', 'ChkSetCredLinkPw', 'GridKeys', 'TxtKeyHint', 'CmbMouseLeft', 'CmbMouseRight', 'CmbTheme', 'CmbZoom', 'BtnDefaults', 'BtnDlgCancel', 'BtnDlgSave') { $d[$n] = $content.FindName($n) }

    # --- Hotkey-Zeilen
    $boxes = @{}
    $script:DlgBoxes = $boxes
    $row = 0
    $capture = {
        param($s, $e)
        $key = if ($e.Key -eq 'System') { $e.SystemKey } else { $e.Key }
        if ($key -in 'Tab', 'Escape') { return }
        $e.Handled = $true
        if ($key -in 'LeftCtrl', 'RightCtrl', 'LeftShift', 'RightShift', 'LeftAlt', 'RightAlt', 'LWin', 'RWin') { return }
        $mods = [System.Windows.Input.Keyboard]::Modifiers
        if ($mods -eq 'None' -and $key -in 'Back', 'Delete') { $s.Tag = ''; $s.Text = '–'; $script:Dlg.TxtKeyHint.Text = ''; return }
        try {
            $g = New-Object System.Windows.Input.KeyGesture($key, $mods)
            $str = $script:KeyConv.ConvertToInvariantString($g)
            $s.Tag = $str; $s.Text = Format-Hotkey $str
            $script:Dlg.TxtKeyHint.Text = ''
        } catch {
            $script:Dlg.TxtKeyHint.Text = "Diese Taste braucht eine Zusatztaste (Strg, Alt oder Umschalt)."
        }
    }
    foreach ($a in $script:HotkeyActions.Keys) {
        $d.GridKeys.RowDefinitions.Add((New-Object System.Windows.Controls.RowDefinition))
        $lbl = New-Object System.Windows.Controls.TextBlock
        $lbl.Text = $script:HotkeyActions[$a]; $lbl.VerticalAlignment = 'Center'
        [System.Windows.Controls.Grid]::SetRow($lbl, $row)
        $tb = New-Object System.Windows.Controls.TextBox
        $tb.IsReadOnly = $true; $tb.Cursor = [System.Windows.Input.Cursors]::Hand
        $tb.Margin = '0,0,0,6'; $tb.FontFamily = New-Object System.Windows.Media.FontFamily('Consolas')
        $tb.Tag = Get-HotkeyString $a
        $tb.Text = Format-Hotkey $tb.Tag
        $tb.ToolTip = 'Klicken und neue Tastenkombination drücken'
        $tb.Add_PreviewKeyDown($capture)
        [System.Windows.Controls.Grid]::SetRow($tb, $row); [System.Windows.Controls.Grid]::SetColumn($tb, 1)
        $rb = New-Object System.Windows.Controls.Button
        $rb.Style = $window.Resources['Ghost']
        $rb.Content = [string][char]0xE7A7
        $rb.FontFamily = $script:IconFont
        $rb.ToolTip = "Standard: $(Format-Hotkey $script:DefaultHotkeys[$a])"
        $rb.Margin = '6,0,0,6'
        $rb.Tag = @{ Box = $tb; Default = $script:DefaultHotkeys[$a] }
        $rb.Add_Click({ param($s, $e) $s.Tag.Box.Tag = $s.Tag.Default; $s.Tag.Box.Text = Format-Hotkey $s.Tag.Default })
        [System.Windows.Controls.Grid]::SetRow($rb, $row); [System.Windows.Controls.Grid]::SetColumn($rb, 2)
        [void]$d.GridKeys.Children.Add($lbl); [void]$d.GridKeys.Children.Add($tb); [void]$d.GridKeys.Children.Add($rb)
        $boxes[$a] = $tb
        $row++
    }

    # --- Maus / Darstellung
    $mouseItems = @(@('User', 'Benutzer kopieren'), @('Password', 'Passwort kopieren'), @('None', 'Nichts'))
    Add-ComboItems $d.CmbMouseLeft  ($mouseItems + , @('OpenLink', 'Link öffnen'))
    Add-ComboItems $d.CmbMouseRight $mouseItems
    Add-ComboItems $d.CmbTheme @(@('System', 'Wie Windows'), @('Light', 'Hell'), @('Dark', 'Dunkel'))
    Add-ComboItems $d.CmbZoom ($script:ZoomLevels | ForEach-Object { , @("$_", ('{0:0} %' -f ($_ * 100))) })
    Add-ComboItems $d.CmbMouseLeftConn @(@('Connect', 'Verbinden'), @('User', 'Benutzer kopieren'), @('Password', 'Passwort kopieren'), @('None', 'Nichts'))
    Add-ComboItems $d.CmbSsh @(@('Auto', 'Windows Terminal (wenn vorhanden)'), @('OpenSSH', 'OpenSSH-Konsole'), @('PuTTY', 'PuTTY'))
    Select-ComboByTag $d.CmbMouseLeftConn $settings.MouseLeftConn
    Select-ComboByTag $d.CmbSsh $settings.SshClient
    $d.ChkSetAutoLogin.IsChecked = [bool]$settings.RdpAutoLogin
    $d.ChkSetWebPw.IsChecked = [bool]$settings.WebCopyPassword
    $d.ChkSetCredLinks.IsChecked = [bool]$settings.CredLinks
    $d.ChkSetCredLinkPw.IsChecked = [bool]$settings.CredLinkCopyPassword
    $d.ChkSetCredLinkPw.IsEnabled = [bool]$settings.CredLinks
    $d.ChkSetCredLinks.Add_Checked({ $script:Dlg.ChkSetCredLinkPw.IsEnabled = $true })
    $d.ChkSetCredLinks.Add_Unchecked({ $script:Dlg.ChkSetCredLinkPw.IsEnabled = $false })
    Add-ComboItems $d.CmbDefaultLogin @(@('Main', 'Hauptadmin'), @('Assigned', 'Zugeordnetes Credential'))
    Select-ComboByTag $d.CmbDefaultLogin $settings.DefaultLogin
    $d.ChkSetAskLogin.IsChecked = [bool]$settings.AskLoginOnConnect
    $d.ChkSetDiskCache.IsChecked = [bool]$settings.DiskCache
    $d.ChkSetAutoIcons.IsChecked = [bool]$settings.AutoIcons
    $d.ChkSetAutoLoadFavs.IsChecked = [bool]$settings.AutoLoadFavs
    Add-ComboItems $d.CmbTileCols (3..8 | ForEach-Object { , @("$_", "$_ Kacheln") })
    Select-ComboByTag $d.CmbTileCols ([int]$settings.TileColumns)
    Select-ComboByTag $d.CmbMouseLeft  $settings.MouseLeft
    Select-ComboByTag $d.CmbMouseRight $settings.MouseRight
    Select-ComboByTag $d.CmbTheme      $settings.Theme
    Select-ComboByTag $d.CmbZoom       ([double]$settings.Zoom)

    $d.BtnDefaults.Add_Click({
        $bx = $script:DlgBoxes
        foreach ($a in @($bx.Keys)) { $bx[$a].Tag = $script:DefaultHotkeys[$a]; $bx[$a].Text = Format-Hotkey $script:DefaultHotkeys[$a] }
        Select-ComboByTag $script:Dlg.CmbMouseLeft 'User'
        Select-ComboByTag $script:Dlg.CmbMouseRight 'Password'
        Select-ComboByTag $script:Dlg.CmbMouseLeftConn 'Connect'
        $script:Dlg.TxtKeyHint.Text = ''
    })

    $d.BtnDlgSave.Add_Click({
        # Doppelte Kürzel verhindern
        $dupes = @($script:DlgBoxes.Values | Where-Object { $_.Tag } | Group-Object { [string]$_.Tag } | Where-Object Count -gt 1)
        if ($dupes.Count) {
            $script:Dlg.TxtKeyHint.Text = "Doppelt vergeben: " + (($dupes | ForEach-Object { Format-Hotkey $_.Name }) -join ', ')
            return
        }
        $script:DlgWindow.DialogResult = $true
    })

    if ($dlg.ShowDialog()) {
        $hk = [ordered]@{}
        foreach ($a in $script:HotkeyActions.Keys) { $hk[$a] = [string]$boxes[$a].Tag }
        $settings | Add-Member -NotePropertyName Hotkeys    -NotePropertyValue ([pscustomobject]$hk) -Force
        $settings | Add-Member -NotePropertyName MouseLeft  -NotePropertyValue ([string]$d.CmbMouseLeft.SelectedItem.Tag) -Force
        $settings | Add-Member -NotePropertyName MouseRight -NotePropertyValue ([string]$d.CmbMouseRight.SelectedItem.Tag) -Force
        $settings | Add-Member -NotePropertyName MouseLeftConn -NotePropertyValue ([string]$d.CmbMouseLeftConn.SelectedItem.Tag) -Force
        $settings | Add-Member -NotePropertyName SshClient -NotePropertyValue ([string]$d.CmbSsh.SelectedItem.Tag) -Force
        $settings | Add-Member -NotePropertyName RdpAutoLogin -NotePropertyValue ([bool]$d.ChkSetAutoLogin.IsChecked) -Force
        $settings | Add-Member -NotePropertyName WebCopyPassword -NotePropertyValue ([bool]$d.ChkSetWebPw.IsChecked) -Force
        $settings | Add-Member -NotePropertyName CredLinks -NotePropertyValue ([bool]$d.ChkSetCredLinks.IsChecked) -Force
        $settings | Add-Member -NotePropertyName CredLinkCopyPassword -NotePropertyValue ([bool]$d.ChkSetCredLinkPw.IsChecked) -Force
        $settings | Add-Member -NotePropertyName DefaultLogin -NotePropertyValue ([string]$d.CmbDefaultLogin.SelectedItem.Tag) -Force
        $settings | Add-Member -NotePropertyName AskLoginOnConnect -NotePropertyValue ([bool]$d.ChkSetAskLogin.IsChecked) -Force
        $settings | Add-Member -NotePropertyName DiskCache -NotePropertyValue ([bool]$d.ChkSetDiskCache.IsChecked) -Force
        if (-not $settings.DiskCache) { Clear-DiskCache }
        $settings | Add-Member -NotePropertyName AutoIcons -NotePropertyValue ([bool]$d.ChkSetAutoIcons.IsChecked) -Force
        $wasAuto = [bool]$settings.AutoLoadFavs
        $settings | Add-Member -NotePropertyName AutoLoadFavs -NotePropertyValue ([bool]$d.ChkSetAutoLoadFavs.IsChecked) -Force
        Update-FavoritesBar; Update-DocsSidebar
        if ($settings.AutoLoadFavs -and -not $wasAuto) { [void]$window.Dispatcher.BeginInvoke([action] { Start-LoadAllFavorites }) }
        $settings | Add-Member -NotePropertyName TileColumns -NotePropertyValue ([int]$d.CmbTileCols.SelectedItem.Tag) -Force
        $window.Resources['TileCols'] = [int]$settings.TileColumns
        if ($script:ConnEntries) { foreach ($c in $script:ConnEntries) { Update-ConnDecor $c }; Update-View }
        if ($ui.GridConn.SelectedItem) { Update-LoginCombo $ui.GridConn.SelectedItem }
        Update-Detail $ui.GridCred.SelectedItem
        Set-Theme ([string]$d.CmbTheme.SelectedItem.Tag)
        Set-Zoom ([double]$d.CmbZoom.SelectedItem.Tag) -NoSave
        Apply-Hotkeys
        Save-Settings
        Show-Toast 'Einstellungen gespeichert'
    }
}

# ================================================================ Verbindungen starten
$script:Cleanup = New-Object System.Collections.Generic.List[object]
$script:CleanupTimer = New-Object System.Windows.Threading.DispatcherTimer
$script:CleanupTimer.Interval = [TimeSpan]::FromSeconds(5)
$script:CleanupTimer.Add_Tick({ Invoke-Cleanup })

function Invoke-Cleanup {
    param([switch]$All)
    $now = [DateTime]::Now
    # ToArray(): @() auf generische Listen scheitert in Windows PowerShell 5.1
    foreach ($item in $script:Cleanup.ToArray()) {
        if (-not $All -and $item.Due -gt $now) { continue }
        try {
            if ($item.Kind -eq 'Cred') { [void](Get-CredApi)::Delete($item.Target); Write-Log "Temporäre Anmeldung entfernt: $($item.Target)" }
            elseif ($item.Kind -eq 'File') { Remove-SecureFile $item.Target }
        } catch { }
        [void]$script:Cleanup.Remove($item)
    }
    if ($script:Cleanup.Count -eq 0) { $script:CleanupTimer.Stop() }
}

function Add-Cleanup {
    param([string]$Kind, [string]$Target, [int]$Seconds)
    $script:Cleanup.Add(@{ Kind = $Kind; Target = $Target; Due = [DateTime]::Now.AddSeconds($Seconds) })
    $script:CleanupTimer.Start()
}

# Windows-Anmeldeinformationsspeicher (TERMSRV/<host>) – nur für die Dauer des Verbindungsaufbaus
function Get-CredApi {
    $t = 'Rcf.CredApi' -as [type]
    if ($t) { return $t }
    # Hinweis: -MemberDefinition fügt 'using System.Runtime.InteropServices;' selbst hinzu – nicht doppelt angeben
    Add-Type -Namespace 'Rcf' -Name 'CredApi' -UsingNamespace 'System.Text' -MemberDefinition @"
[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
public struct CREDENTIAL {
    public int Flags; public int Type; public string TargetName; public string Comment;
    public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
    public int CredentialBlobSize; public IntPtr CredentialBlob; public int Persist;
    public int AttributeCount; public IntPtr Attributes; public string TargetAlias; public string UserName;
}
[DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
static extern bool CredWrite(ref CREDENTIAL cred, int flags);
[DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
static extern bool CredDelete(string target, int type, int flags);
[DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
static extern bool CredRead(string target, int type, int flags, out IntPtr cred);
[DllImport("advapi32.dll")]
static extern void CredFree(IntPtr cred);

public static bool Exists(string target) {
    IntPtr p;
    foreach (int type in new int[] { 1, 2 }) {
        if (CredRead(target, type, 0, out p)) { CredFree(p); return true; }
    }
    return false;
}
public static bool Write(string target, string user, string pass) {
    CREDENTIAL c = new CREDENTIAL();
    c.Type = 1; c.TargetName = target; c.UserName = user; c.Persist = 1; // GENERIC, nur diese Anmeldesitzung
    byte[] b = Encoding.Unicode.GetBytes(pass ?? "");
    c.CredentialBlobSize = b.Length;
    c.CredentialBlob = Marshal.AllocCoTaskMem(Math.Max(b.Length, 1));
    Marshal.Copy(b, 0, c.CredentialBlob, b.Length);
    try { return CredWrite(ref c, 0); }
    finally { Marshal.FreeCoTaskMem(c.CredentialBlob); }
}
public static bool Delete(string target) { return CredDelete(target, 1, 0); }
"@
    return ('Rcf.CredApi' -as [type])
}

function Split-HostPort {
    param([string]$Value, [int]$Port)
    $v = $Value.Trim() -replace '^[a-z]+://', '' -replace '/.*$', ''
    if ($v -match '^\[(.+)\]:(\d+)$') { return @($Matches[1], [int]$Matches[2]) }
    if ($v -match '^([^:]+):(\d+)$')  { return @($Matches[1], [int]$Matches[2]) }
    return @($v, $Port)
}

function Get-CredPlain {
    param($Cred)
    if (-not $Cred) { return '' }
    return (ConvertTo-PlainText (Get-Prop $Cred.Source $Cred.PwProps))
}

function Start-SelectedConnection {
    param([switch]$Choose)
    $c = $ui.GridConn.SelectedItem
    if (-not $c) { Set-Status 'Keine Verbindung ausgewählt.'; return }
    if ($c.Proto -notin 'RDP', 'SSH', 'Web') { Set-Status "Verbindungstyp '$($c.Typ)' kann nicht direkt gestartet werden."; return }
    if ($Choose -or $settings.AskLoginOnConnect) {
        $login = Show-LoginChooser $c
        if (-not $login) { Set-Status 'Verbinden abgebrochen.'; return }
    } else {
        $login = Get-SelectedLogin $c
    }
    Invoke-ConnStart $c $login
}

function Invoke-ConnStart {
    param($c, $login)
    try {
        switch ($c.Proto) {
            'RDP' { Start-Rdp $c $login }
            'SSH' { Start-Ssh $c $login }
            'Web' { Start-Web $c $login }
            default { Set-Status "Verbindungstyp '$($c.Typ)' kann nicht direkt gestartet werden." }
        }
    } catch {
        Show-Error "Verbindung '$($c.Name)' konnte nicht gestartet werden:`n`n$($_.Exception.Message)"
    }
}

# Konto ohne Auswahlfeld bestimmen (für Starts aus dem Wartungsfenster) – gleiche Regel wie Update-LoginCombo
function Get-DefaultLogin {
    param($c)
    $ma = Get-MainAdmin $c.DocKey
    $useMain = if ($settings.DefaultLogin -eq 'Assigned') { -not $c.Cred -and $ma } else { [bool]$ma }
    if ($useMain) { return (New-Login 'Main' $ma.User (Get-MainAdminPassword $ma) 'Hauptadmin') }
    if ($c.Cred) { return (Get-LoginFromEntry $c.Cred 'Assigned') }
    return (New-Login 'None' '' '' 'ohne gespeicherte Anmeldung')
}

function Start-Rdp {
    param($c, $login)
    if (-not $c.Host) { throw 'Kein Host hinterlegt.' }
    $hp = Split-HostPort $c.Host $c.Port
    $hostName = $hp[0]; $port = [int]$hp[1]
    $address = if ($port -gt 0 -and $port -ne 3389) { "${hostName}:$port" } else { $hostName }
    $user = [string]$login.User
    $pw   = [string]$login.Password

    $autoMsg = ''
    if ($settings.RdpAutoLogin -and $user -and $pw) {
        $api = Get-CredApi
        $target = "TERMSRV/$hostName"
        if ($api::Exists($target) -and -not ($script:Cleanup | Where-Object { $_.Kind -eq 'Cred' -and $_.Target -eq $target })) {
            $autoMsg = 'vorhandene gespeicherte Windows-Anmeldung wird verwendet'
            Write-Log "RDP: $target existiert bereits im Anmeldeinformationsspeicher – nicht überschrieben"
        } elseif ($api::Write($target, $user, $pw)) {
            Add-Cleanup 'Cred' $target ([int]$settings.RdpCredSeconds)
            $autoMsg = 'automatische Anmeldung'
        } else {
            Write-Log "RDP: CredWrite für $target fehlgeschlagen"
        }
    }

    $full  = [bool]$ui.ChkRdpFull.IsChecked
    $multi = [bool]$ui.ChkRdpMulti.IsChecked
    $lines = @(
        "full address:s:$address"
        "screen mode id:i:$(if ($full) { 2 } else { 1 })"
        "use multimon:i:$(if ($multi) { 1 } else { 0 })"
        'smart sizing:i:1'
        'dynamic resolution:i:1'
        'authentication level:i:2'
        'enablecredsspsupport:i:1'
        'redirectclipboard:i:1'
        'autoreconnection enabled:i:1'
    )
    if (-not $full) { $lines += 'desktopwidth:i:1600'; $lines += 'desktopheight:i:900' }
    if ($user) { $lines += "username:s:$user"; $lines += 'prompt for credentials:i:0' }

    $dir = Get-SecureWorkDir
    $safe = ($c.Name -replace '[^\w\-\. ]', '_').Trim()
    if (-not $safe) { $safe = 'rdp' }
    $file = Join-Path $dir ("$safe-" + [guid]::NewGuid().ToString('N').Substring(0, 6) + '.rdp')
    [System.IO.File]::WriteAllLines($file, $lines, [System.Text.Encoding]::Unicode)
    Add-Cleanup 'File' $file 60

    $mstscArgs = @("`"$file`"")
    if ($ui.ChkRdpAdmin.IsChecked) { $mstscArgs += '/admin' }
    Start-Process -FilePath (Join-Path $env:WINDIR 'System32\mstsc.exe') -ArgumentList $mstscArgs
    Write-Log "RDP gestartet: $($c.Name) -> $address (Konto: $($login.Label), Benutzer: $user, $autoMsg)"
    $suffix = if ($autoMsg) { " als $user ($autoMsg)" } elseif ($user) { " als $user – Passwort wird abgefragt" } else { '' }
    Show-Toast "RDP: $address$suffix"
    Set-Status "RDP-Sitzung zu $address gestartet$suffix."
}

function Start-Ssh {
    param($c, $login)
    if (-not $c.Host) { throw 'Kein Host hinterlegt.' }
    $hp = Split-HostPort $c.Host $c.Port
    $hostName = $hp[0]; $port = [int]$hp[1]
    $user = [string]$login.User
    $pw   = [string]$login.Password
    $target = if ($user) { "$user@$hostName" } else { $hostName }

    $client = [string]$settings.SshClient
    $putty = @((Get-Command putty.exe -ErrorAction SilentlyContinue).Source,
               "$env:ProgramFiles\PuTTY\putty.exe", "${env:ProgramFiles(x86)}\PuTTY\putty.exe") |
             Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
    $wt  = (Get-Command wt.exe -ErrorAction SilentlyContinue).Source
    $ssh = (Get-Command ssh.exe -ErrorAction SilentlyContinue).Source

    if ($client -eq 'PuTTY') {
        if (-not $putty) { throw 'PuTTY wurde nicht gefunden (putty.exe im PATH oder unter Programme\PuTTY).' }
        $a = @('-ssh', $target); if ($port -gt 0) { $a += @('-P', $port) }
        Start-Process -FilePath $putty -ArgumentList $a
    } else {
        if (-not $ssh) { throw 'ssh.exe wurde nicht gefunden. Windows-Feature "OpenSSH-Client" installieren oder in den Einstellungen PuTTY wählen.' }
        $sshArgs = $target; if ($port -gt 0 -and $port -ne 22) { $sshArgs += " -p $port" }
        if ($wt -and $client -ne 'OpenSSH') {
            Start-Process -FilePath $wt -ArgumentList "new-tab --title `"$($c.Name)`" ssh $sshArgs"
        } else {
            Start-Process -FilePath $ssh -ArgumentList $sshArgs
        }
    }
    if ($pw) {
        Copy-Secret $pw "SSH gestartet – Passwort in der Zwischenablage (Rechtsklick im Terminal fügt ein)"
    } else {
        Show-Toast "SSH: $target"
    }
    Write-Log "SSH gestartet: $($c.Name) -> $target Port $port ($client)"
    Set-Status "SSH-Sitzung zu $target gestartet."
}

function Start-Web {
    param($c, $login)
    $url = $c.Host.Trim()
    if (-not $url) { throw 'Keine URL hinterlegt.' }
    if ($url -notmatch '^[a-z][a-z0-9+\-.]*://') { $url = "https://$url" }
    Start-Process $url
    $pw = [string]$login.Password
    if ($pw -and $settings.WebCopyPassword) {
        Copy-Secret $pw "Webseite geöffnet – Passwort in der Zwischenablage"
    } else {
        Show-Toast "Geöffnet: $url"
    }
    Write-Log "Web geöffnet: $($c.Name) -> $url"
}

# ================================================================ Hauptadmin & Kontoauswahl
$script:DocKey = $null
$script:PickedCred = $null
$script:LoginComboBusy = $false
$script:LastLoginTag = $null

$script:LoginDocKey = $null
function Get-MainAdmin {
    param([string]$Key)
    if (-not $Key) { $Key = if ($script:LoginDocKey) { $script:LoginDocKey } else { $script:DocKey } }
    if (-not $Key -or -not $settings.MainAdmins) { return $null }
    $p = $settings.MainAdmins.PSObject.Properties[$Key]
    if ($p) { return $p.Value }
    return $null
}

function Get-MainAdminPassword {
    param($ma)
    if (-not $ma -or -not $ma.Pw) { return '' }
    try { return (ConvertTo-PlainText (ConvertTo-SecureString $ma.Pw)) }
    catch { Write-Log "Hauptadmin-Passwort nicht entschlüsselbar: $($_.Exception.Message)"; return '' }
}

function Set-MainAdmin {
    param([string]$User, [System.Security.SecureString]$Password)
    if (-not $settings.MainAdmins) { $settings | Add-Member -NotePropertyName MainAdmins -NotePropertyValue ([pscustomobject]@{}) -Force }
    # DPAPI: nur dieser Windows-Benutzer auf diesem PC kann das Passwort wieder entschlüsseln
    $enc = if ($Password -and $Password.Length -gt 0) { ConvertFrom-SecureString $Password } else { '' }
    $settings.MainAdmins | Add-Member -NotePropertyName $script:DocKey -NotePropertyValue ([pscustomobject]@{ User = $User; Pw = $enc; Doc = $script:DocName }) -Force
    Save-Settings
}

function Remove-MainAdmin {
    if ($settings.MainAdmins -and $script:DocKey) { $settings.MainAdmins.PSObject.Properties.Remove($script:DocKey); Save-Settings }
}

function New-Login {
    param([string]$Kind, [string]$User, [string]$Password, [string]$Label, $Entry)
    [pscustomobject]@{ Kind = $Kind; User = $User; Password = $Password; Label = $Label; Entry = $Entry }
}

function Get-LoginFromEntry {
    param($Entry, [string]$Kind = 'Entry')
    New-Login $Kind $Entry.Username (Get-CredPlain $Entry) $Entry.Name $Entry
}

function Get-SelectedLogin {
    param($c)
    $tag = if ($ui.CmbLoginAs.SelectedItem) { "$($ui.CmbLoginAs.SelectedItem.Tag)" } else { '' }
    switch ($tag) {
        'Main' {
            $ma = Get-MainAdmin
            if ($ma) { return (New-Login 'Main' $ma.User (Get-MainAdminPassword $ma) 'Hauptadmin') }
        }
        'Assigned' { if ($c.Cred) { return (Get-LoginFromEntry $c.Cred 'Assigned') } }
        'Picked'   { if ($script:PickedCred) { return (Get-LoginFromEntry $script:PickedCred 'Picked') } }
    }
    return (New-Login 'None' '' '' 'ohne gespeicherte Anmeldung')
}

function New-ComboItem {
    param([string]$Tag, [string]$Text)
    $ci = New-Object System.Windows.Controls.ComboBoxItem
    $ci.Tag = $Tag; $ci.Content = $Text
    return $ci
}

function Update-LoginCombo {
    param($c, [string]$Select)
    $script:LoginComboBusy = $true
    try {
        $cmb = $ui.CmbLoginAs
        $cmb.Items.Clear()
        $ma = Get-MainAdmin
        if ($ma) { [void]$cmb.Items.Add((Get-Base (New-ComboItem 'Main' "Hauptadmin – $($ma.User)"))) }
        if ($c -and $c.Cred) { [void]$cmb.Items.Add((Get-Base (New-ComboItem 'Assigned' "Zugeordnet – $($c.Cred.Username)"))) }
        if ($Select -eq 'Picked' -and $script:PickedCred) {
            [void]$cmb.Items.Add((Get-Base (New-ComboItem 'Picked' "Gewählt – $($script:PickedCred.Username)")))
        }
        [void]$cmb.Items.Add((Get-Base (New-ComboItem 'None' 'Ohne – beim Verbinden abfragen')))
        [void]$cmb.Items.Add((Get-Base (New-ComboItem 'Pick' 'Anderes Credential …')))

        if (-not $Select) {
            $Select = if ($settings.DefaultLogin -eq 'Assigned') {
                if ($c -and $c.Cred) { 'Assigned' } elseif ($ma) { 'Main' } else { 'None' }
            } else {
                if ($ma) { 'Main' } elseif ($c -and $c.Cred) { 'Assigned' } else { 'None' }
            }
        }
        $target = $cmb.Items | Where-Object { "$($_.Tag)" -eq $Select } | Select-Object -First 1
        if (-not $target) { $target = $cmb.Items | Where-Object { "$($_.Tag)" -ne 'Pick' } | Select-Object -First 1 }
        $cmb.SelectedItem = $target
        $script:LastLoginTag = "$($target.Tag)"
        $ui.BtnMainAdmin.ToolTip = if ($ma) { "Hauptadmin für dieses Dokument: $($ma.User) – ändern" } else { 'Hauptadmin für dieses Dokument festlegen' }
    } finally {
        $script:LoginComboBusy = $false
    }
}

function New-ThemedDialog {
    param([string]$Title, [string]$ContentXaml)
    $dlg = New-Object System.Windows.Window
    $dlg.Title = $Title
    $dlg.Owner = if ($script:DialogOwner) { $script:DialogOwner } else { $window }
    $dlg.WindowStartupLocation = 'CenterOwner'
    $dlg.SizeToContent = 'WidthAndHeight'
    $dlg.ResizeMode = 'NoResize'
    $dlg.ShowInTaskbar = $false
    $dlg.FontFamily = $window.FontFamily
    $dlg.FontSize = $window.FontSize
    foreach ($k in @($window.Resources.Keys)) { $dlg.Resources[$k] = (Get-Base $window.Resources[$k]) }
    $dlg.SetResourceReference([System.Windows.Window]::BackgroundProperty, 'Bg')
    $dlg.SetResourceReference([System.Windows.Window]::ForegroundProperty, 'Text')
    if ($window.Icon) { $dlg.Icon = $window.Icon }
    $content = [Windows.Markup.XamlReader]::Parse($ContentXaml)
    $content.LayoutTransform = [System.Windows.Media.ScaleTransform]::new([double]$settings.Zoom, [double]$settings.Zoom)
    $dlg.Content = $content
    return $dlg
}

$script:MainAdminXaml = @'
<Border xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Padding="22,18" Width="460">
  <StackPanel>
    <StackPanel Orientation="Horizontal" Margin="0,0,0,4">
      <TextBlock Text="&#xE7EF;" Style="{DynamicResource Icon}" FontSize="18" Foreground="{DynamicResource Accent}" Margin="0,0,10,0"/>
      <TextBlock Text="Hauptadmin festlegen" FontSize="18" FontWeight="SemiBold"/>
    </StackPanel>
    <TextBlock x:Name="TxtMaDoc" Foreground="{DynamicResource Muted}" Margin="0,0,0,14" TextTrimming="CharacterEllipsis"/>
    <TextBlock Text="Benutzer (z. B. DOMÄNE\admin oder admin@domain.local)" Style="{DynamicResource Label}"/>
    <TextBox x:Name="TxtMaUser" Margin="0,0,0,10"/>
    <TextBlock Text="Passwort" Style="{DynamicResource Label}"/>
    <PasswordBox x:Name="PwdMa" Margin="0,0,0,6"/>
    <TextBlock x:Name="TxtMaHint" Foreground="{DynamicResource Muted}" FontSize="11.5" TextWrapping="Wrap" Margin="0,0,0,16"
               Text="Wird verschlüsselt gespeichert (Windows DPAPI) – nur dein Windows-Benutzer auf diesem PC kann es entschlüsseln."/>
    <Grid>
      <Grid.ColumnDefinitions>
        <ColumnDefinition Width="Auto"/>
        <ColumnDefinition Width="*"/>
        <ColumnDefinition Width="Auto"/>
        <ColumnDefinition Width="Auto"/>
      </Grid.ColumnDefinitions>
      <Button x:Name="BtnMaRemove" Content="Entfernen" Style="{DynamicResource Danger}"/>
      <Button Grid.Column="2" x:Name="BtnMaCancel" Content="Abbrechen" IsCancel="True" Margin="0,0,8,0"/>
      <Button Grid.Column="3" x:Name="BtnMaSave" Content="Speichern" Style="{DynamicResource Primary}" IsDefault="True"/>
    </Grid>
  </StackPanel>
</Border>
'@

function Show-MainAdminDialog {
    if (-not $script:DocKey) { Show-Toast 'Zuerst ein Dokument öffnen'; return }
    $dlg = New-ThemedDialog 'RoyalLauncher – Hauptadmin' $script:MainAdminXaml
    $f = @{}
    foreach ($n in 'TxtMaDoc', 'TxtMaUser', 'PwdMa', 'TxtMaHint', 'BtnMaRemove', 'BtnMaCancel', 'BtnMaSave') { $f[$n] = $dlg.Content.FindName($n) }
    $script:MaDlg = @{ Win = $dlg; F = $f; Action = $null }
    $ma = Get-MainAdmin $script:DocKey
    $f.TxtMaDoc.Text = "Gilt für Dokument: $($script:DocName)"
    $f.TxtMaUser.Text = if ($ma) { $ma.User } else { '' }
    $f.BtnMaRemove.Visibility = if ($ma) { 'Visible' } else { 'Collapsed' }
    if ($ma) { $f.TxtMaHint.Text = 'Passwort leer lassen, um das gespeicherte beizubehalten. ' + $f.TxtMaHint.Text }
    $f.BtnMaRemove.Add_Click({ $script:MaDlg.Action = 'Remove'; $script:MaDlg.Win.DialogResult = $true })
    $f.BtnMaSave.Add_Click({
        $u = $script:MaDlg.F.TxtMaUser.Text.Trim()
        if (-not $u) { $script:MaDlg.F.TxtMaHint.Text = 'Bitte einen Benutzernamen angeben.'; return }
        $script:MaDlg.Action = 'Save'; $script:MaDlg.Win.DialogResult = $true
    })
    $dlg.Add_ContentRendered({ $script:MaDlg.F.TxtMaUser.Focus() | Out-Null })
    if (-not $dlg.ShowDialog()) { return }
    if ($script:MaDlg.Action -eq 'Remove') {
        Remove-MainAdmin
        Show-Toast 'Hauptadmin entfernt'
    } else {
        $user = $f.TxtMaUser.Text.Trim()
        $pw = $f.PwdMa.SecurePassword
        if ($pw.Length -eq 0 -and $ma -and $ma.User) {
            # Passwort unverändert lassen
            $settings.MainAdmins.$($script:DocKey).User = $user
            Save-Settings
        } else {
            Set-MainAdmin $user $pw
        }
        Show-Toast "Hauptadmin gespeichert: $user"
    }
    if ($ui.GridConn.SelectedItem) { Update-LoginCombo $ui.GridConn.SelectedItem }
}

$script:ChooserXaml = @'
<Border xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Padding="20,16" Width="560">
  <StackPanel>
    <TextBlock x:Name="TxtChTitle" FontSize="17" FontWeight="SemiBold" TextTrimming="CharacterEllipsis"/>
    <TextBlock x:Name="TxtChSub" Foreground="{DynamicResource Muted}" Margin="0,2,0,12" TextTrimming="CharacterEllipsis"/>
    <Border BorderBrush="{DynamicResource Line}" BorderThickness="1" CornerRadius="8" Background="{DynamicResource SearchBg}" Margin="0,0,0,8">
      <Grid>
        <Grid.ColumnDefinitions>
          <ColumnDefinition Width="Auto"/>
          <ColumnDefinition Width="*"/>
        </Grid.ColumnDefinitions>
        <TextBlock Text="&#xE721;" Style="{DynamicResource Icon}" Foreground="{DynamicResource Muted}" Margin="10,0,4,0"/>
        <TextBox Grid.Column="1" x:Name="TxtChSearch" BorderThickness="0" Background="Transparent" Padding="6,8"/>
        <TextBlock Grid.Column="1" x:Name="TxtChPh" IsHitTestVisible="False" Margin="13,0,0,0" VerticalAlignment="Center"
                   Foreground="{DynamicResource Placeholder}" Text="Credentials durchsuchen …"/>
      </Grid>
    </Border>
    <ListBox x:Name="LstCh" Height="340" Background="{DynamicResource CardBg}" BorderBrush="{DynamicResource Line}"
             Foreground="{DynamicResource Text}" BorderThickness="1" ScrollViewer.HorizontalScrollBarVisibility="Disabled"/>
    <Grid Margin="0,14,0,0">
      <Grid.ColumnDefinitions>
        <ColumnDefinition Width="*"/>
        <ColumnDefinition Width="Auto"/>
        <ColumnDefinition Width="Auto"/>
      </Grid.ColumnDefinitions>
      <TextBlock x:Name="TxtChInfo" Foreground="{DynamicResource Muted}" FontSize="12" VerticalAlignment="Center"/>
      <Button Grid.Column="1" x:Name="BtnChCancel" Content="Abbrechen" IsCancel="True" Margin="0,0,8,0"/>
      <Button Grid.Column="2" x:Name="BtnChOk" Content="Verbinden" Style="{DynamicResource Primary}"/>
    </Grid>
  </StackPanel>
</Border>
'@

function New-ChooserItem {
    param([string]$Glyph, [string]$GlyphKey, [string]$Title, [string]$Sub, $Login)
    $li = New-Object System.Windows.Controls.ListBoxItem
    $li.Padding = '8,6'
    $sp = New-Object System.Windows.Controls.StackPanel
    $sp.Orientation = 'Horizontal'
    $ic = New-Object System.Windows.Controls.TextBlock
    $ic.Text = $Glyph; $ic.FontFamily = $script:IconFont; $ic.FontSize = 16; $ic.Margin = '0,0,10,0'; $ic.VerticalAlignment = 'Center'
    $ic.SetResourceReference([System.Windows.Controls.TextBlock]::ForegroundProperty, $GlyphKey)
    $tx = New-Object System.Windows.Controls.StackPanel
    $t1 = New-Object System.Windows.Controls.TextBlock; $t1.Text = $Title; $t1.FontWeight = [System.Windows.FontWeights]::SemiBold
    $t2 = New-Object System.Windows.Controls.TextBlock; $t2.Text = $Sub; $t2.FontSize = 12
    $t2.SetResourceReference([System.Windows.Controls.TextBlock]::ForegroundProperty, 'Muted')
    [void]$tx.Children.Add($t1); [void]$tx.Children.Add($t2)
    [void]$sp.Children.Add($ic); [void]$sp.Children.Add($tx)
    $li.Content = $sp
    $li.Tag = $Login
    return $li
}

function Update-ChooserList {
    $st = $script:ChDlg
    $lst = $st.F.LstCh
    $lst.Items.Clear()
    $q = $st.F.TxtChSearch.Text.Trim()
    $terms = if ($q) { @($q -split '\s+') } else { @() }
    if (-not $st.PickOnly -and -not $q) {
        foreach ($fx in $st.Fixed) { [void]$lst.Items.Add((Get-Base $fx)) }
    }
    $n = 0; $max = 200
    foreach ($e in (Get-DocEntries $st.DocKey)) {
        if ($terms.Count -and -not (Test-Match ($e.Name + ' ' + $e.Username + ' ' + $e.Path) $terms $false)) { continue }
        if ($n -ge $max) { break }
        [void]$lst.Items.Add((Get-Base (New-ChooserItem ([string][char]0xE8D7) 'KeyIcon' $e.Name "$($e.Username)   ·   $($e.Path)" (Get-LoginFromEntry $e 'Picked'))))
        $n++
    }
    $st.F.TxtChInfo.Text = if ($n -ge $max) { "Erste $max Treffer – Suche verfeinern" } else { "$n Credentials" }
    if ($lst.Items.Count) { $lst.SelectedIndex = 0 }
}

function Show-LoginChooser {
    param($c, [switch]$PickOnly)
    $dlg = New-ThemedDialog 'RoyalLauncher – Konto wählen' $script:ChooserXaml
    $f = @{}
    foreach ($n in 'TxtChTitle', 'TxtChSub', 'TxtChSearch', 'TxtChPh', 'LstCh', 'TxtChInfo', 'BtnChCancel', 'BtnChOk') { $f[$n] = $dlg.Content.FindName($n) }
    # Auswahlfarben passend zum Theme
    $pal = $script:Palettes[$script:EffectiveTheme]
    $f.LstCh.Resources[[System.Windows.SystemColors]::HighlightBrushKey] = (New-Brush $pal.AccentLight).PSObject.BaseObject
    $f.LstCh.Resources[[System.Windows.SystemColors]::InactiveSelectionHighlightBrushKey] = (New-Brush $pal.AccentLight).PSObject.BaseObject
    $f.LstCh.Resources[[System.Windows.SystemColors]::HighlightTextBrushKey] = (New-Brush $pal.SelText).PSObject.BaseObject

    $fixed = New-Object System.Collections.ArrayList
    $ma = Get-MainAdmin
    if ($ma) { [void]$fixed.Add((Get-Base (New-ChooserItem ([string][char]0xE7EF) 'Accent' 'Hauptadmin' $ma.User (New-Login 'Main' $ma.User (Get-MainAdminPassword $ma) 'Hauptadmin')))) }
    if ($c.Cred) { [void]$fixed.Add((Get-Base (New-ChooserItem ([string][char]0xE8D7) 'KeyIcon' "Zugeordnet: $($c.Cred.Name)" "$($c.Cred.Username)   ·   $($c.CredVia)" (Get-LoginFromEntry $c.Cred 'Assigned')))) }
    [void]$fixed.Add((Get-Base (New-ChooserItem ([string][char]0xE77B) 'Muted' 'Ohne gespeicherte Anmeldung' 'Benutzer und Passwort werden beim Verbinden abgefragt' (New-Login 'None' '' '' 'ohne gespeicherte Anmeldung'))))

    $script:ChDlg = @{ Win = $dlg; F = $f; Fixed = $fixed; PickOnly = [bool]$PickOnly; Result = $null; DocKey = $c.DocKey }
    $f.TxtChTitle.Text = if ($PickOnly) { 'Credential auswählen' } else { "Verbinden: $($c.Name)" }
    $f.TxtChSub.Text = "$($c.Proto)  ·  $($c.Host)"
    $f.BtnChOk.Content = if ($PickOnly) { 'Übernehmen' } else { 'Verbinden' }
    Update-ChooserList

    # Vorauswahl gemäß Standard-Konto
    if (-not $PickOnly) {
        $want = if ($settings.DefaultLogin -eq 'Assigned') { 'Assigned' } else { 'Main' }
        foreach ($it in $f.LstCh.Items) { if ($it.Tag.Kind -eq $want) { $f.LstCh.SelectedItem = $it; break } }
    }

    $f.TxtChSearch.Add_TextChanged({
        $script:ChDlg.F.TxtChPh.Visibility = if ($script:ChDlg.F.TxtChSearch.Text) { 'Collapsed' } else { 'Visible' }
        Update-ChooserList
    })
    $f.TxtChSearch.Add_PreviewKeyDown({
        param($s, $e)
        $l = $script:ChDlg.F.LstCh
        if ($e.Key -eq 'Down' -and $l.SelectedIndex -lt $l.Items.Count - 1) { $l.SelectedIndex++; $l.ScrollIntoView($l.SelectedItem); $e.Handled = $true }
        elseif ($e.Key -eq 'Up' -and $l.SelectedIndex -gt 0) { $l.SelectedIndex--; $l.ScrollIntoView($l.SelectedItem); $e.Handled = $true }
        elseif ($e.Key -eq 'Return') { $script:ChDlg.F.BtnChOk.RaiseEvent((New-Object System.Windows.RoutedEventArgs([System.Windows.Controls.Button]::ClickEvent))); $e.Handled = $true }
    })
    $f.LstCh.Add_PreviewMouseLeftButtonDown({
        param($s, $e)
        if ($e.ClickCount -ge 2 -and (Find-Ancestor $e.OriginalSource ([System.Windows.Controls.ListBoxItem]))) {
            $li = Find-Ancestor $e.OriginalSource ([System.Windows.Controls.ListBoxItem]); $li.IsSelected = $true; $e.Handled = $true
            $script:ChDlg.F.BtnChOk.RaiseEvent((New-Object System.Windows.RoutedEventArgs([System.Windows.Controls.Button]::ClickEvent)))
        }
    })
    $f.BtnChOk.Add_Click({
        $it = $script:ChDlg.F.LstCh.SelectedItem
        if (-not $it) { return }
        $script:ChDlg.Result = $it.Tag
        $script:ChDlg.Win.DialogResult = $true
    })
    $dlg.Add_ContentRendered({ $script:ChDlg.F.TxtChSearch.Focus() | Out-Null })
    if ($dlg.ShowDialog()) { return $script:ChDlg.Result }
    return $null
}

# ================================================================ Favoriten & Zwischenspeicher
$script:DocCache = @{}      # Key -> geöffnetes Dokument + Index (nur im Arbeitsspeicher)
$script:CacheDir = Join-Path $env:LOCALAPPDATA 'RoyalLauncher\cache'
Add-Type -AssemblyName System.Security

function Test-DocCached {
    param($Doc)
    foreach ($v in $script:DocCache.Values) { if ([object]::ReferenceEquals($v.Doc, $Doc)) { return $true } }
    return $false
}

function Get-Favorites { return @($settings.Favorites | Where-Object { $_ -and $_.Key }) }

function Get-Favorite { param([string]$Key) Get-Favorites | Where-Object { $_.Key -eq $Key } | Select-Object -First 1 }

function Save-Favorites {
    param([object[]]$List)
    $settings | Add-Member -NotePropertyName Favorites -NotePropertyValue ([object[]]@($List)) -Force
    Save-Settings
}

function Get-CacheFile {
    param([string]$Key)
    $sha = [System.Security.Cryptography.SHA1]::Create()
    $hash = -join ($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($Key)) | ForEach-Object { $_.ToString('x2') })
    return (Join-Path $script:CacheDir "$hash.bin")
}

function Write-DiskCache {
    param([string]$Key, [byte[]]$Bytes)
    if (-not $settings.DiskCache -or -not $Bytes) { return }
    try {
        if (-not (Test-Path $script:CacheDir)) { New-Item -ItemType Directory -Path $script:CacheDir -Force | Out-Null }
        $enc = [System.Security.Cryptography.ProtectedData]::Protect($Bytes, $null, 'CurrentUser')
        [System.IO.File]::WriteAllBytes((Get-CacheFile $Key), $enc)
        Write-Log "Zwischenspeicher geschrieben: $Key ($($Bytes.Length) Bytes)"
    } catch { Write-Log "Zwischenspeicher-Fehler: $($_.Exception.Message)" }
}

function Read-DiskCache {
    param([string]$Key)
    $f = Get-CacheFile $Key
    if (-not (Test-Path $f)) { return $null }
    try { return [System.Security.Cryptography.ProtectedData]::Unprotect([System.IO.File]::ReadAllBytes($f), $null, 'CurrentUser') }
    catch { Write-Log "Zwischenspeicher nicht lesbar ($Key): $($_.Exception.Message)"; return $null }
}

function Remove-DiskCache { param([string]$Key) Remove-Item -LiteralPath (Get-CacheFile $Key) -Force -ErrorAction SilentlyContinue }
function Clear-DiskCache { if (Test-Path $script:CacheDir) { Get-ChildItem $script:CacheDir -Filter *.bin | Remove-Item -Force -ErrorAction SilentlyContinue } }

function Protect-Text { param([System.Security.SecureString]$Secure) if ($Secure -and $Secure.Length -gt 0) { ConvertFrom-SecureString $Secure } else { '' } }
function Unprotect-Text { param([string]$Enc) if ($Enc) { try { ConvertTo-SecureString $Enc } catch { $null } } else { $null } }

function Open-DocumentBytes {
    # Öffnet ein Dokument aus Bytes (Server oder Zwischenspeicher)
    param([byte[]]$Bytes, [string]$Name, [string]$Key, [System.Security.SecureString]$DocPassword, [string]$Source)
    Set-Status "Lese Dokument '$Name' ($([int]($Bytes.Length / 1KB)) KB) ..."
    $window.Dispatcher.Invoke([action] {}, [System.Windows.Threading.DispatcherPriority]::Render)
    # Das Royal-Modul kann nur aus einer Datei lesen. Diese liegt nur Millisekunden im
    # verschlüsselten Arbeitsordner (EFS) und wird danach überschrieben und gelöscht.
    $tmp = New-SecureTempFile '.rtsz' $Bytes
    try {
        Open-LocalDocument -Path $tmp -DocPassword $DocPassword
    } finally {
        Remove-SecureFile $tmp
    }
    $script:DocKey = $Key
    $script:LastBytes = $Bytes
    $script:LastDocPassword = $DocPassword
    # Favoriten mit neuem Stand auf der Platte aktualisieren
    if ($Source -eq 'Server' -and (Get-Favorite $Key)) { Write-DiskCache $Key $Bytes }
    Complete-DocumentLoad -Name $Name -Source $Source
}

function Open-LocalFileDoc {
    param([string]$Path, [System.Security.SecureString]$DocPassword)
    Set-Status "Öffne '$Path' ..."
    Open-LocalDocument -Path $Path -DocPassword $DocPassword
    $script:DocKey = "file:$Path"
    $script:LastBytes = $null
    $script:LastDocPassword = $DocPassword
    Complete-DocumentLoad -Name ([IO.Path]::GetFileName($Path) + ' (lokal)') -Source 'Datei'
}

function Save-DocToCache {
    param([string]$Source)
    if (-not $script:DocKey) { return }
    $old = $script:DocCache[$script:DocKey]
    if ($old -and -not [object]::ReferenceEquals($old.Doc, $script:Doc)) { try { Close-RoyalDocument -Document $old.Doc } catch { } }
    $script:DocCache[$script:DocKey] = @{
        Doc = $script:Doc; Store = $script:Store; Name = $script:DocName
        Entries = $script:Entries; ConnEntries = $script:ConnEntries
        ObjCount = $script:ObjCount; TypeSummary = $script:TypeSummary; IndexMs = $script:IndexMs
        LoadedAt = [DateTime]::Now; Source = $(if ($Source) { $Source } else { 'Server' })
        Bytes = $script:LastBytes; DocPw = $script:LastDocPassword
    }
}

function Restore-DocFromCache {
    param([string]$Key)
    $c = $script:DocCache[$Key]
    if (-not $c) { return $false }
    $script:DocKey = $Key
    $script:Doc = $c.Doc; $script:Store = $c.Store; $script:DocName = $c.Name
    $script:Entries = $c.Entries; $script:ConnEntries = $c.ConnEntries
    $script:ObjCount = $c.ObjCount; $script:TypeSummary = $c.TypeSummary; $script:IndexMs = 0
    $script:LastBytes = $c.Bytes; $script:LastDocPassword = $c.DocPw
    $script:PickedCred = $null
    $ui.TxtSearch.Clear()
    Show-CurrentDocument
    Set-Status "Gewechselt zu '$($c.Name)' (aus dem Arbeitsspeicher, Stand $($c.LoadedAt.ToString('HH:mm')))."
    return $true
}

function Open-Favorite {
    param($Fav)
    if ($script:Pending) { Show-Toast 'Bitte warten – es läuft noch eine Anfrage'; return }
    if ($Fav.Key -eq $script:DocKey) { return }
    # 1) bereits geöffnet -> sofort umschalten
    if (Restore-DocFromCache $Fav.Key) { return }
    $docPw = Unprotect-Text $Fav.DocPw
    try {
        if ($Fav.Source -eq 'file') {
            if (-not (Test-Path -LiteralPath $Fav.Path)) { throw "Datei nicht gefunden: $($Fav.Path)" }
            Invoke-Busy { Open-LocalFileDoc -Path $Fav.Path -DocPassword $docPw }
            return
        }
        # 2) verschlüsselter Zwischenspeicher auf der Platte -> ohne Royal Server
        $bytes = if ($settings.DiskCache) { Read-DiskCache $Fav.Key } else { $null }
        if ($bytes) {
            $when = (Get-Item (Get-CacheFile $Fav.Key)).LastWriteTime
            Invoke-Busy { Open-DocumentBytes -Bytes $bytes -Name $Fav.Name -Key $Fav.Key -DocPassword $docPw -Source "Zwischenspeicher $($when.ToString('dd.MM. HH:mm'))" }
            return
        }
        # 3) vom Royal Server laden
        Start-FavoriteServerLoad $Fav $docPw
    } catch { Show-Error $_.Exception.Message }
}

function Start-FavoriteServerLoad {
    param($Fav, [System.Security.SecureString]$DocPw)
    if ($ui.PwdServer.SecurePassword.Length -eq 0) {
        Set-ConnExpanded $true
        $ui.PwdServer.Focus() | Out-Null
        Show-Toast "Für '$($Fav.Name)' bitte am Royal Server anmelden (Passwort eingeben)"
        $script:PendingFav = $Fav
        return
    }
    Read-ServerFields
    $d = [pscustomobject]@{ Id = $Fav.Id; Name = $Fav.Name }
    if (-not $DocPw) { $DocPw = New-Object System.Security.SecureString }
    Start-ServerCall -Command LoadDocument -Arguments @{ DocumentId = $d.Id; DocumentName = $d.Name } `
        -Label "Lade Favorit '$($d.Name)' vom Royal Server" -Context @{ Doc = $d; DocPassword = $DocPw }
}

function Switch-Favorite {
    param([int]$Index)
    $favs = Get-Favorites
    if ($Index -ge 0 -and $Index -lt $favs.Count) { Open-Favorite $favs[$Index] }
}

function Toggle-CurrentFavorite {
    if (-not $script:DocKey) { return }
    $favs = Get-Favorites
    $existing = $favs | Where-Object { $_.Key -eq $script:DocKey }
    if ($existing) {
        Save-Favorites ($favs | Where-Object { $_.Key -ne $script:DocKey })
        Remove-DiskCache $script:DocKey
        Show-Toast "'$($script:DocName)' aus den Favoriten entfernt"
    } else {
        $isFile = $script:DocKey -like 'file:*'
        $fav = [pscustomobject]@{
            Key    = $script:DocKey
            Name   = $script:DocName
            Source = $(if ($isFile) { 'file' } else { 'srv' })
            Id     = $(if ($isFile) { '' } else { $script:DocKey.Substring(4) })
            Path   = $(if ($isFile) { $script:DocKey.Substring(5) } else { '' })
            DocPw  = Protect-Text $script:LastDocPassword
        }
        Save-Favorites (@($favs) + $fav)
        if (-not $isFile -and $script:LastBytes) { Write-DiskCache $script:DocKey $script:LastBytes }
        Show-Toast "'$($script:DocName)' als Favorit gespeichert"
    }
    Update-FavoritesBar
}

function Remove-FavoriteByKey {
    param([string]$Key)
    Save-Favorites (Get-Favorites | Where-Object { $_.Key -ne $Key })
    Remove-DiskCache $Key
    Update-FavoritesBar
}

function Update-CurrentDocument {
    if (-not $script:DocKey) { return }
    try {
        if ($script:DocKey -like 'file:*') {
            Invoke-Busy { Open-LocalFileDoc -Path $script:DocKey.Substring(5) -DocPassword $script:LastDocPassword }
            return
        }
        $fav = Get-Favorite $script:DocKey
        if (-not $fav) { $fav = [pscustomobject]@{ Key = $script:DocKey; Name = $script:DocName; Id = $script:DocKey.Substring(4); Source = 'srv' } }
        Start-FavoriteServerLoad $fav $script:LastDocPassword
    } catch { Show-Error $_.Exception.Message }
}

function Update-FavoritesBar {
    $pnl = $ui.PnlFavs
    $pnl.Children.Clear()
    $favs = Get-Favorites
    $ui.TxtFavHint.Visibility = if ($favs.Count) { 'Collapsed' } else { 'Visible' }
    $pnl.Visibility = if ($settings.AutoLoadFavs) { 'Collapsed' } else { 'Visible' }
    if ($settings.AutoLoadFavs -and $favs.Count) {
        $ui.TxtFavHint.Text = 'Alle Favoriten werden geladen und links als Kunden angezeigt.'
        $ui.TxtFavHint.Visibility = 'Visible'
    }
    $i = 0
    foreach ($f in $favs) {
        $i++
        $isActive = ($f.Key -eq $script:DocKey)
        $inMem  = $script:DocCache.ContainsKey($f.Key)
        $onDisk = ($f.Source -eq 'srv') -and $settings.DiskCache -and (Test-Path (Get-CacheFile $f.Key))
        $b = New-Object System.Windows.Controls.Button
        $b.Style = $window.Resources[$(if ($isActive) { 'TabOn' } else { 'TabOff' })]
        $b.Margin = '0,2,6,2'
        $b.Padding = '10,5'
        $sp = New-Object System.Windows.Controls.StackPanel; $sp.Orientation = 'Horizontal'
        $dot = New-Object System.Windows.Shapes.Ellipse
        $dot.Width = 7; $dot.Height = 7; $dot.Margin = '0,0,7,0'; $dot.VerticalAlignment = 'Center'
        $dot.Fill = $script:BrushConv.ConvertFromString($(if ($inMem) { '#22C55E' } elseif ($onDisk) { '#3B82F6' } else { '#9CA3AF' }))
        $tb = New-Object System.Windows.Controls.TextBlock; $tb.Text = $f.Name; $tb.VerticalAlignment = 'Center'
        [void]$sp.Children.Add($dot); [void]$sp.Children.Add($tb)
        if ($i -le 9) {
            $hk = New-Object System.Windows.Controls.TextBlock
            $hk.Text = "  $i"; $hk.FontSize = 11; $hk.VerticalAlignment = 'Center'; $hk.Opacity = 0.6
            [void]$sp.Children.Add($hk)
        }
        $b.Content = $sp
        $state = if ($inMem) { 'geöffnet – Wechsel sofort' } elseif ($onDisk) { 'im verschlüsselten Zwischenspeicher – ohne Royal Server' } elseif ($f.Source -eq 'file') { 'lokale Datei' } else { 'wird vom Royal Server geladen' }
        $b.ToolTip = "$($f.Name)`n$state$(if ($i -le 9) { "`nStrg+$i" })`nRechtsklick: weitere Optionen"
        $b.Tag = $f.Key
        $b.Add_Click({ param($s, $e) $fav = Get-Favorite $s.Tag; if ($fav) { Open-Favorite $fav } })

        $cm = New-Object System.Windows.Controls.ContextMenu
        $mi1 = New-Object System.Windows.Controls.MenuItem; $mi1.Header = 'Öffnen'; $mi1.Tag = $f.Key
        $mi1.Add_Click({ param($s, $e) $fav = Get-Favorite $s.Tag; if ($fav) { Open-Favorite $fav } })
        $mi2 = New-Object System.Windows.Controls.MenuItem; $mi2.Header = 'Vom Royal Server neu laden'; $mi2.Tag = $f.Key
        $mi2.IsEnabled = ($f.Source -eq 'srv')
        $mi2.Add_Click({ param($s, $e) $fav = Get-Favorite $s.Tag; if ($fav) { Start-FavoriteServerLoad $fav (Unprotect-Text $fav.DocPw) } })
        $mi3 = New-Object System.Windows.Controls.MenuItem; $mi3.Header = 'Aus Favoriten entfernen'; $mi3.Tag = $f.Key
        $mi3.Add_Click({ param($s, $e) Remove-FavoriteByKey $s.Tag })
        [void]$cm.Items.Add($mi1); [void]$cm.Items.Add($mi2); [void]$cm.Items.Add((New-Object System.Windows.Controls.Separator)); [void]$cm.Items.Add($mi3)
        $b.ContextMenu = $cm
        [void]$pnl.Children.Add($b)
    }
    $isFav = $script:DocKey -and (Get-Favorite $script:DocKey)
    $ui.BtnFavToggle.IsEnabled = [bool]$script:DocKey
    $ui.TxtFavGlyph.Text = if ($isFav) { [string][char]0xE735 } else { [string][char]0xE734 }
    $ui.TxtFavToggle.Text = if ($isFav) { 'Favorit entfernen' } else { 'Als Favorit' }
    $ui.BtnRefreshDoc.IsEnabled = [bool]$script:DocKey
    # Kundenmodus: Favoritenleiste ausblenden, Knöpfe stehen in der Kundenliste
    $ui.CardFavs.Visibility = if ($settings.AutoLoadFavs) { 'Collapsed' } else { 'Visible' }
    $ui.BtnSideFav.IsEnabled = [bool]$script:DocKey
    $ui.BtnSideRefresh.IsEnabled = [bool]$script:DocKey
    $ui.TxtSideFavGlyph.Text = $ui.TxtFavGlyph.Text
    $ui.TxtSideFav.Text = $ui.TxtFavToggle.Text
}

# ================================================================ Eigene Gruppen (Verbindungen)
# Persönliche Anordnung pro Dokument – das Royal-TS-Dokument selbst wird nicht verändert.
$script:Layout = $null
$script:SelectedGroup = $null
$script:NoneGroupId = '__none'

function Test-CustomView { return ($script:ActiveTab -eq 'Conn' -and $settings.ConnView -eq 'Custom' -and -not $script:AllDocsMode) }

# Im Modus "Alle Kunden" liegt jede Verbindung unter \<Kunde>\<Ordner>
$script:AllDocsMode = $false
function Get-EPath { param($e) if ($script:AllDocsMode -and $e.FullPath) { return $e.FullPath } return $e.Path }

function Get-SourceEntries {
    param([ValidateSet('Conn', 'Cred')][string]$Kind)
    if (-not $script:AllDocsMode) { if ($Kind -eq 'Conn') { return $script:ConnEntries } else { return $script:Entries } }
    $all = New-Object System.Collections.ArrayList
    foreach ($k in @($script:DocCache.Keys)) {
        $d = $script:DocCache[$k]
        $src = if ($Kind -eq 'Conn') { $d.ConnEntries } else { $d.Entries }
        if ($src) { [void]$all.AddRange([object[]]$src) }
    }
    return [object[]]$all.ToArray()
}

function Get-DocEntries {
    param([string]$Key)
    if ($Key -and $script:DocCache.ContainsKey($Key)) { return $script:DocCache[$Key].Entries }
    return $script:Entries
}

function New-GroupModel {
    param([string]$Name)
    @{ Id = [guid]::NewGuid().ToString('N'); Name = $Name; Items = (New-Object System.Collections.ArrayList); Groups = (New-Object System.Collections.ArrayList); Expanded = $true }
}

function ConvertTo-GroupModel {
    param($g)
    $m = @{ Id = [string]$g.Id; Name = [string]$g.Name; Items = (New-Object System.Collections.ArrayList); Groups = (New-Object System.Collections.ArrayList); Expanded = [bool]$g.Expanded }
    foreach ($i in @($g.Items)) { if ($i) { [void]$m.Items.Add([string]$i) } }
    foreach ($c in @($g.Groups)) { if ($c) { [void]$m.Groups.Add((ConvertTo-GroupModel $c)) } }
    return $m
}

function Get-Layout {
    if ($script:Layout) { return $script:Layout }
    $groups = New-Object System.Collections.ArrayList
    if ($script:DocKey -and $settings.Layouts) {
        $p = $settings.Layouts.PSObject.Properties[$script:DocKey]
        if ($p -and $p.Value) { foreach ($g in @($p.Value.Groups)) { if ($g) { [void]$groups.Add((ConvertTo-GroupModel $g)) } } }
    }
    $script:Layout = @{ Groups = $groups }
    return $script:Layout
}

function Save-Layout {
    if (-not $script:DocKey) { return }
    if (-not $settings.Layouts) { $settings | Add-Member -NotePropertyName Layouts -NotePropertyValue ([pscustomobject]@{}) -Force }
    $settings.Layouts | Add-Member -NotePropertyName $script:DocKey -NotePropertyValue ([pscustomobject]@{ Doc = $script:DocName; Groups = (Get-Layout).Groups }) -Force
    Save-Settings
}

function Get-GroupList { param($Parent) if ($Parent) { $Parent.Groups } else { (Get-Layout).Groups } }

function Find-Group {
    param([string]$Id, $List)
    if ($null -eq $List) { $List = (Get-Layout).Groups }
    foreach ($g in $List) {
        if ($g.Id -eq $Id) { return $g }
        $r = Find-Group $Id $g.Groups
        if ($r) { return $r }
    }
    return $null
}

function Find-GroupContainer {
    # liefert die Liste (ArrayList), in der die Gruppe liegt
    param([string]$Id, $List)
    if ($null -eq $List) { $List = (Get-Layout).Groups }
    foreach ($g in $List) {
        if ($g.Id -eq $Id) { return , $List }
        $r = Find-GroupContainer $Id $g.Groups
        if ($r) { return , $r }
    }
    return $null
}

function Find-GroupOfConn {
    param([string]$ConnId, $List)
    if ($null -eq $List) { $List = (Get-Layout).Groups }
    foreach ($g in $List) {
        if ($g.Items -contains $ConnId) { return $g }
        $r = Find-GroupOfConn $ConnId $g.Groups
        if ($r) { return $r }
    }
    return $null
}

function Get-GroupsFlat {
    param($List, [int]$Depth = 0, [string]$Prefix = '')
    if ($null -eq $List) { $List = (Get-Layout).Groups }
    foreach ($g in $List) {
        $path = if ($Prefix) { "$Prefix › $($g.Name)" } else { $g.Name }
        [pscustomobject]@{ Group = $g; Depth = $Depth; Path = $path }
        Get-GroupsFlat $g.Groups ($Depth + 1) $path
    }
}

function Get-GroupConnIds {
    # alle Verbindungen der Gruppe inkl. Untergruppen, in Anzeige-Reihenfolge
    param($g)
    foreach ($i in $g.Items) { $i }
    foreach ($c in $g.Groups) { Get-GroupConnIds $c }
}

function Get-AllGroupedIds {
    $set = New-Object 'System.Collections.Generic.HashSet[string]'
    foreach ($g in (Get-Layout).Groups) { foreach ($i in (Get-GroupConnIds $g)) { [void]$set.Add($i) } }
    return , $set
}

function Get-ListIndex {
    # Index per Wert-Vergleich (robust gegen PowerShell-Objekthüllen)
    param($List, $Value)
    for ($i = 0; $i -lt $List.Count; $i++) {
        if ([object]::ReferenceEquals($List[$i], $Value) -or ("$($List[$i])" -eq "$Value" -and -not ($Value -is [hashtable]))) { return $i }
    }
    return -1
}

function Remove-ConnFromGroups {
    param([string]$ConnId, $List)
    if ($null -eq $List) { $List = (Get-Layout).Groups }
    foreach ($g in $List) {
        for ($i = $g.Items.Count - 1; $i -ge 0; $i--) { if ("$($g.Items[$i])" -eq $ConnId) { $g.Items.RemoveAt($i) } }
        Remove-ConnFromGroups $ConnId $g.Groups
    }
}

function Test-GroupIsDescendant {
    param($Ancestor, [string]$Id)
    foreach ($c in $Ancestor.Groups) { if ($c.Id -eq $Id -or (Test-GroupIsDescendant $c $Id)) { return $true } }
    return $false
}

function Move-ConnsToGroup {
    param([string[]]$ConnIds, [string]$GroupId, [string]$BeforeConnId)
    foreach ($id in $ConnIds) { Remove-ConnFromGroups $id }
    if ($GroupId -and $GroupId -ne $script:NoneGroupId) {
        $g = Find-Group $GroupId
        if (-not $g) { return }
        $idx = if ($BeforeConnId) { Get-ListIndex $g.Items $BeforeConnId } else { -1 }
        foreach ($id in $ConnIds) {
            if ($idx -ge 0) { $g.Items.Insert($idx, [string]$id); $idx++ } else { [void]$g.Items.Add([string]$id) }
        }
    }
    Save-Layout
}

function Move-GroupTo {
    param([string]$GroupId, [string]$TargetGroupId, [switch]$AsChild)
    if ($GroupId -eq $TargetGroupId) { return }
    $g = Find-Group $GroupId; $t = Find-Group $TargetGroupId
    if (-not $g -or -not $t) { return }
    if (Test-GroupIsDescendant $g $TargetGroupId) { Show-Toast 'Eine Gruppe kann nicht in ihre eigene Untergruppe verschoben werden'; return }
    $src = Find-GroupContainer $GroupId
    $src.RemoveAt((Get-ListIndex $src $g))
    if ($AsChild) {
        [void]$t.Groups.Add($g); $t.Expanded = $true
    } else {
        $dst = Find-GroupContainer $TargetGroupId
        $dst.Insert((Get-ListIndex $dst $t), $g)
    }
    Save-Layout
}

function Move-InList {
    param($List, $Item, [int]$Delta)
    $i = Get-ListIndex $List $Item
    $j = $i + $Delta
    if ($i -lt 0 -or $j -lt 0 -or $j -ge $List.Count) { return }
    $List.RemoveAt($i); $List.Insert($j, $Item)
    Save-Layout
}

function Set-GroupExpanded {
    param([string]$Id, [bool]$Value)
    $g = Find-Group $Id
    if ($g -and $g.Expanded -ne $Value) { $g.Expanded = $Value; Save-Layout }
}

function Test-InCustomScope {
    param($e)
    if (-not $script:SelectedGroup) { return $true }
    if ($script:SelectedGroup -eq $script:NoneGroupId) { return -not (Get-AllGroupedIds).Contains($e.Id) }
    $g = Find-Group $script:SelectedGroup
    if (-not $g) { return $true }
    return (@(Get-GroupConnIds $g) -contains $e.Id)
}

function Get-CustomScopeEntries {
    param([object[]]$Filtered)
    $order = @{}
    $n = 0
    if ($script:SelectedGroup -and $script:SelectedGroup -ne $script:NoneGroupId) {
        $g = Find-Group $script:SelectedGroup
        if (-not $g) { $script:SelectedGroup = $null }
    }
    if ($script:SelectedGroup -eq $script:NoneGroupId) {
        $grouped = Get-AllGroupedIds
        return ($Filtered | Where-Object { -not $grouped.Contains($_.Id) })
    }
    $ids = if ($script:SelectedGroup) { @(Get-GroupConnIds (Find-Group $script:SelectedGroup)) }
           else { @((Get-Layout).Groups | ForEach-Object { Get-GroupConnIds $_ }) }
    foreach ($i in $ids) { if (-not $order.ContainsKey($i)) { $order[$i] = $n++ } }
    if ($script:SelectedGroup) {
        return ($Filtered | Where-Object { $order.ContainsKey($_.Id) } | Sort-Object { $order[$_.Id] })
    }
    # Alles: zuerst in Gruppen-Reihenfolge, danach nicht zugeordnete
    return ($Filtered | Sort-Object @{ Expression = { if ($order.ContainsKey($_.Id)) { $order[$_.Id] } else { [int]::MaxValue } } }, Path, Name)
}

function Get-CustomScopeLabel {
    if (-not $script:SelectedGroup) { return '' }
    if ($script:SelectedGroup -eq $script:NoneGroupId) { return ' in »Nicht zugeordnet«' }
    $g = Find-Group $script:SelectedGroup
    if ($g) { return " in »$($g.Name)«" } else { return '' }
}

function New-GroupNode {
    param($g, [int]$Count, [bool]$IsNone)
    $n = New-Object System.Windows.Controls.TreeViewItem
    $n.Tag = @{ Kind = 'Group'; Id = $(if ($IsNone) { $script:NoneGroupId } else { $g.Id }); Name = $(if ($IsNone) { 'Nicht zugeordnet' } else { $g.Name }) }
    $glyph = if ($IsNone) { [string][char]0xE8F4 } else { [string][char]0xE8B7 }
    $n.Header = Get-Base (New-TreeHeader $glyph $(if ($IsNone) { 'Muted' } else { 'Accent' }) $n.Tag.Name $null $Count $true $IsNone)
    return $n
}

function New-ConnLeaf {
    param($e, [string]$GroupId)
    $leaf = New-Object System.Windows.Controls.TreeViewItem
    $leaf.Header = Get-Base (New-TreeHeader $e.IconGlyph $e.IconColor $(if ($e.IsFav) { "★ $($e.Name)" } else { $e.Name }) $e.Host $null $false $false $e.IconImage)
    $leaf.Tag = @{ Kind = 'Entry'; Entry = $e; GroupId = $GroupId }
    return $leaf
}

function Build-CustomTree {
    param([object[]]$Entries, [bool]$ExpandAll)
    $script:Rebuilding = $true
    try {
        $tv = $ui.TreeFolders
        $tv.Items.Clear()
        $byId = @{}
        foreach ($e in $Entries) { if ($e.Id) { $byId[$e.Id] = $e } }
        $searching = $ExpandAll
        $script:CustomSelNode = $null

        $addGroup = $null
        $addGroup = {
            param($g, $parentItems)
            # Anzahl inkl. Untergruppen (nur Treffer der aktuellen Suche/Filter)
            $cnt = @(Get-GroupConnIds $g | Where-Object { $byId.ContainsKey($_) }).Count
            if ($searching -and $cnt -eq 0) { return }
            $node = New-GroupNode $g $cnt $false
            $node.IsExpanded = $searching -or $g.Expanded
            [void]$parentItems.Add($node)
            if ($script:SelectedGroup -eq $g.Id) { $script:CustomSelNode = $node }
            foreach ($c in $g.Groups) { & $addGroup $c $node.Items }
            foreach ($id in $g.Items) {
                if ($byId.ContainsKey($id)) { [void]$node.Items.Add((Get-Base (New-ConnLeaf $byId[$id] $g.Id))) }
            }
        }
        foreach ($g in (Get-Layout).Groups) { & $addGroup $g $tv.Items }

        # Nicht zugeordnete Verbindungen
        $grouped = Get-AllGroupedIds
        $rest = @($Entries | Where-Object { -not $grouped.Contains($_.Id) })
        if ($rest.Count -or -not $searching) {
            $none = New-GroupNode $null $rest.Count $true
            $none.IsExpanded = $searching -or ((Get-Layout).Groups.Count -eq 0)
            foreach ($e in $rest) { [void]$none.Items.Add((Get-Base (New-ConnLeaf $e $script:NoneGroupId))) }
            [void]$tv.Items.Add($none)
            if ($script:SelectedGroup -eq $script:NoneGroupId) { $script:CustomSelNode = $none }
        }
        if ($script:CustomSelNode) { $script:CustomSelNode.IsSelected = $true } elseif ($script:SelectedGroup) { $script:SelectedGroup = $null }
    } finally {
        $script:Rebuilding = $false
    }
}

function Update-ViewSwitch {
    $isConn = ($script:ActiveTab -eq 'Conn')
    $custom = Test-CustomView
    $ui.PnlViewSwitch.Visibility = if ($isConn -and -not $script:AllDocsMode) { 'Visible' } else { 'Collapsed' }
    $ui.BtnViewRoyal.Style  = $window.Resources[$(if ($custom) { 'TabOff' } else { 'TabOn' })]
    $ui.BtnViewCustom.Style = $window.Resources[$(if ($custom) { 'TabOn' } else { 'TabOff' })]
    $ui.BtnNewGroup.Visibility = if ($custom) { 'Visible' } else { 'Collapsed' }
    $ui.TxtTreeTitle.Text = if ($custom) { 'Gruppen' } else { 'Ordner' }
}

function Set-ConnView {
    param([ValidateSet('Royal', 'Custom')][string]$View)
    $settings.ConnView = $View
    Save-Settings
    $script:SelectedGroup = $null
    $script:SelectedFolder = '\'
    Update-ViewSwitch
    Update-View
    if ($View -eq 'Custom' -and (Get-Layout).Groups.Count -eq 0) {
        Show-Toast 'Rechtsklick → »Neue Gruppe« oder »Ordnerstruktur aus Royal TS übernehmen«'
    }
}

$script:InputXaml = @'
<Border xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Padding="22,18" Width="420">
  <StackPanel>
    <TextBlock x:Name="TxtInTitle" FontSize="17" FontWeight="SemiBold" Margin="0,0,0,12"/>
    <TextBlock x:Name="TxtInLabel" Style="{DynamicResource Label}"/>
    <TextBox x:Name="TxtIn" Margin="0,0,0,16"/>
    <StackPanel Orientation="Horizontal" HorizontalAlignment="Right">
      <Button Content="Abbrechen" IsCancel="True" Margin="0,0,8,0"/>
      <Button x:Name="BtnInOk" Content="OK" Style="{DynamicResource Primary}" IsDefault="True"/>
    </StackPanel>
  </StackPanel>
</Border>
'@

function Show-InputDialog {
    param([string]$Title, [string]$Label, [string]$Default = '')
    $dlg = New-ThemedDialog "RoyalLauncher – $Title" $script:InputXaml
    $script:InDlg = @{ Win = $dlg; Box = $dlg.Content.FindName('TxtIn') }
    $dlg.Content.FindName('TxtInTitle').Text = $Title
    $dlg.Content.FindName('TxtInLabel').Text = $Label
    $script:InDlg.Box.Text = $Default
    $dlg.Content.FindName('BtnInOk').Add_Click({ if ($script:InDlg.Box.Text.Trim()) { $script:InDlg.Win.DialogResult = $true } })
    $dlg.Add_ContentRendered({ $script:InDlg.Box.Focus() | Out-Null; $script:InDlg.Box.SelectAll() })
    if ($dlg.ShowDialog()) { return $script:InDlg.Box.Text.Trim() }
    return $null
}

function Add-NewGroup {
    param([string]$ParentId, [string[]]$WithConns)
    $name = Show-InputDialog 'Neue Gruppe' 'Bezeichnung der Gruppe' ''
    if (-not $name) { return }
    $g = New-GroupModel $name
    if ($ParentId -and $ParentId -ne $script:NoneGroupId) {
        $p = Find-Group $ParentId
        if ($p) { [void]$p.Groups.Add($g); $p.Expanded = $true } else { [void](Get-Layout).Groups.Add($g) }
    } else {
        [void](Get-Layout).Groups.Add($g)
    }
    if ($WithConns) { Move-ConnsToGroup $WithConns $g.Id } else { Save-Layout }
    $script:SelectedGroup = $g.Id
    Update-View
    Show-Toast "Gruppe »$name« angelegt"
}

function Import-RoyalFoldersAsGroups {
    if ((Get-Layout).Groups.Count -gt 0) {
        $r = [System.Windows.MessageBox]::Show("Es gibt bereits eigene Gruppen. Royal-TS-Ordner zusätzlich als Gruppen anlegen?`n(Bereits zugeordnete Verbindungen bleiben, wo sie sind.)", 'RoyalLauncher', 'YesNo', 'Question')
        if ("$r" -ne 'Yes') { return }
    }
    $grouped = Get-AllGroupedIds
    $byPath = @{}
    foreach ($c in ($script:ConnEntries | Sort-Object Path, Name)) {
        if (-not $c.Id -or $grouped.Contains($c.Id)) { continue }
        $parts = @($c.Path.Trim('\') -split '\\' | Where-Object { $_ })
        if ($parts.Count -eq 0) { continue }
        $list = (Get-Layout).Groups; $key = ''; $g = $null
        foreach ($part in $parts) {
            $key = "$key\$part"
            if (-not $byPath.ContainsKey($key)) {
                $ng = New-GroupModel $part; $ng.Expanded = $false
                [void]$list.Add($ng); $byPath[$key] = $ng
            }
            $g = $byPath[$key]; $list = $g.Groups
        }
        [void]$g.Items.Add([string]$c.Id)
    }
    Save-Layout
    Update-View
    Show-Toast 'Ordnerstruktur als eigene Gruppen übernommen – jetzt frei anpassbar'
}

function Get-SelectedConnIds {
    @($ui.GridConn.SelectedItems | ForEach-Object { $_.Id } | Where-Object { $_ })
}

function New-MenuItem {
    param([string]$Header, [scriptblock]$OnClick, $Tag, [bool]$Enabled = $true)
    $mi = New-Object System.Windows.Controls.MenuItem
    $mi.Header = $Header; $mi.Tag = $Tag; $mi.IsEnabled = $Enabled
    if ($OnClick) { $mi.Add_Click($OnClick) }
    return $mi
}

function Add-MoveToMenu {
    # Untermenü "Verschieben nach" mit allen Gruppen
    param($Parent, [string[]]$ConnIds)
    $script:MenuConnIds = $ConnIds
    foreach ($f in @(Get-GroupsFlat)) {
        $label = ('    ' * $f.Depth) + $f.Group.Name
        [void]$Parent.Items.Add((New-MenuItem $label { param($s, $e) Move-ConnsToGroup $script:MenuConnIds $s.Tag; Update-View } $f.Group.Id))
    }
    if ($Parent.Items.Count) { [void]$Parent.Items.Add((New-Object System.Windows.Controls.Separator)) }
    [void]$Parent.Items.Add((New-MenuItem 'Neue Gruppe …' { Add-NewGroup '' $script:MenuConnIds } $null))
    [void]$Parent.Items.Add((New-MenuItem 'Keine Gruppe' { Move-ConnsToGroup $script:MenuConnIds $null; Update-View } $null))
}

function Build-TreeContextMenu {
    $cm = $ui.TreeFolders.ContextMenu
    $cm.Items.Clear()
    if (-not (Test-CustomView)) {
        if ($script:ActiveTab -eq 'Conn') { [void]$cm.Items.Add((New-MenuItem 'Zu eigenen Gruppen wechseln' { Set-ConnView 'Custom' } $null)) }
        return
    }
    $item = $ui.TreeFolders.SelectedItem
    $tag = if ($item) { $item.Tag } else { $null }
    if ($tag -and $tag.Kind -eq 'Group' -and $tag.Id -ne $script:NoneGroupId) {
        $script:MenuGroupId = $tag.Id
        [void]$cm.Items.Add((New-MenuItem 'Untergruppe anlegen …' { Add-NewGroup $script:MenuGroupId } $null))
        [void]$cm.Items.Add((New-MenuItem 'Umbenennen …' {
            $g = Find-Group $script:MenuGroupId
            $n = Show-InputDialog 'Gruppe umbenennen' 'Neue Bezeichnung' $g.Name
            if ($n) { $g.Name = $n; Save-Layout; Update-View }
        } $null))
        [void]$cm.Items.Add((New-MenuItem 'Nach oben' { $g = Find-Group $script:MenuGroupId; Move-InList (Find-GroupContainer $script:MenuGroupId) $g -1; Update-View } $null))
        [void]$cm.Items.Add((New-MenuItem 'Nach unten' { $g = Find-Group $script:MenuGroupId; Move-InList (Find-GroupContainer $script:MenuGroupId) $g 1; Update-View } $null))
        $mv = New-MenuItem 'Verschieben in' $null $null
        $self = Find-Group $script:MenuGroupId
        foreach ($f in @(Get-GroupsFlat)) {
            if ($f.Group.Id -eq $self.Id -or (Test-GroupIsDescendant $self $f.Group.Id)) { continue }
            [void]$mv.Items.Add((New-MenuItem (('    ' * $f.Depth) + $f.Group.Name) { param($s, $e) Move-GroupTo $script:MenuGroupId $s.Tag -AsChild; Update-View } $f.Group.Id))
        }
        [void]$mv.Items.Add((New-Object System.Windows.Controls.Separator))
        [void]$mv.Items.Add((New-MenuItem 'Oberste Ebene' {
            $g = Find-Group $script:MenuGroupId; $l = Find-GroupContainer $script:MenuGroupId; $l.RemoveAt((Get-ListIndex $l $g)); [void](Get-Layout).Groups.Add($g); Save-Layout; Update-View
        } $null))
        [void]$cm.Items.Add($mv)
        [void]$cm.Items.Add((New-Object System.Windows.Controls.Separator))
        [void]$cm.Items.Add((New-MenuItem 'Gruppe löschen (Verbindungen bleiben erhalten)' {
            $g = Find-Group $script:MenuGroupId
            $r = [System.Windows.MessageBox]::Show("Gruppe »$($g.Name)« und ihre Untergruppen löschen?`nDie Verbindungen selbst bleiben erhalten und landen unter »Nicht zugeordnet«.", 'RoyalLauncher', 'YesNo', 'Question')
            if ("$r" -eq 'Yes') { $l = Find-GroupContainer $script:MenuGroupId; $l.RemoveAt((Get-ListIndex $l $g)); $script:SelectedGroup = $null; Save-Layout; Update-View }
        } $null))
        [void]$cm.Items.Add((New-Object System.Windows.Controls.Separator))
    } elseif ($tag -and $tag.Kind -eq 'Entry') {
        $script:MenuConnId = $tag.Entry.Id
        $script:MenuConnGroup = $tag.GroupId
        [void]$cm.Items.Add((New-MenuItem 'Verbinden' { Start-SelectedConnection } $null))
        [void]$cm.Items.Add((New-MenuItem $(if ($tag.Entry.IsFav) { '☆ Favorit entfernen' } else { '★ Als Favorit markieren' }) { Toggle-ConnFav @($script:MenuConnId) } $null))
        [void]$cm.Items.Add((New-MenuItem 'Symbol ändern …' { Show-IconPicker @($script:MenuConnId) } $null))
        $mv = New-MenuItem 'Verschieben nach' $null $null
        Add-MoveToMenu $mv @($tag.Entry.Id)
        [void]$cm.Items.Add($mv)
        $inGroup = $tag.GroupId -and $tag.GroupId -ne $script:NoneGroupId
        [void]$cm.Items.Add((New-MenuItem 'Nach oben' { $g = Find-Group $script:MenuConnGroup; Move-InList $g.Items $script:MenuConnId -1; Update-View } $null $inGroup))
        [void]$cm.Items.Add((New-MenuItem 'Nach unten' { $g = Find-Group $script:MenuConnGroup; Move-InList $g.Items $script:MenuConnId 1; Update-View } $null $inGroup))
        [void]$cm.Items.Add((New-MenuItem 'Aus Gruppe entfernen' { Move-ConnsToGroup @($script:MenuConnId) $null; Update-View } $null $inGroup))
        [void]$cm.Items.Add((New-Object System.Windows.Controls.Separator))
    }
    [void]$cm.Items.Add((New-MenuItem 'Neue Gruppe …' { Add-NewGroup '' } $null))
    [void]$cm.Items.Add((New-MenuItem 'Ordnerstruktur aus Royal TS übernehmen' { Import-RoyalFoldersAsGroups } $null))
    [void]$cm.Items.Add((New-MenuItem 'Alle Gruppen aufklappen' { foreach ($f in @(Get-GroupsFlat)) { $f.Group.Expanded = $true }; Save-Layout; Update-View } $null))
    [void]$cm.Items.Add((New-MenuItem 'Alle Gruppen zuklappen' { foreach ($f in @(Get-GroupsFlat)) { $f.Group.Expanded = $false }; Save-Layout; Update-View } $null))
}

function Build-GridContextMenu {
    param($Target)
    if (-not $Target) { $Target = $ui.GridConn }
    $cm = $Target.ContextMenu
    $cm.Items.Clear()
    $ids = Get-SelectedConnIds
    if (-not $ids.Count) { return }
    [void]$cm.Items.Add((New-MenuItem 'Verbinden' { Start-SelectedConnection } $null ($ids.Count -eq 1)))
    [void]$cm.Items.Add((New-MenuItem 'Verbinden als …' { Start-SelectedConnection -Choose } $null ($ids.Count -eq 1)))
    [void]$cm.Items.Add((New-Object System.Windows.Controls.Separator))
    $mv = New-MenuItem $(if ($ids.Count -gt 1) { "$($ids.Count) Verbindungen zu Gruppe hinzufügen" } else { 'Zu Gruppe hinzufügen' }) $null $null
    Add-MoveToMenu $mv $ids
    [void]$cm.Items.Add($mv)
    [void]$cm.Items.Add((New-Object System.Windows.Controls.Separator))
    $script:MenuConnIds = $ids
    $allFav = -not (@($script:ConnEntries | Where-Object { $ids -contains $_.Id -and -not $_.IsFav }).Count)
    [void]$cm.Items.Add((New-MenuItem $(if ($allFav) { '☆ Favorit entfernen' } else { '★ Als Favorit markieren' }) { Toggle-ConnFav $script:MenuConnIds } $null))
    [void]$cm.Items.Add((New-MenuItem 'Symbol ändern …' { Show-IconPicker $script:MenuConnIds } $null))
}

# ---- Drag & Drop
$script:DragStart = $null
$script:DragPayload = $null

function Start-DragIfMoved {
    param($Source, $e)
    if (-not $script:DragStart -or -not $script:DragPayload) { return }
    if ($e.LeftButton -ne 'Pressed') { $script:DragStart = $null; return }
    $pos = $e.GetPosition($null)
    if ([Math]::Abs($pos.X - $script:DragStart.X) -lt [System.Windows.SystemParameters]::MinimumHorizontalDragDistance -and
        [Math]::Abs($pos.Y - $script:DragStart.Y) -lt [System.Windows.SystemParameters]::MinimumVerticalDragDistance) { return }
    $payload = $script:DragPayload
    $script:DragStart = $null; $script:DragPayload = $null
    $data = New-Object System.Windows.DataObject('RoyalLauncherDrag', $payload)
    [void][System.Windows.DragDrop]::DoDragDrop($Source, $data, [System.Windows.DragDropEffects]::Move)
}

function Invoke-TreeDrop {
    param($e)
    $payload = [string]$e.Data.GetData('RoyalLauncherDrag')
    if (-not $payload) { return }
    $target = Find-Ancestor $e.OriginalSource ([System.Windows.Controls.TreeViewItem])
    $tTag = if ($target) { $target.Tag } else { $null }
    if ($payload -like 'conn:*') {
        $ids = @($payload.Substring(5) -split ',' | Where-Object { $_ })
        if (-not $tTag) { Move-ConnsToGroup $ids $null }
        elseif ($tTag.Kind -eq 'Group') { Move-ConnsToGroup $ids $tTag.Id }
        elseif ($tTag.Kind -eq 'Entry') {
            if ($ids -contains $tTag.Entry.Id) { return }
            Move-ConnsToGroup $ids $tTag.GroupId $tTag.Entry.Id
        }
    } elseif ($payload -like 'group:*') {
        $gid = $payload.Substring(6)
        if ($tTag -and $tTag.Kind -eq 'Group' -and $tTag.Id -ne $script:NoneGroupId) {
            $asChild = ([System.Windows.Input.Keyboard]::Modifiers -band [System.Windows.Input.ModifierKeys]::Control) -ne 0
            Move-GroupTo $gid $tTag.Id -AsChild:$asChild
        } elseif (-not $tTag -or $tTag.Id -eq $script:NoneGroupId) {
            $g = Find-Group $gid
            if ($g) { $l = Find-GroupContainer $gid; $l.RemoveAt((Get-ListIndex $l $g)); [void](Get-Layout).Groups.Add($g); Save-Layout }
        }
    }
    Update-View
}

# ================================================================ Symbole, Favoriten-Verbindungen, Kacheln
# Symbol-Katalog: Segoe Fluent / MDL2 Glyphen + Farbe
$script:IconCatalog = [ordered]@{
    dc       = @{ G = 0xE77B; L = 'Domain Controller';        C = '#2563EB' }
    users    = @{ G = 0xE716; L = 'Benutzer / Gruppen';        C = '#7C3AED' }
    admin    = @{ G = 0xE7EF; L = 'Administration';            C = '#4F46E5' }
    mail     = @{ G = 0xE715; L = 'Exchange / Mail';           C = '#0EA5E9' }
    rds      = @{ G = 0xE7F4; L = 'Terminalserver / RDS';      C = '#0D9488' }
    server   = @{ G = 0xE7F4; L = 'Server (allgemein)';        C = '#64748B' }
    client   = @{ G = 0xE7F8; L = 'Client / Notebook';         C = '#64748B' }
    file     = @{ G = 0xE8B7; L = 'Fileserver';                C = '#D97706' }
    docs     = @{ G = 0xE8A5; L = 'Dokumente / DMS';           C = '#B45309' }
    db       = @{ G = 0xE8F1; L = 'Datenbank / SQL';           C = '#9333EA' }
    web      = @{ G = 0xE774; L = 'Webserver / Portal';        C = '#0284C7' }
    print    = @{ G = 0xE749; L = 'Druckserver';               C = '#475569' }
    cloud    = @{ G = 0xE753; L = 'Cloud / M365';              C = '#0EA5E9' }
    network  = @{ G = 0xE839; L = 'Netzwerk / Switch';         C = '#16A34A' }
    wifi     = @{ G = 0xE701; L = 'WLAN';                      C = '#22C55E' }
    firewall = @{ G = 0xEA18; L = 'Firewall / Security';       C = '#DC2626' }
    pki      = @{ G = 0xE72E; L = 'Zertifikate / PKI';         C = '#CA8A04' }
    key      = @{ G = 0xE8D7; L = 'Schlüssel / Tresor';        C = '#D97706' }
    linux    = @{ G = 0xE756; L = 'Linux / Konsole';           C = '#6B7280' }
    dev      = @{ G = 0xE943; L = 'Entwicklung';               C = '#0891B2' }
    mgmt     = @{ G = 0xE713; L = 'Hypervisor / Management';   C = '#4B5563' }
    phone    = @{ G = 0xE717; L = 'Telefonie';                 C = '#059669' }
    camera   = @{ G = 0xE722; L = 'Kamera / NVR';              C = '#E11D48' }
    backup   = @{ G = 0xE81C; L = 'Backup';                    C = '#15803D' }
    sync     = @{ G = 0xE895; L = 'Replikation / Sync';        C = '#0F766E' }
    finance  = @{ G = 0xE8EF; L = 'Buchhaltung / DATEV';       C = '#65A30D' }
    chat     = @{ G = 0xE8BD; L = 'Chat / Teams';              C = '#6366F1' }
    power    = @{ G = 0xE7E8; L = 'USV / Strom';               C = '#F97316' }
    site     = @{ G = 0xE80F; L = 'Standort / Filiale';        C = '#0369A1' }
    warn     = @{ G = 0xE7BA; L = 'Achtung / Altsystem';       C = '#F59E0B' }
}

# Automatische Zuordnung anhand von Name/Host (erste passende Regel gewinnt)
$script:IconRules = @(
    [pscustomobject]@{ K = 'dc'; R = '(^|[^a-z])(a?dc|pdc|domaincontroller)\d*([^a-z]|$)|domain.?controller' }
    [pscustomobject]@{ K = 'mail'; R = 'exch|(^|[^a-z])(ex|mx)\d|mail|smtp|owa' }
    [pscustomobject]@{ K = 'db'; R = 'sql|(^|[^a-z])db\d|datenbank|database|oracle|mariadb|postgres' }
    [pscustomobject]@{ K = 'rds'; R = '(^|[^a-z])(rds|rdsh|rdgw|ts)\d*([^a-z]|$)|terminal|citrix|(^|[^a-z])ctx|xenapp|avd' }
    [pscustomobject]@{ K = 'file'; R = '(^|[^a-z])(fs|nas|dfs)\d*([^a-z]|$)|file|datei|synology|qnap' }
    [pscustomobject]@{ K = 'print'; R = 'print|(^|[^a-z])prn|drucker' }
    [pscustomobject]@{ K = 'firewall'; R = '(^|[^a-z])fw\d*([^a-z]|$)|firewall|sophos|fortigate|pfsense|opnsense|utm|watchguard' }
    [pscustomobject]@{ K = 'backup'; R = 'backup|veeam|(^|[^a-z])bkp|sicherung' }
    [pscustomobject]@{ K = 'camera'; R = 'nvr|frigate|kamera|camera|(^|[^a-z])cam\d*([^a-z]|$)|video' }
    [pscustomobject]@{ K = 'phone'; R = '(^|[^a-z])tel|pbx|3cx|voip|starface|telefon' }
    [pscustomobject]@{ K = 'finance'; R = 'datev|lexware|finanz|buchhaltung' }
    [pscustomobject]@{ K = 'pki'; R = '(^|[^a-z])(ca|pki)\d*([^a-z]|$)|cert|zertifikat' }
    [pscustomobject]@{ K = 'mgmt'; R = 'esx|vcenter|hyper-?v|(^|[^a-z])hv\d|proxmox|(^|[^a-z])pve|idrac|ilo|ipmi|xclarity' }
    [pscustomobject]@{ K = 'network'; R = '(^|[^a-z])(sw|core)\d*([^a-z]|$)|switch|router|unifi|meraki|aruba' }
    [pscustomobject]@{ K = 'cloud'; R = 'azure|m365|office365|entra|intune|sharepoint' }
    [pscustomobject]@{ K = 'docs'; R = 'dms|elo|docuware|d\.velop|archiv' }
    [pscustomobject]@{ K = 'power'; R = 'usv|ups|apc' }
)

function Get-AutoIconKey {
    param($c)
    $txt = ("$($c.Name) $($c.Host)").ToLowerInvariant()
    foreach ($r in $script:IconRules) { if ($txt -match $r.R) { return $r.K } }
    switch ($c.Proto) { 'SSH' { return 'linux' } 'Web' { return 'web' } default { return 'server' } }
}

function Get-ConnIconSetting {
    param([string]$Id)
    if (-not $Id -or -not $settings.ConnIcons) { return $null }
    $p = $settings.ConnIcons.PSObject.Properties[$Id]
    if ($p) { return [string]$p.Value }
    return $null
}

function Get-ConnFavSet {
    $set = New-Object 'System.Collections.Generic.HashSet[string]'
    foreach ($i in @($settings.ConnFavs)) { if ($i) { [void]$set.Add([string]$i) } }
    return , $set
}

function Update-ConnDecor {
    param($c, $FavSet)
    if (-not $FavSet) { $FavSet = Get-ConnFavSet }
    $key = Get-ConnIconSetting $c.Id
    if (-not $key) { $key = if ($settings.AutoIcons) { Get-AutoIconKey $c } else { switch ($c.Proto) { 'SSH' { 'linux' } 'Web' { 'web' } default { 'server' } } } }
    $c.IconKey = $key
    if ($key -like 'file:*' -and (Test-Path -LiteralPath $key.Substring(5))) {
        $c.IconImage = $key.Substring(5); $c.ImageVis = 'Visible'; $c.GlyphVis = 'Collapsed'
        $c.IconGlyph = [string][char]0xE7F4; $c.IconColor = '#64748B'; $c.IconBg = '#1464748B'
    } else {
        if (-not $script:IconCatalog.Contains($key)) { $key = 'server' }
        $ic = $script:IconCatalog[$key]
        $c.IconGlyph = [string][char]$ic.G; $c.IconColor = $ic.C
        $c.IconBg = '#22' + $ic.C.Substring(1)
        $c.IconImage = $null; $c.ImageVis = 'Collapsed'; $c.GlyphVis = 'Visible'
    }
    $c.IsFav = $FavSet.Contains([string]$c.Id)
    $c.StarGlyph = if ($c.IsFav) { [string][char]0xE735 } else { [string][char]0xE734 }
    $c.StarOpacity = if ($c.IsFav) { 1.0 } else { 0.35 }
}

function Get-SelectedConnIdsSafe { $ids = Get-SelectedConnIds; return , $ids }

function Restore-ConnSelection {
    param([string[]]$Ids)
    if (-not $Ids -or -not $Ids.Count) { return }
    $script:SyncingSel = $true
    try {
        $items = @($ui.GridConn.ItemsSource | Where-Object { $Ids -contains $_.Id })
        $ui.GridConn.SelectedItems.Clear(); $ui.LstTiles.SelectedItems.Clear()
        foreach ($it in $items) { [void]$ui.GridConn.SelectedItems.Add($it); [void]$ui.LstTiles.SelectedItems.Add($it) }
        if ($items.Count) { Update-ConnDetail $items[0] }
    } finally { $script:SyncingSel = $false }
}

function Toggle-ConnFav {
    param([string[]]$Ids)
    $set = Get-ConnFavSet
    $allFav = -not (@($Ids | Where-Object { -not $set.Contains($_) }).Count)
    foreach ($i in $Ids) { if ($allFav) { [void]$set.Remove($i) } else { [void]$set.Add($i) } }
    $favArr = New-Object 'string[]' $set.Count
    $set.CopyTo($favArr)
    $settings | Add-Member -NotePropertyName ConnFavs -NotePropertyValue ([object[]]$favArr) -Force
    Save-Settings
    foreach ($c in $script:ConnEntries) { if ($Ids -contains $c.Id) { Update-ConnDecor $c $set } }
    Update-View
    Restore-ConnSelection $Ids
    Show-Toast $(if ($allFav) { 'Favorit entfernt' } else { '★ Als Favorit markiert – steht jetzt oben' })
}

function Set-ConnIcon {
    param([string[]]$Ids, [string]$Key)
    if (-not $settings.ConnIcons) { $settings | Add-Member -NotePropertyName ConnIcons -NotePropertyValue ([pscustomobject]@{}) -Force }
    foreach ($i in $Ids) {
        if ($Key) { $settings.ConnIcons | Add-Member -NotePropertyName $i -NotePropertyValue $Key -Force }
        elseif ($settings.ConnIcons.PSObject.Properties[$i]) { $settings.ConnIcons.PSObject.Properties.Remove($i) }
    }
    Save-Settings
    $set = Get-ConnFavSet
    foreach ($c in $script:ConnEntries) { if ($Ids -contains $c.Id) { Update-ConnDecor $c $set } }
    Update-View
    Restore-ConnSelection $Ids
}

function Set-ConnLayout {
    param([ValidateSet('List', 'Tiles')][string]$Mode)
    $ids = Get-SelectedConnIds
    $settings.ConnLayoutMode = $Mode
    Save-Settings
    Set-ActiveTab 'Conn'
    Restore-ConnSelection $ids
}

$script:IconPickerXaml = @'
<Border xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Padding="20,16" Width="640">
  <StackPanel>
    <TextBlock Text="Symbol wählen" FontSize="17" FontWeight="SemiBold"/>
    <TextBlock x:Name="TxtIpSub" Foreground="{DynamicResource Muted}" Margin="0,2,0,12" TextTrimming="CharacterEllipsis"/>
    <ScrollViewer MaxHeight="430" VerticalScrollBarVisibility="Auto">
      <WrapPanel x:Name="PnlIcons"/>
    </ScrollViewer>
    <Grid Margin="0,14,0,0">
      <Grid.ColumnDefinitions>
        <ColumnDefinition Width="Auto"/>
        <ColumnDefinition Width="Auto"/>
        <ColumnDefinition Width="*"/>
        <ColumnDefinition Width="Auto"/>
      </Grid.ColumnDefinitions>
      <Button x:Name="BtnIpAuto" Content="Automatisch (nach Name)" Margin="0,0,8,0"/>
      <Button Grid.Column="1" x:Name="BtnIpFile" Content="Eigene Bilddatei (.ico/.png) …"/>
      <Button Grid.Column="3" Content="Abbrechen" IsCancel="True"/>
    </Grid>
  </StackPanel>
</Border>
'@

function Show-IconPicker {
    param([string[]]$Ids)
    if (-not $Ids -or -not $Ids.Count) { return }
    $dlg = New-ThemedDialog 'RoyalLauncher – Symbol' $script:IconPickerXaml
    $script:IpDlg = @{ Win = $dlg; Result = $null }
    $first = $script:ConnEntries | Where-Object { $_.Id -eq $Ids[0] } | Select-Object -First 1
    $dlg.Content.FindName('TxtIpSub').Text = if ($Ids.Count -gt 1) { "Für $($Ids.Count) Verbindungen" } else { "Für $($first.Name)  ·  aktuell: $(if ($script:IconCatalog.Contains($first.IconKey)) { $script:IconCatalog[$first.IconKey].L } else { 'eigene Bilddatei' })" }
    $pnl = $dlg.Content.FindName('PnlIcons')
    foreach ($k in $script:IconCatalog.Keys) {
        $ic = $script:IconCatalog[$k]
        $b = New-Object System.Windows.Controls.Button
        $b.Style = $window.Resources['Ghost']
        $b.Width = 112; $b.Height = 84; $b.Margin = '3'; $b.Tag = $k
        $b.BorderThickness = 1
        if ($first -and $first.IconKey -eq $k -and $Ids.Count -eq 1) { $b.SetResourceReference([System.Windows.Controls.Control]::BackgroundProperty, 'AccentLight') }
        $sp = New-Object System.Windows.Controls.StackPanel
        $bg = New-Object System.Windows.Controls.Border
        $bg.Width = 38; $bg.Height = 38; $bg.CornerRadius = 9; $bg.Margin = '0,0,0,6'
        $bg.Background = $script:BrushConv.ConvertFromString('#22' + $ic.C.Substring(1))
        $g = New-Object System.Windows.Controls.TextBlock
        $g.Text = [string][char]$ic.G; $g.FontFamily = $script:IconFont; $g.FontSize = 19
        $g.Foreground = $script:BrushConv.ConvertFromString($ic.C)
        $g.HorizontalAlignment = 'Center'; $g.VerticalAlignment = 'Center'
        $bg.Child = $g
        $t = New-Object System.Windows.Controls.TextBlock
        $t.Text = $ic.L; $t.FontSize = 11; $t.FontWeight = [System.Windows.FontWeights]::Normal
        $t.TextWrapping = 'Wrap'; $t.TextAlignment = 'Center'; $t.HorizontalAlignment = 'Center'
        [void]$sp.Children.Add($bg); [void]$sp.Children.Add($t)
        $b.Content = $sp
        $b.Add_Click({ param($s, $e) $script:IpDlg.Result = [string]$s.Tag; $script:IpDlg.Win.DialogResult = $true })
        [void]$pnl.Children.Add($b)
    }
    $dlg.Content.FindName('BtnIpAuto').Add_Click({ $script:IpDlg.Result = ''; $script:IpDlg.Win.DialogResult = $true })
    $dlg.Content.FindName('BtnIpFile').Add_Click({
        $od = New-Object Microsoft.Win32.OpenFileDialog
        $od.Filter = 'Symbole (*.ico;*.png;*.jpg)|*.ico;*.png;*.jpg|Alle Dateien (*.*)|*.*'
        if ($od.ShowDialog($script:IpDlg.Win)) {
            $dir = Join-Path $settingsDir 'icons'
            if (-not (Test-Path $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
            $dest = Join-Path $dir ([guid]::NewGuid().ToString('N') + [IO.Path]::GetExtension($od.FileName))
            Copy-Item -LiteralPath $od.FileName -Destination $dest -Force
            $script:IpDlg.Result = "file:$dest"; $script:IpDlg.Win.DialogResult = $true
        }
    })
    if ($dlg.ShowDialog()) {
        Set-ConnIcon $Ids $script:IpDlg.Result
        Show-Toast $(if ($script:IpDlg.Result) { 'Symbol geändert' } else { 'Symbol wieder automatisch' })
    }
}

# ---- Kachelansicht: immer nur eine Ebene, Ordner per Klick öffnen
function New-FolderTile {
    param([string]$Name, [int]$Count, $Target, [string]$Glyph = [string][char]0xE8B7, [string]$Color = '#F59E0B')
    [pscustomobject]@{
        Kind = 'Folder'; Id = ''; Name = $Name; Target = $Target
        Host = "$Count Verbindung$(if ($Count -ne 1) { 'en' })"; Username = 'Doppelklick zum Öffnen'; Proto = 'Ordner'; Description = ''
        IconGlyph = $Glyph; IconColor = $Color; IconBg = '#22' + $Color.Substring(1); IconImage = $null
        GlyphVis = 'Visible'; ImageVis = 'Collapsed'
        IsFav = $false; StarGlyph = ''; StarOpacity = 0; StarVis = 'Collapsed'; TileGroup = 'Ordner'
    }
}

function Get-TileItems {
    param([object[]]$Filtered, [bool]$Custom)
    # Ohne Treffer kommt hier $null an – das würde unten einmal als "Verbindung" durchlaufen
    $Filtered = @($Filtered | Where-Object { $_ })
    $searching = [bool]$ui.TxtSearch.Text.Trim() -or [bool]$ui.ChkFavOnly.IsChecked
    $favs = @(); $folders = @(); $conns = @()

    if ($searching) {
        # Bei Suche/Filter: alle Treffer flach anzeigen (im gewählten Ordner bzw. überall)
        $scope = if ($Custom) { @(Get-CustomScopeEntries $Filtered) } else { @($Filtered | Where-Object { Test-InFolder (Get-EPath $_) $script:SelectedFolder }) }
        $favs  = @($scope | Where-Object { $_ -and $_.IsFav })
        $conns = @($scope | Where-Object { $_ -and -not $_.IsFav })
        foreach ($c in $favs) { $c.TileGroup = '★  Favoriten' }
        foreach ($c in $conns) { $c.TileGroup = 'Suchergebnisse' }
        return @($favs + $conns)
    }

    if ($Custom) {
        $byId = @{}; foreach ($c in $Filtered) { if ($c.Id) { $byId["$($c.Id)"] = $c } }
        $gid = $script:SelectedGroup
        if (-not $gid) {
            $favs = @($Filtered | Where-Object { $_.IsFav })
            foreach ($g in (Get-Layout).Groups) {
                $n = @(Get-GroupConnIds $g | Where-Object { $byId.ContainsKey("$_") }).Count
                $folders += New-FolderTile $g.Name $n $g.Id
            }
            $grouped = Get-AllGroupedIds
            $rest = @($Filtered | Where-Object { -not $grouped.Contains("$($_.Id)") }).Count
            if ($rest) { $folders += New-FolderTile 'Nicht zugeordnet' $rest $script:NoneGroupId ([string][char]0xE8F4) '#94A3B8' }
        } elseif ($gid -eq $script:NoneGroupId) {
            $grouped = Get-AllGroupedIds
            $conns = @($Filtered | Where-Object { -not $grouped.Contains("$($_.Id)") })
        } else {
            $g = Find-Group $gid
            if ($g) {
                foreach ($sg in $g.Groups) {
                    $n = @(Get-GroupConnIds $sg | Where-Object { $byId.ContainsKey("$_") }).Count
                    $folders += New-FolderTile $sg.Name $n $sg.Id
                }
                $conns = @($g.Items | Where-Object { $byId.ContainsKey("$_") } | ForEach-Object { $byId["$_"] })
            }
        }
    } else {
        $cur = if ($script:SelectedFolder) { $script:SelectedFolder } else { '\' }
        if ($cur -eq '\') { $favs = @($Filtered | Where-Object { $_.IsFav }) }
        $prefix = if ($cur -eq '\') { '\' } else { $cur + '\' }
        $sub = [ordered]@{}
        foreach ($c in $Filtered) {
            $cp = Get-EPath $c
            if ($cp -eq $cur) { $conns += $c; continue }
            if ($cp.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) {
                $next = ($cp.Substring($prefix.Length) -split '\\')[0]
                if (-not $next) { continue }
                if (-not $sub.Contains($next)) { $sub[$next] = 0 }
                $sub[$next]++
            }
        }
        foreach ($k in ($sub.Keys | Sort-Object)) {
            $target = if ($cur -eq '\') { "\$k" } else { "$cur\$k" }
            $folders += New-FolderTile $k $sub[$k] $target
        }
    }
    foreach ($c in $favs) { $c.TileGroup = '★  Favoriten' }
    foreach ($c in $conns) { $c.TileGroup = 'Verbindungen' }
    # Favoriten auch im eigenen Ordner zeigen, dort aber nicht doppelt wenn wir auf der obersten Ebene sind
    $conns = @($conns | Where-Object { $favs -notcontains $_ })
    return @($favs + $folders + $conns)
}

function Enter-TileFolder {
    param($Target)
    if (Test-CustomView) { $script:SelectedGroup = $Target } else { $script:SelectedFolder = [string]$Target }
    if ($ui.TxtSearch.Text) { $ui.TxtSearch.Clear() }
    Update-View
}

function Exit-TileFolder {
    if (Test-CustomView) {
        if (-not $script:SelectedGroup) { return }
        $chain = @(Get-GroupChain $script:SelectedGroup)
        $script:SelectedGroup = if ($chain.Count -ge 2) { $chain[-2].Id } else { $null }
    } else {
        $cur = $script:SelectedFolder
        if (-not $cur -or $cur -eq '\') { return }
        $i = $cur.LastIndexOf('\')
        $script:SelectedFolder = if ($i -le 0) { '\' } else { $cur.Substring(0, $i) }
    }
    Update-View
}

function Get-GroupChain {
    # Gruppe samt aller übergeordneten Gruppen (von oben nach unten)
    param([string]$Id, $List, $Trail)
    if ($null -eq $List) { $List = (Get-Layout).Groups }
    if ($null -eq $Trail) { $Trail = @() }
    foreach ($g in $List) {
        $t = @($Trail) + , $g
        if ($g.Id -eq $Id) { return $t }
        $r = Get-GroupChain $Id $g.Groups $t
        if ($r) { return $r }
    }
    return $null
}

function Add-Crumb {
    param([string]$Text, $Target, [bool]$Last, [string]$Glyph)
    if ($ui.PnlCrumbs.Children.Count) {
        $sep = New-Object System.Windows.Controls.TextBlock
        $sep.Text = [string][char]0xE76C; $sep.FontFamily = $script:IconFont; $sep.FontSize = 9
        $sep.Margin = '4,0'; $sep.VerticalAlignment = 'Center'
        $sep.SetResourceReference([System.Windows.Controls.TextBlock]::ForegroundProperty, 'Muted')
        [void]$ui.PnlCrumbs.Children.Add($sep)
    }
    $b = New-Object System.Windows.Controls.Button
    $b.Style = $window.Resources['Ghost']
    $b.Padding = '6,3'
    $sp = New-Object System.Windows.Controls.StackPanel; $sp.Orientation = 'Horizontal'
    if ($Glyph) {
        $g = New-Object System.Windows.Controls.TextBlock
        $g.Text = $Glyph; $g.FontFamily = $script:IconFont; $g.FontSize = 13; $g.Margin = '0,0,6,0'; $g.VerticalAlignment = 'Center'
        $g.SetResourceReference([System.Windows.Controls.TextBlock]::ForegroundProperty, 'Accent')
        [void]$sp.Children.Add($g)
    }
    $t = New-Object System.Windows.Controls.TextBlock; $t.Text = $Text; $t.VerticalAlignment = 'Center'
    $t.FontWeight = if ($Last) { [System.Windows.FontWeights]::SemiBold } else { [System.Windows.FontWeights]::Normal }
    [void]$sp.Children.Add($t)
    $b.Content = $sp
    $b.Tag = @{ Target = $Target }
    $b.IsEnabled = -not $Last
    $b.Add_Click({ param($s, $e) $tg = $s.Tag.Target; [void]$window.Dispatcher.BeginInvoke([action] { Enter-TileFolder $tg }) })
    [void]$ui.PnlCrumbs.Children.Add($b)
}

function Update-Crumbs {
    param([bool]$Custom)
    $pnl = $ui.PnlCrumbs
    $pnl.Children.Clear()
    $back = New-Object System.Windows.Controls.Button
    $back.Style = $window.Resources['Ghost']; $back.Padding = '6,3'; $back.Margin = '0,0,6,0'
    $back.ToolTip = 'Eine Ebene nach oben (Rücktaste)'
    $bt = New-Object System.Windows.Controls.TextBlock; $bt.Text = [string][char]0xE72B; $bt.FontFamily = $script:IconFont; $bt.FontSize = 13
    $back.Content = $bt
    $back.Add_Click({ [void]$window.Dispatcher.BeginInvoke([action] { Exit-TileFolder }) })
    $atRoot = if ($Custom) { -not $script:SelectedGroup } else { (-not $script:SelectedFolder) -or $script:SelectedFolder -eq '\' }
    $back.IsEnabled = -not $atRoot
    [void]$pnl.Children.Add($back)
    $rootTarget = if ($Custom) { $null } else { '\' }
    $sep0 = $pnl.Children.Count
    Add-Crumb $(if ($script:DocName) { $script:DocName } else { 'Alle' }) $rootTarget $atRoot ([string][char]0xE80F)
    # Trennzeichen hinter dem Zurück-Knopf entfernen
    if ($pnl.Children.Count -gt $sep0 + 1) { $pnl.Children.RemoveAt($sep0) }
    if ($atRoot) { return }
    if ($Custom) {
        if ($script:SelectedGroup -eq $script:NoneGroupId) { Add-Crumb 'Nicht zugeordnet' $script:NoneGroupId $true $null; return }
        $chain = @(Get-GroupChain $script:SelectedGroup)
        for ($i = 0; $i -lt $chain.Count; $i++) { Add-Crumb $chain[$i].Name $chain[$i].Id ($i -eq $chain.Count - 1) $null }
    } else {
        $parts = @($script:SelectedFolder.Trim('\') -split '\\' | Where-Object { $_ })
        $acc = ''
        for ($i = 0; $i -lt $parts.Count; $i++) { $acc = "$acc\$($parts[$i])"; Add-Crumb $parts[$i] $acc ($i -eq $parts.Count - 1) $null }
    }
}

# ---- Gruppenüberschriften der Kachelansicht: Favoriten oben, danach Ordner bzw. eigene Gruppen
function Set-TileGroups {
    param([object[]]$Items, [bool]$Custom)
    $map = @{}
    if ($Custom) {
        foreach ($f in @(Get-GroupsFlat)) { foreach ($id in $f.Group.Items) { $map["$id"] = $f.Path } }
    }
    foreach ($c in $Items) {
        if ($c.IsFav) { $c.TileGroup = '★  Favoriten'; continue }
        if ($Custom) {
            $c.TileGroup = if ($map.ContainsKey("$($c.Id)")) { $map["$($c.Id)"] } else { 'Nicht zugeordnet' }
        } else {
            $parts = @($c.Path.Trim('\') -split '\\' | Where-Object { $_ })
            $c.TileGroup = if ($parts.Count) { $parts -join '  ›  ' } else { "$($script:DocName)" }
        }
    }
}

# ================================================================ Alle Favoriten laden + Kundenliste
$script:FavQueue = New-Object System.Collections.ArrayList

# Beim Start fragen, ob wieder alle Favoriten geöffnet werden sollen. Bei "Nein" wird ein Dokument erst
# geladen, wenn es in der Kundenliste angeklickt wird.
function Request-LoadAllFavorites {
    $n = @(Get-Favorites).Count
    $r = [System.Windows.MessageBox]::Show($window,
        "Sollen wieder alle $n Favoriten-Dokumente geöffnet werden?`n`nNein: Die Kunden stehen in der Liste und werden erst geöffnet, wenn du sie anklickst.",
        'RoyalLauncher – Favoriten öffnen', 'YesNo', 'Question', 'Yes')
    if ($r -eq 'Yes') { Start-LoadAllFavorites }
    else {
        Update-DocsSidebar
        Set-Status "$n Favoriten bereit – Kunde anklicken, um ihn zu öffnen."
    }
}

function Start-LoadAllFavorites {
    $favs = @(Get-Favorites)
    if (-not $favs.Count) { return }
    $first = $script:DocKey
    $needServer = New-Object System.Collections.ArrayList
    $i = 0
    foreach ($f in $favs) {
        $i++
        if ($script:DocCache.ContainsKey($f.Key)) { continue }
        Set-Status "Lade Favoriten $i / $($favs.Count): $($f.Name) …"
        $window.Dispatcher.Invoke([action] {}, [System.Windows.Threading.DispatcherPriority]::Render)
        $docPw = Unprotect-Text $f.DocPw
        try {
            if ($f.Source -eq 'file') {
                if (Test-Path -LiteralPath $f.Path) { Open-LocalFileDoc -Path $f.Path -DocPassword $docPw }
                continue
            }
            $bytes = if ($settings.DiskCache) { Read-DiskCache $f.Key } else { $null }
            if ($bytes) {
                $when = (Get-Item (Get-CacheFile $f.Key)).LastWriteTime
                Open-DocumentBytes -Bytes $bytes -Name $f.Name -Key $f.Key -DocPassword $docPw -Source "Zwischenspeicher $($when.ToString('dd.MM. HH:mm'))"
            } else {
                [void]$needServer.Add($f)
            }
        } catch { Write-Log "Favorit '$($f.Name)' konnte nicht geladen werden: $($_.Exception.Message)" }
    }
    if (-not $first) { $first = @($favs | Where-Object { $script:DocCache.ContainsKey($_.Key) } | Select-Object -First 1).Key }
    if ($first -and $script:DocCache.ContainsKey($first) -and $script:DocKey -ne $first) { [void](Restore-DocFromCache $first) }
    $script:FavQueue.Clear()
    foreach ($f in $needServer) { [void]$script:FavQueue.Add($f) }
    Update-DocsSidebar
    $loaded = @($favs | Where-Object { $script:DocCache.ContainsKey($_.Key) }).Count
    if ($script:FavQueue.Count) {
        if ($ui.PwdServer.SecurePassword.Length -gt 0) { Continue-FavoriteQueue }
        else {
            Set-ConnExpanded $true
            $ui.PwdServer.Focus() | Out-Null
            Show-Toast "$($script:FavQueue.Count) Favorit(en) brauchen den Royal Server – bitte anmelden"
        }
    }
    $wait = if ($script:FavQueue.Count) { " – $($script:FavQueue.Count) warten auf Royal-Server-Anmeldung" } else { '' }
    Set-Status "$loaded von $($favs.Count) Favoriten geladen$wait."
}

function Continue-FavoriteQueue {
    if ($script:Pending -or -not $script:FavQueue.Count) { return }
    $f = $script:FavQueue[0]
    $script:FavQueue.RemoveAt(0)
    if ($script:DocCache.ContainsKey($f.Key)) { Continue-FavoriteQueue; return }
    Start-FavoriteServerLoad $f (Unprotect-Text $f.DocPw)
}

function Update-DocsSidebar {
    $show = [bool]$settings.AutoLoadFavs
    $ui.CardDocs.Visibility = if ($show) { 'Visible' } else { 'Collapsed' }
    $loadedCount = $script:DocCache.Count
    $ui.ChkAllDocs.Visibility = if ($loadedCount -gt 1) { 'Visible' } else { 'Collapsed' }
    if ($loadedCount -le 1 -and $script:AllDocsMode) { $script:AllDocsMode = $false; $ui.ChkAllDocs.IsChecked = $false }
    if (-not $show) { return }
    $pnl = $ui.PnlDocs
    $pnl.Children.Clear()
    foreach ($f in @(Get-Favorites)) {
        $loaded = $script:DocCache.ContainsKey($f.Key)
        $queued = [bool]($script:FavQueue | Where-Object { $_.Key -eq $f.Key })
        $docLabel = if ($loaded) { ([string]$script:DocCache[$f.Key].Name) -replace '\\', '/' } else { $f.Name }
        $isActive = if ($script:AllDocsMode) { $script:SelectedFolder -eq "\$docLabel" } else { $f.Key -eq $script:DocKey }
        $b = New-Object System.Windows.Controls.Button
        $b.Style = $window.Resources[$(if ($isActive) { 'TabOn' } else { 'TabOff' })]
        $b.HorizontalContentAlignment = 'Stretch'
        $b.HorizontalAlignment = 'Stretch'
        $b.Margin = '0,0,0,4'; $b.Padding = '10,7'
        $g = New-Object System.Windows.Controls.Grid
        $g.HorizontalAlignment = 'Stretch'
        $c0 = New-Object System.Windows.Controls.ColumnDefinition; $c0.Width = 'Auto'
        $c1 = New-Object System.Windows.Controls.ColumnDefinition
        $c2 = New-Object System.Windows.Controls.ColumnDefinition; $c2.Width = 'Auto'
        [void]$g.ColumnDefinitions.Add($c0); [void]$g.ColumnDefinitions.Add($c1); [void]$g.ColumnDefinitions.Add($c2)
        $dot = New-Object System.Windows.Shapes.Ellipse
        $dot.Width = 8; $dot.Height = 8; $dot.Margin = '0,0,8,0'; $dot.VerticalAlignment = 'Center'
        $dot.Fill = $script:BrushConv.ConvertFromString($(if ($loaded) { '#22C55E' } elseif ($queued) { '#F59E0B' } else { '#9CA3AF' }))
        $tb = New-Object System.Windows.Controls.TextBlock
        $tb.Text = $f.Name; $tb.TextTrimming = 'CharacterEllipsis'; $tb.VerticalAlignment = 'Center'
        [System.Windows.Controls.Grid]::SetColumn($tb, 1)
        $cnt = New-Object System.Windows.Controls.TextBlock
        $cnt.FontSize = 11; $cnt.Opacity = 0.7; $cnt.VerticalAlignment = 'Center'; $cnt.Margin = '6,0,0,0'
        $cnt.Text = if ($loaded) { [string]@($script:DocCache[$f.Key].ConnEntries).Count } else { '' }
        [System.Windows.Controls.Grid]::SetColumn($cnt, 2)
        [void]$g.Children.Add($dot); [void]$g.Children.Add($tb); [void]$g.Children.Add($cnt)
        $b.Content = $g
        $b.ToolTip = if ($loaded) { "$($f.Name) – $(@($script:DocCache[$f.Key].ConnEntries).Count) Verbindungen, $(@($script:DocCache[$f.Key].Entries).Count) Credentials" } else { "$($f.Name) – noch nicht geladen (Klick lädt)" }
        $b.Tag = $f.Key
        $b.Add_Click({
            param($s, $e)
            $fav = Get-Favorite $s.Tag
            if (-not $fav) { return }
            if ($script:AllDocsMode -and $script:DocCache.ContainsKey($fav.Key)) {
                # Im Modus "Alle Kunden": auf diesen Kunden eingrenzen
                $script:SelectedFolder = "\$(([string]$script:DocCache[$fav.Key].Name) -replace '\\', '/')"
                Update-View; Update-DocsSidebar
            } else {
                Open-Favorite $fav
            }
        })
        [void]$pnl.Children.Add($b)
    }
    $nFav = @(Get-Favorites).Count
    $ui.TxtDocsInfo.Text = if (-not $nFav) { 'Noch keine Kunden – Rechtsklick hier, um Dokumente hinzuzufügen.' }
                           elseif ($script:AllDocsMode) { 'Alle Kunden: Klick grenzt auf einen Kunden ein.' }
                           else { "$loadedCount von $nFav geladen. Rechtsklick: Kunden hinzufügen, sortieren, entfernen." }
}

# ---- Kundenliste: Rechtsklick-Menü (Favoriten verwalten, Dokumente hinzufügen)
function Add-FavoriteEntry {
    param($Fav)
    if (Get-Favorite $Fav.Key) { Show-Toast "'$($Fav.Name)' ist bereits ein Favorit"; return $false }
    Save-Favorites (@(Get-Favorites) + $Fav)
    Update-FavoritesBar; Update-DocsSidebar
    return $true
}

function Add-ServerDocFavorite {
    param($Doc)
    $fav = [pscustomobject]@{ Key = "srv:$($Doc.Id)"; Name = $Doc.Name; Source = 'srv'; Id = $Doc.Id; Path = ''; DocPw = '' }
    if (-not (Add-FavoriteEntry $fav)) { return }
    Show-Toast "'$($Doc.Name)' als Kunde hinzugefügt"
    if ($script:DocCache.ContainsKey($fav.Key)) { return }
    [void]$script:FavQueue.Add($fav)
    Update-DocsSidebar
    if ($ui.PwdServer.SecurePassword.Length -gt 0) { Continue-FavoriteQueue }
    else { Set-ConnExpanded $true; $ui.PwdServer.Focus() | Out-Null; Show-Toast "Zum Laden von '$($Doc.Name)' bitte am Royal Server anmelden" }
}

function Add-LocalFileFavorite {
    $od = New-Object Microsoft.Win32.OpenFileDialog
    $od.Filter = 'Royal TS Dokument (*.rtsz)|*.rtsz|Alle Dateien (*.*)|*.*'
    if (-not $od.ShowDialog($window)) { return }
    $name = [IO.Path]::GetFileName($od.FileName) + ' (lokal)'
    $fav = [pscustomobject]@{ Key = "file:$($od.FileName)"; Name = $name; Source = 'file'; Id = ''; Path = $od.FileName; DocPw = (Protect-Text $ui.PwdDoc.SecurePassword) }
    if (-not (Add-FavoriteEntry $fav)) { return }
    Invoke-Busy { Open-LocalFileDoc -Path $od.FileName -DocPassword $ui.PwdDoc.SecurePassword }
}

function Move-Favorite {
    param([string]$Key, [int]$Delta)
    $list = New-Object System.Collections.ArrayList
    foreach ($f in @(Get-Favorites)) { [void]$list.Add($f) }
    $i = -1; for ($n = 0; $n -lt $list.Count; $n++) { if ($list[$n].Key -eq $Key) { $i = $n } }
    $j = $i + $Delta
    if ($i -lt 0 -or $j -lt 0 -or $j -ge $list.Count) { return }
    $item = $list[$i]; $list.RemoveAt($i); $list.Insert($j, $item)
    Save-Favorites ([object[]]$list.ToArray())
    Update-FavoritesBar; Update-DocsSidebar
}

function Build-DocsContextMenu {
    param($e)
    $cm = $ui.CardDocs.ContextMenu
    $cm.Items.Clear()
    $btn = Find-Ancestor $e.OriginalSource ([System.Windows.Controls.Button])
    $key = if ($btn -and $btn.Tag -is [string] -and (Get-Favorite $btn.Tag)) { [string]$btn.Tag } else { $null }
    $script:SideMenuKey = $key

    if ($key) {
        $fav = Get-Favorite $key
        $hdr = New-MenuItem $fav.Name $null $null $false
        [void]$cm.Items.Add($hdr)
        [void]$cm.Items.Add((New-MenuItem 'Öffnen' { $f = Get-Favorite $script:SideMenuKey; if ($f) { Open-Favorite $f } } $null))
        [void]$cm.Items.Add((New-MenuItem 'Vom Royal Server neu laden' { $f = Get-Favorite $script:SideMenuKey; if ($f) { Start-FavoriteServerLoad $f (Unprotect-Text $f.DocPw) } } $null ($fav.Source -eq 'srv')))
        [void]$cm.Items.Add((New-MenuItem 'Nach oben' { Move-Favorite $script:SideMenuKey -1 } $null))
        [void]$cm.Items.Add((New-MenuItem 'Nach unten' { Move-Favorite $script:SideMenuKey 1 } $null))
        [void]$cm.Items.Add((New-MenuItem 'Aus Favoriten entfernen' {
            $f = Get-Favorite $script:SideMenuKey
            $r = [System.Windows.MessageBox]::Show("'$($f.Name)' aus der Kundenliste entfernen?", 'RoyalLauncher', 'YesNo', 'Question')
            if ("$r" -eq 'Yes') { Remove-FavoriteByKey $script:SideMenuKey; Update-DocsSidebar }
        } $null))
        [void]$cm.Items.Add((New-Object System.Windows.Controls.Separator))
    }

    # Aktuelles Dokument aufnehmen
    $curIsFav = $script:DocKey -and (Get-Favorite $script:DocKey)
    if ($script:DocKey -and -not $curIsFav) {
        [void]$cm.Items.Add((New-MenuItem "★ Aktuelles Dokument hinzufügen ($($script:DocName))" { Toggle-CurrentFavorite; Update-DocsSidebar } $null))
    }

    # Dokumente vom Royal Server
    $add = New-MenuItem 'Kunde vom Royal Server hinzufügen' $null $null
    $docs = @($ui.CmbDoc.ItemsSource)
    $free = @($docs | Where-Object { $_ -and -not (Get-Favorite "srv:$($_.Id)") })
    if (-not $docs.Count) {
        [void]$add.Items.Add((New-MenuItem 'Erst oben am Royal Server anmelden (Liste laden)' { Set-ConnExpanded $true; $ui.PwdServer.Focus() | Out-Null } $null))
    } elseif (-not $free.Count) {
        [void]$add.Items.Add((New-MenuItem 'Alle Dokumente sind bereits Kunden' $null $null $false))
    } else {
        foreach ($d in $free) {
            $mi = New-MenuItem $d.Name { param($s, $ev) Add-ServerDocFavorite $s.Tag } $d
            [void]$add.Items.Add($mi)
        }
    }
    [void]$cm.Items.Add($add)
    [void]$cm.Items.Add((New-MenuItem 'Lokale .rtsz-Datei hinzufügen …' { Add-LocalFileFavorite } $null))
}

# ---- Doppelklick (links/rechts) zuverlässig über ClickCount im Preview-Ereignis erkennen
function Invoke-ItemDoubleClick {
    param([string]$Where, $e, [string]$Button)
    $src = $e.OriginalSource
    switch ($Where) {
        'Tiles' {
            if (Find-Ancestor $src ([System.Windows.Controls.Button])) { return $false }   # Stern-Knopf
            $li = Find-Ancestor $src ([System.Windows.Controls.ListBoxItem])
            if (-not $li) { return $false }
            $item = $li.DataContext
            if ($item.Kind -eq 'Folder') {
                if ($Button -eq 'Left') { $t = $item.Target; [void]$window.Dispatcher.BeginInvoke([action] { Enter-TileFolder $t }) }
                return $true
            }
            if (-not $li.IsSelected) { $ui.LstTiles.SelectedItems.Clear(); $li.IsSelected = $true }
        }
        'GridConn' {
            $row = Find-Ancestor $src ([System.Windows.Controls.DataGridRow]); if (-not $row) { return $false }
            if (-not $row.IsSelected) { $ui.GridConn.SelectedItem = $row.Item }
        }
        'GridCred' {
            $row = Find-Ancestor $src ([System.Windows.Controls.DataGridRow]); if (-not $row) { return $false }
            if (-not $row.IsSelected) { $ui.GridCred.SelectedItem = $row.Item }
        }
        'Tree' {
            $tvi = Find-Ancestor $src ([System.Windows.Controls.TreeViewItem])
            if (-not $tvi -or -not $tvi.Tag -or $tvi.Tag.Kind -ne 'Entry') { return $false }
            if (-not $tvi.IsSelected) { $tvi.IsSelected = $true }
        }
    }
    $b = $Button
    [void]$window.Dispatcher.BeginInvoke([action] { Invoke-MouseAction $b })
    return $true
}

# ================================================================ Sicherer Arbeitsordner (keine unverschlüsselten Serverdateien)
# - Arbeitsordner unter %LOCALAPPDATA%\RoyalLauncher\work mit Windows-EFS verschlüsselt (sofern verfügbar)
# - Dateien werden als "temporär" markiert (bleiben möglichst im RAM-Cache) und nach Gebrauch
#   mit Nullen überschrieben und gelöscht; Reste früherer Abstürze werden beim Start entfernt
# - Der Zwischenspeicher der Favoriten liegt ohnehin DPAPI-verschlüsselt vor
$script:WorkDir = Join-Path $env:LOCALAPPDATA 'RoyalLauncher\work'
$script:WorkDirEncrypted = $false

function Get-SecureWorkDir {
    if (-not (Test-Path $script:WorkDir)) { New-Item -ItemType Directory -Path $script:WorkDir -Force | Out-Null }
    if (-not $script:WorkDirEncrypted) {
        $di = Get-Item -LiteralPath $script:WorkDir -Force
        if (-not ($di.Attributes -band [System.IO.FileAttributes]::Encrypted)) {
            try { [System.IO.File]::Encrypt($script:WorkDir) } catch { Write-Log "EFS nicht verfügbar: $($_.Exception.Message)" }
            $di.Refresh()
        }
        $script:WorkDirEncrypted = [bool]($di.Attributes -band [System.IO.FileAttributes]::Encrypted)
        try { $di.Attributes = $di.Attributes -bor [System.IO.FileAttributes]::NotContentIndexed } catch { }
    }
    return $script:WorkDir
}

function New-SecureTempFile {
    param([string]$Extension, [byte[]]$Bytes)
    $path = Join-Path (Get-SecureWorkDir) ([guid]::NewGuid().ToString('N') + $Extension)
    $fs = New-Object System.IO.FileStream($path, [System.IO.FileMode]::CreateNew, [System.IO.FileAccess]::Write, [System.IO.FileShare]::Read)
    try { $fs.Write($Bytes, 0, $Bytes.Length) } finally { $fs.Dispose() }
    try { [System.IO.File]::SetAttributes($path, [System.IO.FileAttributes]::Temporary -bor [System.IO.FileAttributes]::NotContentIndexed -bor [System.IO.FileAttributes]::Hidden) } catch { }
    if (-not $script:WorkDirEncrypted) {
        try { [System.IO.File]::Encrypt($path) } catch { }
    }
    return $path
}

function Remove-SecureFile {
    param([string]$Path)
    if (-not $Path -or -not (Test-Path -LiteralPath $Path)) { return }
    try {
        [System.IO.File]::SetAttributes($Path, [System.IO.FileAttributes]::Normal)
        $len = (Get-Item -LiteralPath $Path -Force).Length
        $fs = New-Object System.IO.FileStream($Path, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Write, [System.IO.FileShare]::None)
        try {
            $zero = New-Object byte[] 65536
            $left = $len
            while ($left -gt 0) { $n = [int][Math]::Min($left, $zero.Length); $fs.Write($zero, 0, $n); $left -= $n }
            $fs.Flush($true)
        } finally { $fs.Dispose() }
    } catch { }
    Remove-Item -LiteralPath $Path -Force -ErrorAction SilentlyContinue
}

function Clear-SecureWorkDir {
    # Reste von Abstürzen sowie Dateien älterer Versionen (direkt in %TEMP%) entfernen
    if (Test-Path $script:WorkDir) { Get-ChildItem -LiteralPath $script:WorkDir -Force -File -ErrorAction SilentlyContinue | ForEach-Object { Remove-SecureFile $_.FullName } }
    Get-ChildItem -Path $env:TEMP -Filter 'rcf_*.rtsz' -Force -File -ErrorAction SilentlyContinue | ForEach-Object { Remove-SecureFile $_.FullName }
    $old = Join-Path $env:TEMP 'RoyalLauncher'
    if (Test-Path $old) { Get-ChildItem -LiteralPath $old -Filter '*.rdp' -File -ErrorAction SilentlyContinue | ForEach-Object { Remove-SecureFile $_.FullName } }
}

# ---------------------------------------------------------------- Filter
function Test-Match {
    param([string]$Haystack, [string[]]$Terms, [bool]$Regex)
    if ($null -eq $Haystack) { $Haystack = '' }
    foreach ($t in $Terms) {
        if ($Regex) { if ($Haystack -notmatch $t) { return $false } }
        elseif ($Haystack.IndexOf($t, [StringComparison]::OrdinalIgnoreCase) -lt 0) { return $false }
    }
    return $true
}

$script:SelectedFolder = '\'
$script:Rebuilding     = $false
$script:ExpandedPaths  = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)

function Get-FilteredEntries {
    $text   = $ui.TxtSearch.Text.Trim()
    $regex  = [bool]$ui.ChkRegex.IsChecked
    $terms  = if (-not $text) { @() } elseif ($regex) { @($text) } else { @($text -split '\s+') }
    $scope  = $ui.CmbScope.SelectedIndex
    $inline = [bool]$ui.ChkInline.IsChecked
    $unused = [bool]$ui.ChkUnused.IsChecked
    $isConn = ($script:ActiveTab -eq 'Conn')
    $typeTag = if ($ui.CmbConnType.SelectedItem) { [string]$ui.CmbConnType.SelectedItem.Tag } else { '' }
    if ($regex -and $text) {
        try { [void][regex]::new($text) } catch { throw 'Ungültiger Regex' }
    }
    $source = Get-SourceEntries $(if ($isConn) { 'Conn' } else { 'Cred' })
    $result = foreach ($e in $source) {
        if ($isConn) {
            if ($ui.ChkFavOnly.IsChecked -and -not $e.IsFav) { continue }
            if ($typeTag -eq 'Andere') { if ($e.Proto -in 'RDP', 'SSH', 'Web') { continue } }
            elseif ($typeTag -and $e.Proto -ne $typeTag) { continue }
        } else {
            if (-not $inline -and $e.Kind -eq 'Inline') { continue }
            if ($unused -and $e.UsageCount -gt 0) { continue }
        }
        if ($terms.Count -gt 0) {
            $hay = switch ($scope) {
                1 { $e.Search.Name }
                2 { $e.Search.Username }
                3 { $e.Search.Path }
                4 { $e.Search.Desc }
                5 { $e.Search.Usage }
                default { $e.Search.All }
            }
            if (-not (Test-Match $hay $terms $regex)) { continue }
        }
        $e
    }
    return @($result | Sort-Object @{ Expression = { Get-EPath $_ } }, Name)
}

function Test-InFolder {
    param([string]$Path, [string]$Folder)
    if (-not $Folder -or $Folder -eq '\') { return $true }
    return ($Path -eq $Folder -or $Path.StartsWith($Folder + '\', [StringComparison]::OrdinalIgnoreCase))
}

$script:IconFont = New-Object System.Windows.Media.FontFamily('Segoe Fluent Icons, Segoe MDL2 Assets')
$script:BrushConv = New-Object System.Windows.Media.BrushConverter

function New-TreeHeader {
    # Farben als Ressourcen-Schlüssel -> passen sich beim Theme-Wechsel automatisch an
    param([string]$Glyph, [string]$GlyphKey, [string]$Text, [string]$Sub, $Count, [bool]$Bold, [bool]$Dim, [string]$ImagePath)
    $fg = [System.Windows.Controls.TextBlock]::ForegroundProperty
    $sp = New-Object System.Windows.Controls.StackPanel
    $sp.Orientation = 'Horizontal'
    if ($ImagePath -and (Test-Path -LiteralPath $ImagePath)) {
        $img = New-Object System.Windows.Controls.Image
        try { $img.Source = [System.Windows.Media.Imaging.BitmapFrame]::Create([Uri]$ImagePath) } catch { }
        $img.Width = 16; $img.Height = 16; $img.Margin = '0,0,8,0'; $img.VerticalAlignment = 'Center'
        [void]$sp.Children.Add($img)
    } else {
        $ic = New-Object System.Windows.Controls.TextBlock
        $ic.Text = $Glyph; $ic.FontFamily = $script:IconFont; $ic.FontSize = 14
        if ($GlyphKey -like '#*') { $ic.Foreground = $script:BrushConv.ConvertFromString($GlyphKey) } else { $ic.SetResourceReference($fg, $GlyphKey) }
        $ic.Margin = '0,0,8,0'; $ic.VerticalAlignment = 'Center'
        [void]$sp.Children.Add($ic)
    }
    $tb = New-Object System.Windows.Controls.TextBlock
    $tb.Text = $Text; $tb.VerticalAlignment = 'Center'
    $tb.FontWeight = if ($Bold) { [System.Windows.FontWeights]::SemiBold } else { [System.Windows.FontWeights]::Normal }
    if ($Dim) { $tb.SetResourceReference($fg, 'Muted') }
    [void]$sp.Children.Add($tb)
    if ($Sub) {
        $st = New-Object System.Windows.Controls.TextBlock
        $st.Text = $Sub; $st.Margin = '8,0,0,0'; $st.FontSize = 12; $st.VerticalAlignment = 'Center'
        $st.SetResourceReference($fg, 'Placeholder')
        [void]$sp.Children.Add($st)
    }
    if ($null -ne $Count) {
        $bd = New-Object System.Windows.Controls.Border
        $bd.CornerRadius = 9; $bd.Padding = '7,1'; $bd.Margin = '8,0,0,0'; $bd.VerticalAlignment = 'Center'
        $bd.SetResourceReference([System.Windows.Controls.Border]::BackgroundProperty, 'Badge')
        $ct = New-Object System.Windows.Controls.TextBlock
        $ct.Text = [string]$Count; $ct.FontSize = 11
        $ct.SetResourceReference($fg, 'Muted')
        $bd.Child = $ct
        [void]$sp.Children.Add($bd)
    }
    return $sp
}

function New-FolderNode {
    param([string]$Name, [string]$Path)
    $n = New-Object System.Windows.Controls.TreeViewItem
    $n.Tag = @{ Kind = 'Folder'; Path = $Path; Name = $Name }
    return $n
}

function Build-Tree {
    param([object[]]$Entries, [bool]$ExpandAll)
    $script:Rebuilding = $true
    try {
        $tv = $ui.TreeFolders
        $tv.Items.Clear()
        $root = New-FolderNode $(if ($script:AllDocsMode) { 'Alle Kunden' } else { [string]$script:DocName }) '\'
        $nodes  = @{ '\' = $root }
        $counts = @{ '\' = 0 }

        # Pass 1: Ordner (sortiert -> Ordner stehen vor den Credentials, wie in Royal TS)
        $paths = @($Entries | ForEach-Object { Get-EPath $_ } | Sort-Object -Unique)
        foreach ($path in $paths) {
            $cur = '\'
            foreach ($part in ($path.Trim('\') -split '\\' | Where-Object { $_ })) {
                $next = if ($cur -eq '\') { "\$part" } else { "$cur\$part" }
                if (-not $nodes.ContainsKey($next)) {
                    $node = New-FolderNode $part $next
                    [void]$nodes[$cur].Items.Add($node)
                    $nodes[$next] = $node
                    $counts[$next] = 0
                }
                $cur = $next
            }
        }

        # Pass 2: Credentials als Blätter + Zähler je Ordnerebene
        foreach ($e in $Entries) {
            $counts['\']++
            $cur = '\'
            foreach ($part in ((Get-EPath $e).Trim('\') -split '\\' | Where-Object { $_ })) {
                $cur = if ($cur -eq '\') { "\$part" } else { "$cur\$part" }
                if (-not $nodes.ContainsKey($cur)) {
                    $node = New-FolderNode $part $cur
                    $parentKey = if ($cur.LastIndexOf('\') -le 0) { '\' } else { $cur.Substring(0, $cur.LastIndexOf('\')) }
                    if (-not $nodes.ContainsKey($parentKey)) { $parentKey = '\' }
                    [void]$nodes[$parentKey].Items.Add($node)
                    $nodes[$cur] = $node; $counts[$cur] = 0
                }
                $counts[$cur]++
            }
            $leafParent = $nodes[$cur]
            $leaf = New-Object System.Windows.Controls.TreeViewItem
            if ($e.Kind -eq 'Conn') {
                $leaf.Header = Get-Base (New-TreeHeader $e.IconGlyph $e.IconColor $(if ($e.IsFav) { "★ $($e.Name)" } else { $e.Name }) $e.Host $null $false $false $e.IconImage)
            } else {
                $isInline = ($e.Kind -eq 'Inline')
                $glyphColor = if ($isInline) { 'Placeholder' } else { 'KeyIcon' }
                $leaf.Header = Get-Base (New-TreeHeader ([string][char]0xE8D7) $glyphColor $e.Name $e.Username $null $false $isInline)
            }
            $leaf.Tag = @{ Kind = 'Entry'; Entry = $e }
            [void]$leafParent.Items.Add($leaf)
        }

        foreach ($k in $nodes.Keys) {
            $n = $nodes[$k]
            $glyph = if ($k -eq '\') { [string][char]0xE8A5 } else { [string][char]0xE8B7 }
            $n.Header = Get-Base (New-TreeHeader $glyph 'Accent' $n.Tag.Name $null $counts[$k] $true $false)
            $n.IsExpanded = ($k -eq '\') -or $ExpandAll -or $script:ExpandedPaths.Contains($k)
        }
        [void]$tv.Items.Add($root)

        if (-not $nodes.ContainsKey($script:SelectedFolder)) { $script:SelectedFolder = '\' }
        $nodes[$script:SelectedFolder].IsSelected = $true
    } finally {
        $script:Rebuilding = $false
    }
}

function Get-ActiveGrid { if ($script:ActiveTab -eq 'Conn') { $ui.GridConn } else { $ui.GridCred } }

function Update-View {
    param([switch]$NoTree)
    $grid = Get-ActiveGrid
    if (-not $script:Entries -and -not $script:ConnEntries -and -not $script:AllDocsMode) { $grid.ItemsSource = $null; $ui.TreeFolders.Items.Clear(); return }
    try { $filtered = Get-FilteredEntries } catch { Set-Status $_.Exception.Message; return }
    $custom = Test-CustomView
    if (-not $NoTree) {
        try {
            if ($custom) { Build-CustomTree -Entries $filtered -ExpandAll ([bool]$ui.TxtSearch.Text.Trim()) }
            else { Build-Tree -Entries $filtered -ExpandAll ([bool]$ui.TxtSearch.Text.Trim()) }
        }
        catch {
            Write-Log "Build-Tree-Fehler: $($_.Exception.Message) $($_.InvocationInfo.PositionMessage)"
            Set-Status "Ordnerbaum konnte nicht aufgebaut werden: $($_.Exception.Message)"
        }
    }
    if ($custom) {
        $result = @(Get-CustomScopeEntries $filtered)
    } else {
        $result = @($filtered | Where-Object { Test-InFolder (Get-EPath $_) $script:SelectedFolder })
    }
    if ($script:ActiveTab -eq 'Conn') {
        # Favoriten immer oben (stabile Sortierung, Reihenfolge sonst unverändert)
        $result = @(@($result | Where-Object { $_.IsFav }) + @($result | Where-Object { -not $_.IsFav }))
        $tileItems = @(Get-TileItems $filtered $custom)
        Update-Crumbs $custom
        $script:SyncingSel = $true
        try {
            $ui.LstTiles.ItemsSource = $tileItems
            if ($ui.LstTiles.Items.GroupDescriptions.Count -eq 0) {
                $ui.LstTiles.Items.GroupDescriptions.Add((New-Object System.Windows.Data.PropertyGroupDescription('TileGroup')))
            }
        } finally { $script:SyncingSel = $false }
    }
    $grid.ItemsSource = $result
    if ($script:ActiveTab -eq 'Conn') {
        $label = 'Verbindungen'
        $total = @(Get-SourceEntries 'Conn').Count
    } else {
        $label = 'Credentials'
        $inline = [bool]$ui.ChkInline.IsChecked
        $total  = @(Get-SourceEntries 'Cred' | Where-Object { $inline -or $_.Kind -ne 'Inline' }).Count
    }
    $where  = if ($custom) { Get-CustomScopeLabel } elseif ($script:SelectedFolder -ne '\') { " in $($script:SelectedFolder)" } else { '' }
    if ($total -eq 0) {
        $ui.TxtListEmpty.Text = if ($script:ActiveTab -eq 'Conn') {
            "Dieses Dokument enthält keine Verbindungen.`n`nGefundene Objekttypen: $($script:TypeSummary)`n`n" +
            "Liegen die Verbindungen in einem anderen Royal-TS-Dokument, dieses Dokument oben auswählen und öffnen."
        } else { 'Dieses Dokument enthält keine Credentials.' }
        $ui.TxtListEmpty.Visibility = 'Visible'
    } else {
        $ui.TxtListEmpty.Visibility = 'Collapsed'
    }
    foreach ($gr in $ui.GridConn, $ui.GridCred) {
        foreach ($col in $gr.Columns) { if ("$($col.Header)" -eq 'Kunde') { $col.Visibility = if ($script:AllDocsMode) { 'Visible' } else { 'Collapsed' } } }
    }
    $ui.TxtResultHeader.Text = "$($result.Count) von $total$where"
    Set-Status "$($result.Count) von $total $label$where – Dokument: $($script:DocName)  (geladen in $([int]$script:IndexMs) ms, $($script:ObjCount) Objekte)"
    if ($result.Count -eq 1) { $grid.SelectedIndex = 0 }
}

function Set-ActiveTab {
    param([ValidateSet('Conn', 'Cred')][string]$Tab)
    $script:ActiveTab = $Tab
    $isConn = ($Tab -eq 'Conn')
    $ui.BtnTabConn.Style = $window.Resources[$(if ($isConn) { 'TabOn' } else { 'TabOff' })]
    $ui.BtnTabCred.Style = $window.Resources[$(if ($isConn) { 'TabOff' } else { 'TabOn' })]
    $tiles = ($settings.ConnLayoutMode -eq 'Tiles')
    $ui.GridConn.Visibility   = if ($isConn -and -not $tiles) { 'Visible' } else { 'Collapsed' }
    $ui.LstTiles.Visibility   = if ($isConn -and $tiles) { 'Visible' } else { 'Collapsed' }
    $ui.BarCrumbs.Visibility  = if ($isConn -and $tiles) { 'Visible' } else { 'Collapsed' }
    $ui.PnlLayoutSwitch.Visibility = if ($isConn) { 'Visible' } else { 'Collapsed' }
    $ui.ChkFavOnly.Visibility = if ($isConn) { 'Visible' } else { 'Collapsed' }
    $ui.BtnLayoutList.Style  = $window.Resources[$(if ($tiles) { 'TabOff' } else { 'TabOn' })]
    $ui.BtnLayoutTiles.Style = $window.Resources[$(if ($tiles) { 'TabOn' } else { 'TabOff' })]
    $ui.GridCred.Visibility   = if ($isConn) { 'Collapsed' } else { 'Visible' }
    $ui.BottomConn.Visibility = if ($isConn) { 'Visible' } else { 'Collapsed' }
    $ui.BottomCred.Visibility = if ($isConn) { 'Collapsed' } else { 'Visible' }
    $ui.CmbConnType.Visibility = if ($isConn) { 'Visible' } else { 'Collapsed' }
    $ui.ChkInline.Visibility   = if ($isConn) { 'Collapsed' } else { 'Visible' }
    $ui.ChkUnused.Visibility   = if ($isConn) { 'Collapsed' } else { 'Visible' }
    $ui.CmbScope.Items[5].Content = if ($isConn) { 'Host / Typ' } else { 'Verwendung' }
    Update-ViewSwitch
    $settings.LastTab = $Tab
    Update-View
}

function Update-ConnDetail {
    param($c)
    if ($c -and $c.DocKey) { $script:LoginDocKey = $c.DocKey }
    if (-not $c) { $ui.PnlConnDetail.Visibility = 'Collapsed'; $ui.TxtConnEmpty.Visibility = 'Visible'; return }
    $ui.PnlConnDetail.Visibility = 'Visible'; $ui.TxtConnEmpty.Visibility = 'Collapsed'
    $ui.TxtConnName.Text  = $c.Name
    $ui.TxtConnProto.Text = if ($c.Proto -eq 'Andere') { $c.Typ } else { $c.Proto }
    $ui.TxtConnGlyph.Text = $c.IconGlyph
    $ui.TxtConnGlyph.Foreground = $script:BrushConv.ConvertFromString($c.IconColor)
    $ui.TxtConnPath.Text  = if ($script:AllDocsMode -and $c.DocName) { "$($c.DocName)  ·  $($c.Path)" } else { $c.Path }
    $ui.TxtConnHost.Text  = if ($c.Host) { $c.Host } else { '–' }
    $defPort = switch ($c.Proto) { 'RDP' { 3389 } 'SSH' { 22 } default { 0 } }
    $ui.TxtConnPort.Text  = if ($c.Port -gt 0) { [string]$c.Port } elseif ($defPort) { "$defPort (Standard)" } else { '–' }
    $ui.TxtConnCred.Text  = if ($c.Cred) { "$($c.Username)   ·   $($c.CredName) ($($c.CredVia))" } else { 'keine hinterlegt – wird beim Verbinden abgefragt' }
    $ui.TxtConnDesc.Text  = $c.Description
    $ui.PnlRdpOpts.Visibility = if ($c.Proto -eq 'RDP') { 'Visible' } else { 'Collapsed' }
    $canStart = ($c.Proto -in 'RDP', 'SSH', 'Web') -and $c.Host
    $ui.BtnConnect.IsEnabled = [bool]$canStart
    $ui.TxtConnectLabel.Text = switch ($c.Proto) {
        'RDP' { 'RDP-Sitzung starten' } 'SSH' { 'SSH-Sitzung öffnen' } 'Web' { 'Im Browser öffnen' } default { 'Start nicht unterstützt' }
    }
    Update-LoginCombo $c
    $ui.BtnCopyHost.IsEnabled     = [bool]$c.Host
}

function Get-ProtoGlyph {
    param([string]$Proto)
    switch ($Proto) {
        'RDP' { return [string][char]0xE7F4 }
        'SSH' { return [string][char]0xE756 }
        'Web' { return [string][char]0xE774 }
        'VNC' { return [string][char]0xE7F4 }
        default { return [string][char]0xE71B }
    }
}

function Update-FolderList {
    # Neues Dokument: Baumzustand zurücksetzen
    $script:SelectedFolder = '\'
    $script:ExpandedPaths.Clear()
}

# ---------------------------------------------------------------- Zwischenablage
$script:ClipTimer = New-Object System.Windows.Threading.DispatcherTimer
$script:ClipTimer.Interval = [TimeSpan]::FromSeconds(1)
$script:ClipRemaining = 0
$script:ClipSecret = $null
$script:ClipTimer.Add_Tick({
    $script:ClipRemaining--
    if ($script:ClipRemaining -le 0) {
        $script:ClipTimer.Stop()
        try {
            if ([System.Windows.Clipboard]::ContainsText() -and [System.Windows.Clipboard]::GetText() -eq $script:ClipSecret) {
                [System.Windows.Clipboard]::Clear()
                Set-Status 'Zwischenablage geleert.'
            }
        } catch { }
        $script:ClipSecret = $null
    } else {
        Set-Status "Passwort in Zwischenablage – wird in $($script:ClipRemaining)s geleert"
    }
})

function Get-Selected {
    if ($script:ActiveTab -eq 'Conn') {
        $c = $ui.GridConn.SelectedItem
        if (-not $c) { Set-Status 'Keine Verbindung ausgewählt.'; return $null }
        if (-not $c.Cred) { Set-Status "Für '$($c.Name)' sind keine Anmeldedaten hinterlegt."; return $null }
        return $c.Cred
    }
    $e = $ui.GridCred.SelectedItem
    if (-not $e) { Set-Status 'Kein Credential ausgewählt.' }
    return $e
}

function Copy-User {
    if ($script:ActiveTab -eq 'Conn') {
        $c = $ui.GridConn.SelectedItem; if (-not $c) { Set-Status 'Keine Verbindung ausgewählt.'; return }
        $l = Get-SelectedLogin $c
        if (-not $l.User) { Set-Status 'Für das gewählte Konto ist kein Benutzername hinterlegt.'; return }
        [System.Windows.Clipboard]::SetText($l.User)
        Show-Toast "Benutzername kopiert: $($l.User)"
        return
    }
    $e = Get-Selected; if (-not $e) { return }
    if (-not $e.Username) { Set-Status 'Kein Benutzername hinterlegt.'; return }
    [System.Windows.Clipboard]::SetText($e.Username)
    Set-Status "Benutzername '$($e.Username)' kopiert."
    Show-Toast "Benutzername kopiert: $($e.Username)"
}

function Copy-Password {
    if ($script:ActiveTab -eq 'Conn') {
        $c = $ui.GridConn.SelectedItem; if (-not $c) { Set-Status 'Keine Verbindung ausgewählt.'; return }
        $l = Get-SelectedLogin $c
        if (-not $l.Password) { Set-Status 'Für das gewählte Konto ist kein Passwort hinterlegt.'; return }
        Copy-Secret $l.Password "Passwort ($($l.Label)) kopiert – wird in ${ClipboardClearSeconds} s gelöscht"
        return
    }
    $e = Get-Selected; if (-not $e) { return }
    $pw = ConvertTo-PlainText (Get-Prop $e.Source $e.PwProps)
    if (-not $pw) { Set-Status 'Kein Passwort gespeichert (oder nicht lesbar – Dokument-Passwort korrekt?).'; return }
    Copy-Secret $pw "Passwort kopiert – wird in ${ClipboardClearSeconds} s aus der Zwischenablage gelöscht"
    Set-Status "Passwort von '$($e.Name)' kopiert – wird in ${ClipboardClearSeconds}s geleert"
}

function Copy-Secret {
    param([string]$Secret, [string]$Toast)
    [System.Windows.Clipboard]::SetText($Secret)
    $script:ClipSecret = $Secret
    $script:ClipRemaining = $ClipboardClearSeconds
    $script:ClipTimer.Stop(); $script:ClipTimer.Start()
    if ($Toast) { Show-Toast $Toast }
}

function Open-CredLink {
    if (-not $settings.CredLinks) { Set-Status 'Links öffnen ist in den Einstellungen ausgeschaltet.'; return }
    $e = Get-Selected; if (-not $e) { return }
    if (-not $e.Url) { Set-Status "Für '$($e.Name)' ist kein Link hinterlegt."; return }
    $url = ConvertTo-WebUrl $e.Url
    if (-not $url) { Set-Status "Kein gültiger Web-Link (nur http/https): $($e.Url)"; return }
    # Passwort vor dem Start kopieren, damit es bereits bereitliegt, wenn der Browser die Seite zeigt
    $pw = if ($settings.CredLinkCopyPassword) { ConvertTo-PlainText (Get-Prop $e.Source $e.PwProps) } else { '' }
    if ($pw) { Copy-Secret $pw $null }
    try { Start-Process $url }
    catch { Show-Error "Link konnte nicht geöffnet werden:`n`n$url`n`n$($_.Exception.Message)"; return }
    if ($pw) {
        Show-Toast "Link geöffnet – Passwort in der Zwischenablage (${ClipboardClearSeconds} s)"
        Set-Status "'$($e.Name)' im Browser geöffnet – Passwort wird in ${ClipboardClearSeconds}s geleert."
    } else {
        Show-Toast "Geöffnet: $url"
        Set-Status "'$($e.Name)' im Browser geöffnet."
    }
    Write-Log "Link aus Credential geöffnet: $($e.Name)"
}

function Copy-Host {
    $c = $ui.GridConn.SelectedItem
    if (-not $c -or -not $c.Host) { Set-Status 'Keine Verbindung mit Host ausgewählt.'; return }
    [System.Windows.Clipboard]::SetText($c.Host)
    Show-Toast "Host kopiert: $($c.Host)"
}

# ================================================================ Wartung (Wartungstool im eingebetteten Edge/WebView2)
# Das Wartungstool (HTML) läuft unverändert im Fenster; über chrome.webview-Nachrichten fragt es den Launcher,
# welche Royal-Verbindung zu einem Gerät gehört, und lässt sie starten. Kein Webserver, kein offener Port.
$script:WartungHost = 'wartung.royallauncher'
$script:WartungWin  = $null
$script:WartungCore = $null
$script:WebView2Loaded = $false
$script:DialogOwner = $null

function Get-AllConnEntries {
    $all = New-Object System.Collections.ArrayList
    foreach ($k in @($script:DocCache.Keys)) { $src = $script:DocCache[$k].ConnEntries; if ($src) { [void]$all.AddRange([object[]]$src) } }
    if ($script:ConnEntries -and -not ($script:DocKey -and $script:DocCache.ContainsKey($script:DocKey))) { [void]$all.AddRange([object[]]$script:ConnEntries) }
    return [object[]]$all.ToArray()
}

# "FW-01 (Sophos)" -> "fw01sophos"
function ConvertTo-MatchKey { param([string]$Text) return ("$Text".ToLowerInvariant() -replace '[^a-z0-9äöüß]', '') }

# Host ohne Protokoll/Port/Pfad; bei Namen nur der erste Teil (fw01.kunde.local -> fw01), IP-Adressen bleiben ganz
function Get-HostKey {
    param([string]$Value)
    if (-not "$Value".Trim()) { return '' }
    $h = (Split-HostPort $Value 0)[0].ToLowerInvariant()
    if ($h -match '^\d{1,3}(\.\d{1,3}){3}$') { return $h }
    return (ConvertTo-MatchKey (($h -split '\.')[0]))
}

function Get-ConnKey { param($c) return "$($c.DocKey)|$($c.Id)" }

# Dokumente (Kunden), deren Name zum Kundennamen im Wartungstool passt
function Find-CustomerDocKeys {
    param([string]$Customer)
    $ck = ConvertTo-MatchKey $Customer
    if ($ck.Length -lt 2) { return @() }
    $keys = foreach ($k in @($script:DocCache.Keys)) {
        $dk = ConvertTo-MatchKey (($script:DocCache[$k].Name -split '[\\/]')[-1])
        if ($dk -and ($dk -eq $ck -or $dk.Contains($ck) -or ($dk.Length -ge 3 -and $ck.Contains($dk)))) { $k }
    }
    return @($keys)
}

function Find-CustomerFavorite {
    param([string]$Customer)
    $ck = ConvertTo-MatchKey $Customer
    if ($ck.Length -lt 2) { return $null }
    foreach ($f in Get-Favorites) {
        $fk = ConvertTo-MatchKey (([string]$f.Name -split '[\\/]')[-1])
        if ($fk -and ($fk -eq $ck -or $fk.Contains($ck) -or ($fk.Length -ge 3 -and $ck.Contains($fk)))) { return $f }
    }
    return $null
}

# Punktzahl, wie gut eine Royal-Verbindung zu einem Gerät aus dem Wartungstool passt (0 = gar nicht)
function Get-MatchScore {
    param($c, [string]$DevKey, [string[]]$HostKeys)
    $nk = ConvertTo-MatchKey $c.Name
    $hk = Get-HostKey $c.Host
    if ($DevKey -and $nk -eq $DevKey) { return 100 }
    if ($DevKey -and $hk -and $hk -eq $DevKey) { return 95 }
    if ($hk -and $HostKeys -contains $hk) { return 90 }
    if ($DevKey.Length -ge 3) {
        # Gerätename als eigenes Wort im Verbindungsnamen ("FW01 - Sophos XG")
        $words = @("$($c.Name)".ToLowerInvariant() -split '[^a-z0-9äöüß]+' | Where-Object { $_ })
        if ($words -contains $DevKey) { return 80 }
        if ($nk.StartsWith($DevKey) -or ($nk.Length -ge 3 -and $DevKey.StartsWith($nk))) { return 70 }
        if ($nk.Contains($DevKey) -or ($hk -and $hk.Contains($DevKey))) { return 55 }
    }
    return 0
}

# Alle Royal-Dokumente, die man einem Kunden zuordnen kann: Favoriten, Dokumentliste des Royal Servers, geladene
function Get-WartungDocs {
    $list = [ordered]@{}
    foreach ($f in Get-Favorites) { $list[[string]$f.Key] = [pscustomobject]@{ key = [string]$f.Key; name = [string]$f.Name; fav = $true; loaded = $false } }
    foreach ($d in @($ui.CmbDoc.ItemsSource)) {
        if (-not $d -or -not $d.Id) { continue }
        $k = "srv:$($d.Id)"
        if (-not $list.Contains($k)) { $list[$k] = [pscustomobject]@{ key = $k; name = [string]$d.Name; fav = $false; loaded = $false } }
    }
    foreach ($k in @($script:DocCache.Keys)) {
        if (-not $list.Contains($k)) { $list[$k] = [pscustomobject]@{ key = [string]$k; name = [string]$script:DocCache[$k].Name; fav = $false; loaded = $false } }
    }
    foreach ($v in $list.Values) { $v.loaded = $script:DocCache.ContainsKey($v.key) }
    return @($list.Values | Sort-Object name)
}

# Royal-Dokument laden (Favorit, Royal-Server-Dokument oder bereits geladen); der Launcher wechselt dabei auf das Dokument
function Open-WartungDoc {
    param([string]$Key, [string]$Name)
    if ($script:DocCache.ContainsKey($Key)) { return 'loaded' }
    $fav = Get-Favorite $Key
    if (-not $fav -and $Key -like 'srv:*') {
        $fav = [pscustomobject]@{ Key = $Key; Name = $Name; Source = 'srv'; Id = $Key.Substring(4); Path = ''; DocPw = '' }
    }
    if (-not $fav) { throw "Dokument '$Name' ist weder Favorit noch auf dem Royal Server bekannt. Bitte einmal im Launcher öffnen." }
    if ($script:Pending) { throw 'Der Launcher lädt gerade ein anderes Dokument – bitte kurz warten.' }
    Open-Favorite $fav
    return 'loading'
}

function Find-WartungMatches {
    param([string]$Customer, $Devices, [string]$DocKey)
    $all = Get-AllConnEntries
    $needsLoad = ''
    if ($DocKey) {
        # fest verknüpftes Kundendokument: nur dort suchen (ggf. erst laden)
        $custKeys = @($DocKey)
        if (-not $script:DocCache.ContainsKey($DocKey)) { $needsLoad = $DocKey }
    } else {
        $custKeys = @(Find-CustomerDocKeys $Customer)
    }
    # Gibt es ein passendes Kundendokument, wird nur dort gesucht – sonst in allen geladenen
    $pool = if ($custKeys.Count) { @($all | Where-Object { $custKeys -contains $_.DocKey }) } else { $all }
    $fav = if (-not $custKeys.Count) { Find-CustomerFavorite $Customer } else { $null }
    $result = foreach ($d in @($Devices)) {
        $dk = ConvertTo-MatchKey $d.name
        $hks = @((Get-HostKey ([string]$d.rdp)), (Get-HostKey ([string]$d.link)) | Where-Object { $_ })
        $hits = foreach ($c in $pool) {
            $sc = Get-MatchScore $c $dk $hks
            if ($sc -gt 0) {
                if ($c.Proto -in 'RDP', 'SSH', 'Web') { $sc += 2 }
                [pscustomobject]@{
                    key = Get-ConnKey $c; name = [string]$c.Name; proto = [string]$c.Proto; typ = [string]$c.Typ
                    host = [string]$c.Host; doc = [string]$c.DocName; path = [string]$c.Path; user = [string]$c.Username
                    score = $sc; canStart = [bool](($c.Proto -in 'RDP', 'SSH', 'Web') -and $c.Host)
                }
            }
        }
        [pscustomobject]@{ name = [string]$d.name; matches = @($hits | Sort-Object @{ e = 'score'; Descending = $true }, name | Select-Object -First 6) }
    }
    return [pscustomobject]@{
        devices  = @($result)
        docs     = @($custKeys | Where-Object { $script:DocCache.ContainsKey($_) } | ForEach-Object { [string]$script:DocCache[$_].Name })
        loaded   = $script:DocCache.Count
        favorite = if ($fav) { [string]$fav.Name } else { '' }
        favKey   = if ($fav) { [string]$fav.Key } else { '' }
        needsLoad = $needsLoad
    }
}

function Find-ConnByKey {
    param([string]$Key)
    return (Get-AllConnEntries | Where-Object { (Get-ConnKey $_) -eq $Key } | Select-Object -First 1)
}

function Start-ConnFromWartung {
    param($c, [switch]$Choose)
    if (-not $c) { throw 'Verbindung nicht (mehr) geladen.' }
    if ($c.Proto -notin 'RDP', 'SSH', 'Web') { throw "Verbindungstyp '$($c.Typ)' kann nicht direkt gestartet werden." }
    if ($c.DocKey) { $script:LoginDocKey = $c.DocKey }
    if ($Choose -or $settings.AskLoginOnConnect) {
        $login = Show-WartungLoginChooser $c
        if (-not $login) { Set-Status 'Verbinden abgebrochen.'; return $false }
    } else {
        $login = Get-DefaultLogin $c
    }
    Invoke-ConnStart $c $login
    return $true
}

# Kontoauswahl (Hauptadmin, zugeordnetes Credential oder Suche in den Credentials des Kunden) über dem Wartungsfenster
function Show-WartungLoginChooser {
    param($c)
    $script:DialogOwner = $script:WartungWin
    try { return (Show-LoginChooser $c) }
    finally { $script:DialogOwner = $null }
}

# Nur Web- und Mail-Links nach außen geben (Browser bzw. Mailprogramm)
function Open-ExternalLink {
    param([string]$Uri)
    if ($Uri -match '^mailto:') { Start-Process $Uri; return }
    $url = ConvertTo-WebUrl $Uri
    if ($url) { Start-Process $url } else { Write-Log "Wartung: Link blockiert ($Uri)" }
}

function Send-WartungJson {
    param($Object)
    if (-not $script:WartungCore) { return }
    try { $script:WartungCore.PostWebMessageAsJson(($Object | ConvertTo-Json -Depth 8 -Compress)) } catch { Write-Log "Wartung: Senden fehlgeschlagen: $($_.Exception.Message)" }
}

function Send-WartungEvent {
    param([string]$Name)
    if ($script:WartungCore) { Send-WartungJson ([pscustomobject]@{ event = $Name; loaded = $script:DocCache.Count }) }
}

# Nachrichten werden gesammelt und erst nach dem WebView2-Ereignis abgearbeitet
# (die Kontoauswahl ist ein modaler Dialog – der darf nicht im Ereignis selbst laufen)
$script:WartungQueue = New-Object System.Collections.Queue
function Add-WartungMessage {
    param($e)
    # Nur Nachrichten der eigenen Seite annehmen
    if ("$($e.Source)" -notlike "https://$($script:WartungHost)/*") { return }
    $script:WartungQueue.Enqueue([string]$e.WebMessageAsJson)
    [void]$window.Dispatcher.BeginInvoke([action] { while ($script:WartungQueue.Count) { Invoke-WartungMessage $script:WartungQueue.Dequeue() } })
}

function Invoke-WartungMessage {
    param([string]$Json)
    $m = $null
    try { $m = $Json | ConvertFrom-Json } catch { return }
    if (-not $m -or -not $m.cmd) { return }
    $reply = [pscustomobject]@{ id = $m.id; ok = $true; data = $null; error = '' }
    try {
        switch ([string]$m.cmd) {
            'hello' { $reply.data = [pscustomobject]@{ version = $script:AppVersion; loaded = $script:DocCache.Count } }
            'match' { $reply.data = Find-WartungMatches ([string]$m.cust) $m.devices ([string]$m.docKey) }
            'docs'  { $reply.data = @(Get-WartungDocs) }
            'loadDoc' { $reply.data = Open-WartungDoc ([string]$m.key) ([string]$m.name) }
            'open' {
                $c = Find-ConnByKey ([string]$m.key)
                $reply.data = Start-ConnFromWartung $c -Choose:([bool]$m.choose)
            }
            'openHost' {
                # RDP-Ziele, die im Wartungstool selbst gepflegt sind: passende Royal-Verbindung bevorzugen
                $hk = Get-HostKey ([string]$m.host)
                $c = Get-AllConnEntries | Where-Object { $_.Proto -eq 'RDP' -and $hk -and (Get-HostKey $_.Host) -eq $hk } | Select-Object -First 1
                if ($c) { $reply.data = Start-ConnFromWartung $c -Choose:([bool]$m.choose) }
                else {
                    # Kein Royal-Eintrag: Credentials aus dem Dokument des Kunden anbieten
                    $docKey = if ($m.docKey) { [string]$m.docKey } else { @(Find-CustomerDocKeys ([string]$m.cust))[0] }
                    if (-not $docKey) { $docKey = $script:DocKey }
                    $tmp = [pscustomobject]@{ Name = $(if ($m.label) { [string]$m.label } else { [string]$m.host }); Host = [string]$m.host; Port = 0
                                              Proto = 'RDP'; Typ = 'RDP'; DocKey = $docKey; Cred = $null; CredVia = '' }
                    $login = $null
                    if ($m.choose -or $settings.AskLoginOnConnect) {
                        if ($docKey) { $script:LoginDocKey = $docKey }
                        $login = Show-WartungLoginChooser $tmp
                        if (-not $login) { Set-Status 'Verbinden abgebrochen.'; $reply.data = $false }
                    } else {
                        $ma = Get-MainAdmin $docKey
                        $login = if ($ma -and -not $m.user) { New-Login 'Main' $ma.User (Get-MainAdminPassword $ma) 'Hauptadmin' }
                                 else { New-Login 'None' ([string]$m.user) '' 'aus dem Wartungstool' }
                    }
                    if ($login) { Invoke-ConnStart $tmp $login; $reply.data = $true }
                }
            }
            'loadCustomer' {
                $f = Find-CustomerFavorite ([string]$m.cust)
                if (-not $f) { throw "Kein Favorit für '$($m.cust)' gefunden." }
                Open-Favorite $f
                $reply.data = [string]$f.Name
            }
            'openUrl' { Open-ExternalLink ([string]$m.url); $reply.data = $true }
            default { throw "Unbekannter Befehl: $($m.cmd)" }
        }
    } catch {
        $reply.ok = $false; $reply.error = $_.Exception.Message
        Write-Log "Wartung ($($m.cmd)): $($_.Exception.Message)"
    }
    Send-WartungJson $reply
}

# WebView2-Bibliotheken: neben der EXE (Release) oder unter lib\WebView2 im Projekt (Start aus dem Quellcode)
function Find-WebView2Dir {
    foreach ($d in (Join-Path $script:AppDir 'WebView2'), (Join-Path (Split-Path $script:AppDir -Parent) 'lib\WebView2')) {
        if (Test-Path -LiteralPath (Join-Path $d 'Microsoft.Web.WebView2.Wpf.dll')) { return $d }
    }
    return $null
}

function Find-WartungDir {
    foreach ($d in (Join-Path $script:AppDir 'wartung'), (Join-Path (Split-Path $script:AppDir -Parent) 'src\wartung')) {
        if (Test-Path -LiteralPath (Join-Path $d 'Wartungstool.html')) { return $d }
    }
    return $null
}

function Show-WartungWindow {
    if ($script:WartungWin) {
        if ($script:WartungWin.WindowState -eq 'Minimized') { $script:WartungWin.WindowState = 'Normal' }
        [void]$script:WartungWin.Activate()
        return
    }
    $wvDir = Find-WebView2Dir
    $script:WartungDir = Find-WartungDir
    if (-not $wvDir -or -not $script:WartungDir) {
        Show-Error ("Das Wartungstool ist nicht vollständig installiert.`n`n" +
            "Neben RoyalLauncher.exe werden die Ordner 'WebView2' und 'wartung' aus dem Release-ZIP benötigt.`n" +
            "Beim Start aus dem Quellcode: build\Build-Exe.ps1 einmal ausführen (legt lib\WebView2 an).")
        return
    }
    try {
        if (-not $script:WebView2Loaded) {
            Add-Type -Path (Join-Path $wvDir 'Microsoft.Web.WebView2.Core.dll')
            Add-Type -Path (Join-Path $wvDir 'Microsoft.Web.WebView2.Wpf.dll')
            $arch = if (-not [Environment]::Is64BitProcess) { 'win-x86' } else { 'win-x64' }
            try { if ("$([Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture)" -eq 'Arm64') { $arch = 'win-arm64' } } catch { }
            ('Microsoft.Web.WebView2.Core.CoreWebView2Environment' -as [type])::SetLoaderDllFolderPath((Join-Path $wvDir "runtimes\$arch\native"))
            $script:WebView2Loaded = $true
        }
        Add-Type -AssemblyName System.Drawing
        $wv = New-Object Microsoft.Web.WebView2.Wpf.WebView2
        $cp = New-Object Microsoft.Web.WebView2.Wpf.CoreWebView2CreationProperties
        # eigener Profilordner: Kunden, Vorlagen und laufende Wartungen bleiben über Neustarts erhalten
        $cp.UserDataFolder = Join-Path $env:LOCALAPPDATA 'RoyalLauncher\WebView2'
        $wv.CreationProperties = $cp
        try { $wv.DefaultBackgroundColor = [System.Drawing.Color]::FromArgb(255, 8, 9, 13) } catch { }
    } catch {
        Show-Error "Das Wartungsfenster konnte nicht erstellt werden:`n`n$($_.Exception.Message)`n`nIst die Microsoft Edge WebView2 Runtime installiert?"
        return
    }

    $w = New-Object System.Windows.Window
    $w.Title = "RoyalLauncher $($script:AppVersion) – Wartung"
    $wa = [System.Windows.SystemParameters]::WorkArea
    $w.Width = [Math]::Min(1100, $wa.Width * 0.9); $w.Height = [Math]::Min(900, $wa.Height * 0.9)
    $w.WindowStartupLocation = 'CenterScreen'
    $w.Background = (New-Object System.Windows.Media.BrushConverter).ConvertFromString('#08090D')
    if ($window.Icon) { $w.Icon = $window.Icon }
    $w.Content = $wv

    $wv.Add_CoreWebView2InitializationCompleted({
        param($s, $e)
        if (-not $e.IsSuccess) {
            $msg = if ($e.InitializationException) { $e.InitializationException.Message } else { 'unbekannter Fehler' }
            Show-Error "Microsoft Edge WebView2 konnte nicht gestartet werden:`n`n$msg`n`nBitte die WebView2 Runtime installieren (bei Windows 11 bereits enthalten)."
            if ($script:WartungWin) { $script:WartungWin.Close() }
            return
        }
        $core = $s.CoreWebView2
        $script:WartungCore = $core
        $core.SetVirtualHostNameToFolderMapping($script:WartungHost, $script:WartungDir, 'Allow')
        $core.Settings.AreDevToolsEnabled = $false
        $core.Settings.IsStatusBarEnabled = $false
        $core.Add_WebMessageReceived({ param($s2, $e2) Add-WartungMessage $e2 })
        $core.Add_NewWindowRequested({ param($s2, $e2) $e2.Handled = $true; Open-ExternalLink $e2.Uri })
        $core.Add_NavigationStarting({
            param($s2, $e2)
            if ("$($e2.Uri)" -notlike "https://$($script:WartungHost)/*") { $e2.Cancel = $true; Open-ExternalLink $e2.Uri }
        })
        $core.Navigate("https://$($script:WartungHost)/Wartungstool.html")
    })
    $w.Add_Closed({
        param($s, $e)
        $script:WartungCore = $null; $script:WartungWin = $null
        try { $s.Content.Dispose() } catch { }
    })
    $script:WartungWin = $w
    $w.Show()
    [void]$wv.EnsureCoreWebView2Async($null)
    Write-Log 'Wartungsfenster geöffnet'
}

# ---------------------------------------------------------------- Events
$ui.BtnList.Add_Click({
    try {
        Read-ServerFields
        Start-ServerCall -Command GetDocumentList -Label 'Lade Dokumentliste vom Royal Server'
    } catch { Show-Error $_.Exception.Message }
})

$ui.BtnCancel.Add_Click({ Stop-ServerCall 'Anfrage abgebrochen.' })

$ui.PwdServer.Add_KeyDown({
    param($s, $e)
    if ($e.Key -eq 'Return' -and $ui.BtnList.IsEnabled) {
        $ui.BtnList.RaiseEvent((New-Object System.Windows.RoutedEventArgs([System.Windows.Controls.Button]::ClickEvent)))
    }
})

$ui.BtnOpen.Add_Click({
    try {
        Read-ServerFields
        $d = $ui.CmbDoc.SelectedItem
        if (-not $d) {
            if (-not $settings.DocumentId) { throw 'Bitte zuerst Dokumente laden und eines auswählen.' }
            $d = [pscustomobject]@{ Id = $settings.DocumentId; Name = $settings.DocumentId }
        }
        Start-ServerCall -Command LoadDocument -Arguments @{ DocumentId = $d.Id; DocumentName = $d.Name } `
            -Label "Lade Dokument '$($d.Name)' vom Royal Server" `
            -Context @{ Doc = $d; DocPassword = $ui.PwdDoc.SecurePassword.Copy() }
    } catch { Show-Error $_.Exception.Message }
})

function Complete-DocumentLoad {
    param([string]$Name, [string]$Source = '')
    $script:DocName = $Name
    Set-Status 'Indiziere Verbindungen und Credentials ...'
    Build-Index
    Save-DocToCache -Source $Source
    Send-WartungEvent 'docs'
    Show-CurrentDocument
}

function Show-CurrentDocument {
    $Name = $script:DocName
    $script:SelectedGroup = $null
    $script:Layout = $null
    Update-FolderList
    $nConn = if ($script:ConnEntries) { $script:ConnEntries.Length } else { 0 }
    $nCred = if ($script:Entries) { $script:Entries.Length } else { 0 }
    $ui.TxtTabConn.Text = "Verbindungen  $nConn"
    $ui.TxtTabCred.Text = "Credentials  $nCred"
    Set-ActiveTab $(if ($settings.LastTab -eq 'Cred') { 'Cred' } else { 'Conn' })
    $window.Title = "RoyalLauncher $($script:AppVersion) – $Name"
    $info = $script:DocCache[$script:DocKey]
    $stand = if ($info) { "  ·  Stand $($info.LoadedAt.ToString('dd.MM. HH:mm')) ($($info.Source))" } else { '' }
    $ui.TxtDocTitle.Text = "$Name  ·  $nConn Verbindungen  ·  $nCred Credentials$stand"
    Update-FavoritesBar
    Update-DocsSidebar
    Set-ConnExpanded $false
    Update-Detail $null
    Update-ConnDetail $null
    $ui.TxtSearch.Focus() | Out-Null
    if ($nConn -eq 0 -and $nCred -eq 0) {
        $msg = "Im Dokument wurden weder Verbindungen noch Credentials gefunden.`n`n" +
               "Gelesene Objekte: $($script:ObjCount)`nTypen: $($script:TypeSummary)`n`n" +
               "Mögliche Ursachen: Dokument-Passwort fehlt/falsch, oder die Credentials liegen in einem anderen Dokument.`n`n" +
               "Protokoll: $script:LogFile"
        [System.Windows.MessageBox]::Show($msg, 'RoyalLauncher', 'OK', 'Information') | Out-Null
    }
}

$ui.BtnLocal.Add_Click({
    $dlg = New-Object Microsoft.Win32.OpenFileDialog
    $dlg.Filter = 'Royal TS Dokument (*.rtsz)|*.rtsz|Alle Dateien (*.*)|*.*'
    if ($settings.PSObject.Properties['LastLocalFile'] -and $settings.LastLocalFile) {
        $dlg.InitialDirectory = Split-Path $settings.LastLocalFile -Parent
    }
    if (-not $dlg.ShowDialog($window)) { return }
    Invoke-Busy {
        Set-Status "Öffne '$($dlg.FileName)' ..."
        $settings | Add-Member -NotePropertyName LastLocalFile -NotePropertyValue $dlg.FileName -Force
        Save-Settings
        Open-LocalFileDoc -Path $dlg.FileName -DocPassword $ui.PwdDoc.SecurePassword
    }
})

$ui.TxtMfa.Add_PreviewTextInput({ param($s, $e) if ($e.Text -notmatch '^\d+$') { $e.Handled = $true } })

# Suche leicht verzögert ausführen, damit der Baum nicht bei jedem Tastendruck neu aufgebaut wird
$script:SearchTimer = New-Object System.Windows.Threading.DispatcherTimer
$script:SearchTimer.Interval = [TimeSpan]::FromMilliseconds(250)
$script:SearchTimer.Add_Tick({ $script:SearchTimer.Stop(); Update-View })
$ui.TxtSearch.Add_TextChanged({
    $ui.TxtPlaceholder.Visibility = if ($ui.TxtSearch.Text) { 'Collapsed' } else { 'Visible' }
    $script:SearchTimer.Stop(); $script:SearchTimer.Start()
})
$ui.CmbScope.Add_SelectionChanged({ Update-View })
$ui.TreeFolders.Add_SelectedItemChanged({
    if ($script:Rebuilding) { return }
    $item = $ui.TreeFolders.SelectedItem
    if (-not $item -or -not $item.Tag) { return }
    if ($item.Tag.Kind -eq 'Folder') {
        $script:SelectedFolder = $item.Tag.Path
        Update-View -NoTree
    } elseif ($item.Tag.Kind -eq 'Group') {
        $script:SelectedGroup = $item.Tag.Id
        Update-View -NoTree
    } else {
        $e = $item.Tag.Entry
        if (Test-CustomView) {
            if (-not (Test-InCustomScope $e)) { $script:SelectedGroup = $item.Tag.GroupId; Update-View -NoTree }
        } elseif (-not (Test-InFolder (Get-EPath $e) $script:SelectedFolder)) {
            $script:SelectedFolder = Get-EPath $e
            Update-View -NoTree
        }
        $g = Get-ActiveGrid
        $g.SelectedItem = $e
        if ($g.SelectedItem) { $g.ScrollIntoView($g.SelectedItem) }
        if ($ui.LstTiles.Visibility -eq 'Visible' -and $ui.LstTiles.Items.Contains($e)) { $ui.LstTiles.SelectedItem = $e; $ui.LstTiles.ScrollIntoView($e) }
    }
})
$ui.TreeFolders.AddHandler([System.Windows.Controls.TreeViewItem]::ExpandedEvent, [System.Windows.RoutedEventHandler]{
    param($s, $e)
    if ($script:Rebuilding -or $ui.TxtSearch.Text.Trim()) { return }
    $t = $e.OriginalSource.Tag
    if ($t -and $t.Kind -eq 'Folder') { [void]$script:ExpandedPaths.Add($t.Path) }
    if ($t -and $t.Kind -eq 'Group') { Set-GroupExpanded $t.Id $true }
})
$ui.TreeFolders.AddHandler([System.Windows.Controls.TreeViewItem]::CollapsedEvent, [System.Windows.RoutedEventHandler]{
    param($s, $e)
    if ($script:Rebuilding -or $ui.TxtSearch.Text.Trim()) { return }
    $t = $e.OriginalSource.Tag
    if ($t -and $t.Kind -eq 'Folder') { [void]$script:ExpandedPaths.Remove($t.Path) }
    if ($t -and $t.Kind -eq 'Group') { Set-GroupExpanded $t.Id $false }
})
# Doppelklick auf ein Credential im Baum = Benutzer kopieren
# Rechtsklick wählt das Element unter der Maus aus (WPF macht das standardmäßig nicht)
$ui.TreeFolders.Add_PreviewMouseRightButtonDown({
    param($s, $e)
    if ($e.ClickCount -ge 2) { if (Invoke-ItemDoubleClick 'Tree' $e 'Right') { $e.Handled = $true; return } }
    $item = Find-Ancestor $e.OriginalSource ([System.Windows.Controls.TreeViewItem])
    if ($item) { $item.IsSelected = $true; $item.Focus() | Out-Null }
})
foreach ($cb in 'ChkRegex', 'ChkInline', 'ChkUnused') {
    $ui[$cb].Add_Checked({ Update-View })
    $ui[$cb].Add_Unchecked({ Update-View })
}

$ui.GridCred.Add_SelectionChanged({ Update-Detail $ui.GridCred.SelectedItem })
$ui.GridCred.Add_PreviewMouseLeftButtonDown({
    param($s, $e)
    if ($e.ClickCount -ge 2) { if (Invoke-ItemDoubleClick 'GridCred' $e 'Left') { $e.Handled = $true; return } }
})
$ui.GridCred.Add_PreviewMouseRightButtonDown({
    param($s, $e)
    if ($e.ClickCount -ge 2) { if (Invoke-ItemDoubleClick 'GridCred' $e 'Right') { $e.Handled = $true; return } }
    $row = Find-Ancestor $e.OriginalSource ([System.Windows.Controls.DataGridRow])
    if ($row) { $ui.GridCred.SelectedItem = $row.Item; $row.Focus() | Out-Null }
})
$ui.GridConn.Add_SelectionChanged({ Update-ConnDetail $ui.GridConn.SelectedItem })
$ui.GridConn.Add_PreviewMouseRightButtonDown({
    param($s, $e)
    if ($e.ClickCount -ge 2) { if (Invoke-ItemDoubleClick 'GridConn' $e 'Right') { $e.Handled = $true; return } }
    $row = Find-Ancestor $e.OriginalSource ([System.Windows.Controls.DataGridRow])
    if ($row) { $ui.GridConn.SelectedItem = $row.Item; $row.Focus() | Out-Null }
})
# Umschalten erst nach Abschluss des Klicks (der Button bekommt dabei einen neuen Stil)
$ui.BtnTabConn.Add_Click({ if ($script:ActiveTab -ne 'Conn') { [void]$window.Dispatcher.BeginInvoke([action] { Set-ActiveTab 'Conn' }) } })
$ui.BtnTabCred.Add_Click({ if ($script:ActiveTab -ne 'Cred') { [void]$window.Dispatcher.BeginInvoke([action] { Set-ActiveTab 'Cred' }) } })
$ui.BtnConnect.Add_Click({ Start-SelectedConnection })
$ui.BtnMainAdmin.Add_Click({ Show-MainAdminDialog })
$ui.BtnFavToggle.Add_Click({ Toggle-CurrentFavorite })
$ui.BtnSideFav.Add_Click({ Toggle-CurrentFavorite; Update-DocsSidebar })
$ui.BtnSideRefresh.Add_Click({ Update-CurrentDocument })
$ui.CardDocs.ContextMenu = New-Object System.Windows.Controls.ContextMenu
$ui.CardDocs.Add_ContextMenuOpening({ param($s, $e) Build-DocsContextMenu $e })
$ui.BtnViewRoyal.Add_Click({ if ($settings.ConnView -ne 'Royal') { [void]$window.Dispatcher.BeginInvoke([action] { Set-ConnView 'Royal' }) } })
$ui.BtnViewCustom.Add_Click({ if ($settings.ConnView -ne 'Custom') { [void]$window.Dispatcher.BeginInvoke([action] { Set-ConnView 'Custom' }) } })
$ui.BtnNewGroup.Add_Click({ Add-NewGroup '' })
$ui.BtnLayoutList.Add_Click({ if ($settings.ConnLayoutMode -ne 'List') { [void]$window.Dispatcher.BeginInvoke([action] { Set-ConnLayout 'List' }) } })
$ui.BtnLayoutTiles.Add_Click({ if ($settings.ConnLayoutMode -ne 'Tiles') { [void]$window.Dispatcher.BeginInvoke([action] { Set-ConnLayout 'Tiles' }) } })
$ui.ChkAllDocs.Add_Click({
    $script:AllDocsMode = [bool]$ui.ChkAllDocs.IsChecked
    $script:SelectedFolder = '\'; $script:SelectedGroup = $null
    Update-ViewSwitch
    Update-View
    Update-DocsSidebar
})
$ui.ChkFavOnly.IsChecked = [bool]$settings.FavOnly
$ui.ChkFavOnly.Add_Click({ $settings.FavOnly = [bool]$ui.ChkFavOnly.IsChecked; Save-Settings; Update-View })

# Kacheln: Auswahl mit der (verborgenen) Liste synchron halten -> Details, Kopieren, Verbinden funktionieren identisch
$ui.LstTiles.Add_SelectionChanged({
    if ($script:SyncingSel) { return }
    $script:SyncingSel = $true
    try {
        $ui.GridConn.SelectedItems.Clear()
        $connSel = @($ui.LstTiles.SelectedItems | Where-Object { $_.Kind -eq 'Conn' })
        foreach ($it in $connSel) { if ($ui.GridConn.Items.Contains($it)) { [void]$ui.GridConn.SelectedItems.Add($it) } }
        if ($connSel.Count) { Update-ConnDetail $connSel[0] }
    } finally { $script:SyncingSel = $false }
})
$ui.LstTiles.Add_PreviewMouseRightButtonDown({
    param($s, $e)
    if ($e.ClickCount -ge 2) { if (Invoke-ItemDoubleClick 'Tiles' $e 'Right') { $e.Handled = $true; return } }
    $li = Find-Ancestor $e.OriginalSource ([System.Windows.Controls.ListBoxItem])
    if ($li -and -not $li.IsSelected) { $ui.LstTiles.SelectedItems.Clear(); $li.IsSelected = $true }
})
$ui.LstTiles.Add_PreviewKeyDown({
    param($s, $e)
    if ($e.Key -eq 'Back') { Exit-TileFolder; $e.Handled = $true }
    elseif ($e.Key -eq 'Return') {
        $it = $ui.LstTiles.SelectedItem
        if ($it -and $it.Kind -eq 'Folder') { Enter-TileFolder $it.Target; $e.Handled = $true }
    }
})
$ui.LstTiles.AddHandler([System.Windows.Controls.Primitives.ButtonBase]::ClickEvent, [System.Windows.RoutedEventHandler]{
    param($s, $e)
    $b = $e.OriginalSource
    if ($b -is [System.Windows.Controls.Button] -and "$($b.Tag)" -eq 'star' -and $b.DataContext) {
        Toggle-ConnFav @($b.DataContext.Id); $e.Handled = $true
    }
})
$ui.LstTiles.ContextMenu = New-Object System.Windows.Controls.ContextMenu
$ui.LstTiles.Add_ContextMenuOpening({ param($s, $e) Build-GridContextMenu $ui.LstTiles; if ($ui.LstTiles.ContextMenu.Items.Count -eq 0) { $e.Handled = $true } })
$ui.LstTiles.Add_PreviewMouseLeftButtonDown({
    param($s, $e)
    if ($e.ClickCount -ge 2) { if (Invoke-ItemDoubleClick 'Tiles' $e 'Left') { $e.Handled = $true; return } }
    $script:DragStart = $null; $script:DragPayload = $null
    if (-not (Test-CustomView)) { return }
    $li = Find-Ancestor $e.OriginalSource ([System.Windows.Controls.ListBoxItem])
    if ($li -and $li.IsSelected -and -not (Find-Ancestor $e.OriginalSource ([System.Windows.Controls.Button]))) {
        $ids = Get-SelectedConnIds
        if ($ids.Count) { $script:DragPayload = 'conn:' + ($ids -join ','); $script:DragStart = $e.GetPosition($null) }
    }
})
$ui.LstTiles.Add_PreviewMouseMove({ param($s, $e) Start-DragIfMoved $ui.LstTiles $e })

$ui.TreeFolders.ContextMenu = New-Object System.Windows.Controls.ContextMenu
$ui.TreeFolders.Add_ContextMenuOpening({ param($s, $e) Build-TreeContextMenu; if ($ui.TreeFolders.ContextMenu.Items.Count -eq 0) { $e.Handled = $true } })
$ui.GridConn.ContextMenu = New-Object System.Windows.Controls.ContextMenu
$ui.GridConn.Add_ContextMenuOpening({ param($s, $e) Build-GridContextMenu $ui.GridConn; if ($ui.GridConn.ContextMenu.Items.Count -eq 0) { $e.Handled = $true } })

# Drag & Drop: Verbindungen/Gruppen im Baum, Zeilen aus der Liste auf Gruppen ziehen
$ui.TreeFolders.Add_PreviewMouseLeftButtonDown({
    param($s, $e)
    if ($e.ClickCount -ge 2) { if (Invoke-ItemDoubleClick 'Tree' $e 'Left') { $e.Handled = $true; return } }
    $script:DragStart = $null; $script:DragPayload = $null
    if (-not (Test-CustomView)) { return }
    $item = Find-Ancestor $e.OriginalSource ([System.Windows.Controls.TreeViewItem])
    if (-not $item -or -not $item.Tag) { return }
    if ($item.Tag.Kind -eq 'Entry' -and $item.Tag.Entry.Id) { $script:DragPayload = "conn:$($item.Tag.Entry.Id)" }
    elseif ($item.Tag.Kind -eq 'Group' -and $item.Tag.Id -ne $script:NoneGroupId) { $script:DragPayload = "group:$($item.Tag.Id)" }
    if ($script:DragPayload) { $script:DragStart = $e.GetPosition($null) }
})
$ui.TreeFolders.Add_PreviewMouseMove({ param($s, $e) Start-DragIfMoved $ui.TreeFolders $e })
$ui.GridConn.Add_PreviewMouseLeftButtonDown({
    param($s, $e)
    if ($e.ClickCount -ge 2) { if (Invoke-ItemDoubleClick 'GridConn' $e 'Left') { $e.Handled = $true; return } }
    $script:DragStart = $null; $script:DragPayload = $null
    if (-not (Test-CustomView)) { return }
    $row = Find-Ancestor $e.OriginalSource ([System.Windows.Controls.DataGridRow])
    # nur bereits markierte Zeilen ziehen – sonst bleibt die normale Mehrfachauswahl erhalten
    if ($row -and $row.IsSelected) {
        $ids = Get-SelectedConnIds
        if ($ids.Count) { $script:DragPayload = 'conn:' + ($ids -join ','); $script:DragStart = $e.GetPosition($null) }
    }
})
$ui.GridConn.Add_PreviewMouseMove({ param($s, $e) Start-DragIfMoved $ui.GridConn $e })
$ui.TreeFolders.Add_DragOver({
    param($s, $e)
    $e.Effects = if ((Test-CustomView) -and $e.Data.GetDataPresent('RoyalLauncherDrag')) { [System.Windows.DragDropEffects]::Move } else { [System.Windows.DragDropEffects]::None }
    $e.Handled = $true
})
$ui.TreeFolders.Add_Drop({ param($s, $e) if (Test-CustomView) { Invoke-TreeDrop $e }; $e.Handled = $true })
$ui.BtnRefreshDoc.Add_Click({ Update-CurrentDocument })
$ui.CmbLoginAs.Add_SelectionChanged({
    if ($script:LoginComboBusy) { return }
    $it = $ui.CmbLoginAs.SelectedItem
    if (-not $it -or "$($it.Tag)" -ne 'Pick') { if ($it) { $script:LastLoginTag = "$($it.Tag)" }; return }
    # "Anderes Credential …" -> Auswahldialog öffnen (nach Abschluss der Auswahl)
    [void]$window.Dispatcher.BeginInvoke([action] {
        $c = $ui.GridConn.SelectedItem
        $l = if ($c) { Show-LoginChooser $c -PickOnly } else { $null }
        if ($l -and $l.Entry) { $script:PickedCred = $l.Entry; Update-LoginCombo $c 'Picked' }
        else { Update-LoginCombo $c $script:LastLoginTag }
    })
})
$ui.BtnCopyHost.Add_Click({ Copy-Host })
$ui.BtnConnCopyUser.Add_Click({ Copy-User })
$ui.BtnConnCopyPw.Add_Click({ Copy-Password })
$ui.CmbConnType.Add_SelectionChanged({ Update-View })
$ui.ChkRdpFull.IsChecked  = [bool]$settings.RdpFullscreen
$ui.ChkRdpMulti.IsChecked = [bool]$settings.RdpMultimon
foreach ($cb in 'ChkRdpFull', 'ChkRdpMulti') {
    $ui[$cb].Add_Click({
        $settings.RdpFullscreen = [bool]$ui.ChkRdpFull.IsChecked
        $settings.RdpMultimon   = [bool]$ui.ChkRdpMulti.IsChecked
        Save-Settings
    })
}

$ui.BtnCopyUser.Add_Click({ Copy-User })
$ui.BtnCopyPw.Add_Click({ Copy-Password })
$ui.BtnOpenLink.Add_Click({ Open-CredLink })
$ui.BtnWartung.Add_Click({ Show-WartungWindow })

$window.Add_PreviewKeyDown({
    param($s, $e)
    if ([System.Windows.Input.Keyboard]::Modifiers -eq [System.Windows.Input.ModifierKeys]::Control) {
        $k = "$($e.Key)"
        if ($k -match '^(D|NumPad)([1-9])$') { Switch-Favorite ([int]$Matches[2] - 1); $e.Handled = $true; return }
    }
    foreach ($action in $script:HotkeyActions.Keys) {
        $g = $script:Gestures[$action]
        if ($g -and $g.Matches($null, $e)) { Invoke-AppAction $action; $e.Handled = $true; return }
    }
    # Ziffernblock-Varianten für die Größe
    $ctrl = ([System.Windows.Input.Keyboard]::Modifiers -eq [System.Windows.Input.ModifierKeys]::Control)
    if ($ctrl -and $e.Key -eq 'Add')      { Invoke-AppAction 'ZoomIn';    $e.Handled = $true; return }
    if ($ctrl -and $e.Key -eq 'Subtract') { Invoke-AppAction 'ZoomOut';   $e.Handled = $true; return }
    if ($ctrl -and $e.Key -eq 'NumPad0')  { Invoke-AppAction 'ZoomReset'; $e.Handled = $true; return }

    if ($e.Key -eq 'Escape' -and $ui.TxtSearch.IsKeyboardFocused) { $ui.TxtSearch.Clear(); $e.Handled = $true }
    elseif ($e.Key -eq 'Down' -and $ui.TxtSearch.IsKeyboardFocused -and $ui.GridCred.Items.Count -gt 0) {
        $ui.GridCred.SelectedIndex = 0; $ui.GridCred.Focus() | Out-Null; $e.Handled = $true
    }
})

# Strg + Mausrad = Größe ändern
$window.Add_PreviewMouseWheel({
    param($s, $e)
    if ([System.Windows.Input.Keyboard]::Modifiers -eq [System.Windows.Input.ModifierKeys]::Control) {
        if ($e.Delta -gt 0) { Step-Zoom 1 } else { Step-Zoom -1 }
        $e.Handled = $true
    }
})

$ui.BtnZoomIn.Add_Click({ Step-Zoom 1 })
$ui.BtnZoomOut.Add_Click({ Step-Zoom -1 })
$ui.TxtZoom.Add_MouseLeftButtonUp({ Set-Zoom 1.0 })
$ui.BtnTheme.Add_Click({ Invoke-AppAction 'ToggleTheme' })
$ui.BtnSettings.Add_Click({ Show-SettingsDialog })
$ui.HdrConn.Add_MouseLeftButtonUp({ Set-ConnExpanded ($ui.PnlConn.Visibility -ne 'Visible') })
$window.Add_SourceInitialized({ Set-TitleBarTheme })

$window.Add_Closing({
    if ($script:Pending) { Stop-ServerCall 'Beendet.' }
    if ($script:WartungWin) { try { $script:WartungWin.Close() } catch { } }
    Invoke-Cleanup -All
    Save-Settings
    if ($script:ClipSecret) {
        try { if ([System.Windows.Clipboard]::GetText() -eq $script:ClipSecret) { [System.Windows.Clipboard]::Clear() } } catch { }
    }
    foreach ($k in @($script:DocCache.Keys)) { try { Close-RoyalDocument -Document $script:DocCache[$k].Doc } catch { } }
    if ($script:Doc -and -not (Test-DocCached $script:Doc)) { try { Close-RoyalDocument -Document $script:Doc } catch { } }
})

$window.Add_ContentRendered({
    # Passwort wird nie gespeichert -> Fokus direkt ins Passwortfeld
    if ($settings.RoyalServer) { $ui.PwdServer.Focus() | Out-Null }
})

if ($script:MfaParam) {
    Set-Status "Bereit. MFA wird unterstützt (Parameter -$($script:MfaParam.Name) von $($script:MfaParam.Cmd)). Tipp: Mit gespeicherter Dokument-ID direkt 'Öffnen' – dann reicht ein MFA-Code."
} else {
    Set-Status "Bereit. Passwort eingeben und Enter drücken (oder 'Anmelden & Dokumente laden'). MFA-Feld leer lassen."
}
try {
    Clear-SecureWorkDir
    [void](Get-SecureWorkDir)
    Write-Log "RoyalLauncher $($script:AppVersion) gestartet – Arbeitsordner verschlüsselt (EFS): $(if ($script:WorkDirEncrypted) { 'ja' } else { 'nein' })"
} catch { Write-Log "Arbeitsordner: $($_.Exception.Message)" }
$window.Title = "RoyalLauncher $($script:AppVersion)"
$script:ActiveTab = if ($settings.LastTab -eq 'Cred') { 'Cred' } else { 'Conn' }
try { Update-FavoritesBar } catch { Write-Log "Favoriten: $($_.Exception.Message)" }
try {
    Set-ActiveTab $script:ActiveTab
    $tc = [int]$settings.TileColumns; if ($tc -lt 1) { $tc = 5 }
    $window.Resources['TileCols'] = $tc
    Set-Theme $settings.Theme
    Set-Zoom ([double]$settings.Zoom) -NoSave
    Apply-Hotkeys
} catch {
    Write-Log "Startfehler (Theme/Zoom/Hotkeys): $($_.Exception.Message)"
    [System.Windows.MessageBox]::Show("Fehler beim Anwenden der Einstellungen:`n`n$($_.Exception.Message)`n`nDas Tool startet mit Standardwerten.", 'RoyalLauncher', 'OK', 'Warning') | Out-Null
}
$window.Add_ContentRendered({
    if ($settings.AutoLoadFavs -and (Get-Favorites).Count) { [void]$window.Dispatcher.BeginInvoke([action] { Request-LoadAllFavorites }) }
})
[void]$window.ShowDialog()
