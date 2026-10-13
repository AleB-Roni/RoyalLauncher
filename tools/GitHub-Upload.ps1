# Upload nach GitHub (Windows) – wird von GitHub-Upload.cmd per Doppelklick gestartet
$ErrorActionPreference = 'Continue'
Set-Location (Split-Path -Parent $PSScriptRoot)
$owner = 'AleB-Roni'
$repo  = 'RoyalLauncher'

function Pause-Exit { param([string]$Msg = 'Enter zum Schließen'); Read-Host $Msg | Out-Null }

Write-Host '=== RoyalLauncher -> GitHub ===' -ForegroundColor Cyan
if (-not (Get-Command git -ErrorAction SilentlyContinue)) {
    Write-Host 'git fehlt. Installation:  winget install --id Git.Git -e' -ForegroundColor Red
    Pause-Exit; exit 1
}

if (-not (Test-Path .git)) { git init -b main | Out-Null; Write-Host 'Neues Git-Repository angelegt.' }
if (-not (git config user.name))  { git config user.name $owner }
if (-not (git config user.email)) { git config user.email "$owner@users.noreply.github.com" }

$msg = Read-Host 'Was wurde geändert? (Enter = automatischer Text)'
if (-not $msg) { $msg = "Update $(Get-Date -Format 'yyyy-MM-dd HH:mm')" }
git add -A
git commit -m $msg 2>$null | Out-Null
if ($LASTEXITCODE -eq 0) { Write-Host "Änderungen gespeichert: $msg" } else { Write-Host 'Keine neuen Änderungen.' }

git remote get-url origin 2>$null | Out-Null
if ($LASTEXITCODE -ne 0) {
    $gh = Get-Command gh -ErrorAction SilentlyContinue
    $ghOk = $false
    if ($gh) { gh auth status 2>$null | Out-Null; $ghOk = ($LASTEXITCODE -eq 0) }
    if ($ghOk) {
        Write-Host "Lege privates Repo $owner/$repo an ..."
        gh repo create "$owner/$repo" --private --source . --remote origin | Out-Null
        if ($LASTEXITCODE -ne 0) { git remote add origin "https://github.com/$owner/$repo.git" }
    } else {
        Write-Host 'Tipp: Mit der GitHub-CLI (winget install GitHub.cli, dann gh auth login) geht das Anlegen automatisch.'
        Write-Host 'Sonst das Repo zuerst auf github.com anlegen (privat, ohne README).'
        $url = Read-Host "Repo-URL [https://github.com/$owner/$repo.git]"
        if (-not $url) { $url = "https://github.com/$owner/$repo.git" }
        git remote add origin $url
    }
}

Write-Host 'Lade hoch ...'
git push -u origin main
if ($LASTEXITCODE -ne 0) { Write-Host 'Hochladen fehlgeschlagen (Anmeldung? Internet?).' -ForegroundColor Red; Pause-Exit; exit 1 }

$ver = Read-Host "`nNeue Version veröffentlichen? Versionsnummer (z. B. 1.7.0) oder Enter zum Überspringen"
if ($ver) {
    $ver = $ver.TrimStart('v', 'V')
    git tag "v$ver"
    git push origin "v$ver"
    if ($LASTEXITCODE -eq 0) {
        Write-Host "Release v$ver angestoßen – GitHub baut jetzt die EXE (ca. 2–3 Minuten):" -ForegroundColor Green
        Write-Host "  https://github.com/$owner/$repo/actions"
        Write-Host "  Danach unter: https://github.com/$owner/$repo/releases"
    }
}
Pause-Exit 'Fertig – Enter zum Schließen'
