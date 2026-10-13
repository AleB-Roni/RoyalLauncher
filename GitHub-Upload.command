#!/bin/bash
# Doppelklick-Upload nach GitHub (macOS)
# Erstellt beim ersten Mal das Repo (privat), lädt danach nur noch Änderungen hoch
# und kann auf Wunsch ein Release anstoßen – GitHub baut dann automatisch die EXE.

cd "$(dirname "$0")" || exit 1
OWNER="AleB-Roni"
REPO="RoyalLauncher"

pause() { read -r -p "$1" _; }

echo "=== RoyalLauncher → GitHub ==="
if ! command -v git >/dev/null 2>&1; then
  echo "git fehlt. Bitte einmal im Terminal ausführen:  xcode-select --install"
  pause "Enter zum Schließen"; exit 1
fi

if [ ! -d .git ]; then
  git init -b main >/dev/null
  echo "Neues Git-Repository angelegt."
fi
git config user.name  >/dev/null || git config user.name  "$OWNER"
git config user.email >/dev/null || git config user.email "$OWNER@users.noreply.github.com"

read -r -p "Was wurde geändert? (Enter = automatischer Text): " MSG
[ -z "$MSG" ] && MSG="Update $(date '+%Y-%m-%d %H:%M')"
git add -A
git commit -m "$MSG" >/dev/null 2>&1 && echo "Änderungen gespeichert: $MSG" || echo "Keine neuen Änderungen."

if ! git remote get-url origin >/dev/null 2>&1; then
  if command -v gh >/dev/null 2>&1 && gh auth status >/dev/null 2>&1; then
    echo "Lege privates Repo $OWNER/$REPO an ..."
    gh repo create "$OWNER/$REPO" --private --source . --remote origin >/dev/null || {
      echo "Repo existiert evtl. schon – verbinde nur."; git remote add origin "https://github.com/$OWNER/$REPO.git"; }
  else
    echo "Tipp: Mit der GitHub-CLI (brew install gh, dann gh auth login) geht das Anlegen automatisch."
    echo "Sonst das Repo zuerst auf github.com anlegen (privat, ohne README)."
    read -r -p "Repo-URL [https://github.com/$OWNER/$REPO.git]: " URL
    [ -z "$URL" ] && URL="https://github.com/$OWNER/$REPO.git"
    git remote add origin "$URL"
  fi
fi

echo "Lade hoch ..."
if ! git push -u origin main; then
  echo "Hochladen fehlgeschlagen (Anmeldung? Internet?)."
  pause "Enter zum Schließen"; exit 1
fi

echo ""
read -r -p "Neue Version veröffentlichen? Versionsnummer eingeben (z. B. 1.7.0) oder Enter zum Überspringen: " VER
if [ -n "$VER" ]; then
  VER="${VER#v}"
  if git tag "v$VER" && git push origin "v$VER"; then
    echo "Release v$VER angestoßen – GitHub baut jetzt die EXE (ca. 2–3 Minuten):"
    echo "  https://github.com/$OWNER/$REPO/actions"
    echo "  Danach unter: https://github.com/$OWNER/$REPO/releases"
  fi
fi
echo ""
pause "Fertig – Enter zum Schließen"
