#!/usr/bin/env bash
# KnA desktop app on macOS and Linux, for your user only: downloads the complete package of the latest release and
# installs it, without questions. The same command updates it; settings, presets and queue stay.
#
#   Install / update:  curl -fsSL https://raw.githubusercontent.com/KonjikiNoYami1991/KnA/master/deploy/install-app.sh | bash
#   With options:      curl -fsSL https://raw.githubusercontent.com/KonjikiNoYami1991/KnA/master/deploy/install-app.sh | bash -s -- --uninstall
#   Options:           --help
#
# macOS: /Applications/KnA.app (~/Applications when that folder cannot be written).
# Linux: ~/.local/opt/kna, the command ~/.local/bin/kna and an entry in the applications menu.
#
# Works with the bash 3.2 of macOS.
set -euo pipefail

# Everything is in functions called on the last line: a script cut short by the network runs nothing.
REPO=KonjikiNoYami1991/KnA
TAG="" FORCE=0 DRY=0 YES=0 REMOVE=0 IT=0 TMP=""

# ---------------------------------------------------------------- language, output
t() { if [ "$IT" = 1 ]; then printf '%s' "$2"; else printf '%s' "$1"; fi; }
log() { printf '\033[1;35m[KnA]\033[0m %s\n' "$(t "$@")"; }
warn() { printf '\033[1;33m[KnA] %s\033[0m\n' "$(t "$@")" >&2; }
die() { printf '\033[1;31m[KnA] %s\033[0m\n' "$(t "$@")" >&2; exit 1; }
run() { if [ "$DRY" = 1 ]; then printf '  $ %s\n' "$*"; else "$@"; fi; }

choose_language() { # --lang, else KNA_INSTALL_LANG, else the system's language; English when it is not Italian
  local wanted="${1:-${KNA_INSTALL_LANG:-}}"
  # macOS: the first of the languages in System Settings (the second line of the list).
  if [ -z "$wanted" ] && [ "$(uname -s)" = Darwin ]; then
    wanted=$(defaults read -g AppleLanguages 2>/dev/null | sed -n '2s/[^a-zA-Z]*\([a-zA-Z]*\).*/\1/p' || true)
  fi
  wanted="${wanted:-${LC_ALL:-${LC_MESSAGES:-${LANG:-}}}}"
  case "$wanted" in it|it[_.-]*) IT=1 ;; *) IT=0 ;; esac
}

usage() {
  if [ "$IT" = 1 ]; then cat <<'TXT'
App desktop di KnA per macOS e Linux
  (nessuna opzione)  installa o aggiorna all'ultima release, senza domande
  --version X.Y.Z    una release precisa invece dell'ultima
  --force            reinstalla anche se è già aggiornata
  --dry-run          mostra che cosa farebbe, senza cambiare nulla
  --uninstall        toglie l'app; impostazioni e preset restano (--yes: senza conferma)
  --lang it|en       lingua dei messaggi (altrimenti quella del sistema)
TXT
  else cat <<'TXT'
KnA desktop app for macOS and Linux
  (no option)        install or update to the latest release, without questions
  --version X.Y.Z    a given release instead of the latest
  --force            reinstall even when already up to date
  --dry-run          show what it would do, without changing anything
  --uninstall        remove the app; settings and presets stay (--yes: no confirmation)
  --lang it|en       language of the messages (otherwise the system's)
TXT
  fi
}

# ---------------------------------------------------------------- this computer
detect_system() {
  local m; m=$(uname -m)
  case "$(uname -s)" in
    Darwin)
      OS=macos
      # A terminal running through Rosetta says x86_64 on Apple Silicon.
      if [ "$(sysctl -n hw.optional.arm64 2>/dev/null || true)" = 1 ]; then m=arm64; fi
      # The names of the packages from 3.3, then the ones up to 3.2.1.
      case "$m" in
        arm64) PACKAGES="KnA-macOS-AppleSilicon.zip KnA-macOS-osx-arm64.app.zip" ;;
        *) PACKAGES="KnA-macOS-Intel.zip KnA-macOS-osx-x64.app.zip" ;;
      esac
      # Where it already is, else Applications, else the user's own Applications.
      if [ -d /Applications/KnA.app ]; then DEST=/Applications/KnA.app
      elif [ -d "$HOME/Applications/KnA.app" ]; then DEST="$HOME/Applications/KnA.app"
      elif [ -w /Applications ]; then DEST=/Applications/KnA.app
      else DEST="$HOME/Applications/KnA.app"; fi
      PROGRAM="$DEST/Contents/MacOS/KnA"
      DATA="$HOME/Library/Application Support/KnA" ;;
    Linux)
      OS=linux
      case "$m" in
        x86_64|amd64) PACKAGES="KnA-Linux-x64.tar.gz KnA-portable-linux-x64.tar.gz" ;;
        aarch64|arm64) PACKAGES="KnA-Linux-ARM64.tar.gz KnA-portable-linux-arm64.tar.gz" ;;
        *) die "Unsupported processor: $m (x86_64 and aarch64 only)." "Processore non supportato: $m (solo x86_64 e aarch64)." ;;
      esac
      DEST="$HOME/.local/opt/kna"
      PROGRAM="$DEST/KnA"
      DATA="${XDG_CONFIG_HOME:-$HOME/.config}/KnA"
      LINK="$HOME/.local/bin/kna"
      # Not "kna.desktop": KnA itself writes and removes that one ("Send to" in its settings).
      MENU="${XDG_DATA_HOME:-$HOME/.local/share}/applications/io.github.konjikinoyami1991.kna.desktop" ;;
    *) die "This script is for macOS and Linux; on Windows use install-app.ps1." "Questo script è per macOS e Linux; su Windows usa install-app.ps1." ;;
  esac
}

plist() { plutil -extract "$2" raw -o - "$1/Contents/Info.plist" 2>/dev/null || true; }

installed_version() {
  if [ "$OS" = macos ]; then plist "$DEST" CFBundleShortVersionString
  else sed 's/^v//' "$DEST/.kna-installer" 2>/dev/null || true; fi
}

# Only a folder that holds KnA, put there by this script, is ever replaced or removed.
check_dest() {
  [ -e "$DEST" ] || return 0
  if [ "$OS" = macos ]; then [ "$(plist "$DEST" CFBundleIdentifier)" = io.github.konjikinoyami1991.kna ] && return 0
  else [ -f "$DEST/.kna-installer" ] && return 0; fi
  die "$DEST exists but was not installed by this script: leaving it alone. Move it and run the command again." \
      "$DEST esiste ma non l'ha installata questo script: non la tocco. Spostala e rilancia il comando."
}

check_closed() {
  [ "$DRY" = 1 ] && return 0
  # Linux names a process after the file it was started with: "kna" through the link in ~/.local/bin.
  if pgrep -u "$(id -u)" -x 'KnA|kna' >/dev/null 2>&1; then
    die "KnA is open: close it (its encodes resume at the next start) and run the command again." \
        "KnA è aperta: chiudila (le codifiche riprendono al prossimo avvio) e rilancia il comando."
  fi
}

# ---------------------------------------------------------------- uninstall
uninstall() {
  check_dest
  [ -e "$DEST" ] || die "KnA is not installed in $DEST." "KnA non è installata in $DEST."
  check_closed
  if [ "$YES" = 0 ] && [ "$DRY" = 0 ]; then
    local answer=""
    # The script itself comes from standard input: the answer is read from the terminal.
    (exec </dev/tty) 2>/dev/null || die "No terminal to ask for confirmation: add --yes." "Nessun terminale per chiedere conferma: aggiungi --yes."
    printf '%s ' "$(t "Remove KnA from $DEST? [y/N]" "Tolgo KnA da $DEST? [s/N]")" >/dev/tty
    read -r answer </dev/tty || true
    case "$answer" in y|Y|yes|s|S|si|sì) ;; *) log "Nothing was changed." "Non è cambiato nulla."; return 0 ;; esac
  fi
  run rm -rf "$DEST"
  if [ "$OS" = linux ]; then
    if [ "$(readlink "$LINK" 2>/dev/null || true)" = "$PROGRAM" ]; then run rm -f "$LINK"; fi
    run rm -f "$MENU"
  fi
  if [ "$DRY" = 1 ]; then log "Only a dry run: nothing was changed." "Era solo una prova: non è cambiato nulla."; return 0; fi
  log "KnA removed. Settings, presets and logs are still in $DATA" "KnA rimossa. Impostazioni, preset e log sono rimasti in $DATA"
}

# ---------------------------------------------------------------- release
find_release() {
  local url name json
  if [ -z "$TAG" ]; then
    url=$(curl -fsSL -o /dev/null -w '%{url_effective}' "https://github.com/$REPO/releases/latest") \
      || die "GitHub cannot be reached: check the connection and try again." "GitHub non è raggiungibile: controlla la connessione e riprova."
    TAG=${url##*/}
  fi
  case "$TAG" in v*) ;; *) die "No KnA release found on GitHub." "Nessuna release di KnA trovata su GitHub." ;; esac
  URL=""
  for name in $PACKAGES; do   # not following the redirect: its signed address answers to GET only
    if curl -fsI -o /dev/null "https://github.com/$REPO/releases/download/$TAG/$name"; then
      URL="https://github.com/$REPO/releases/download/$TAG/$name"; PACKAGE=$name; break
    fi 2>/dev/null
  done
  [ -n "$URL" ] || die "The release $TAG has no package for this computer." "La release $TAG non ha un pacchetto per questo computer."
  # Checksum and size as GitHub publishes them. Its API allows 60 requests an hour per address: without an answer the
  # installation goes on and says so.
  json=$(curl -fsSL "https://api.github.com/repos/$REPO/releases/tags/$TAG" 2>/dev/null || true)
  read -r SHA SIZE <<TXT || true
$(printf '%s\n' "$json" | awk -v end="/$PACKAGE\"" '
    /"digest":/ { d = $0; sub(/.*sha256:/, "", d); sub(/".*/, "", d) }
    /"size":/ { s = $0; gsub(/[^0-9]/, "", s) }
    /"browser_download_url":/ && index($0, end) { print d, s; exit }')
TXT
}

sha256() { if command -v sha256sum >/dev/null 2>&1; then sha256sum "$1" | cut -d' ' -f1; else shasum -a 256 "$1" | cut -d' ' -f1; fi; }

download() {
  local parent free need
  parent=$(dirname "$DEST")
  run mkdir -p "$parent"
  if [ -n "${SIZE:-}" ] && [ -d "$parent" ]; then
    need=$((SIZE * 4 / 1048576))   # the package, and what is inside
    free=$(df -Pk "$parent" | awk 'NR==2 {print int($4 / 1024)}')
    if [ "$free" -lt "$need" ]; then
      die "Not enough disk space: $free MB free, about $need MB needed." "Spazio su disco insufficiente: $free MB liberi, ne servono circa $need."
    fi
  fi
  log "Downloading KnA ${TAG#v} ($PACKAGE${SIZE:+, $((SIZE / 1048576)) MB})…" "Scarico KnA ${TAG#v} ($PACKAGE${SIZE:+, $((SIZE / 1048576)) MB})…"
  if [ "$DRY" = 1 ]; then printf '  $ curl %s\n' "$URL"; return 0; fi
  # Next to the destination: the new version is then put in place with a rename.
  TMP=$(mktemp -d "$parent/.kna-download.XXXXXX")
  curl -fL --retry 3 --progress-bar -o "$TMP/package" "$URL" || die "Download failed: try again." "Download non riuscito: riprova."
  if [ -z "${SHA:-}" ]; then
    warn "GitHub did not give the package's checksum: only its integrity is checked." "GitHub non ha dato il checksum del pacchetto: ne controllo solo l'integrità."
  elif [ "$(sha256 "$TMP/package")" != "$SHA" ]; then
    die "The downloaded package is not the published one (different SHA-256): deleted. Try again." \
        "Il pacchetto scaricato non è quello pubblicato (SHA-256 diverso): eliminato. Riprova."
  fi
  mkdir "$TMP/x"
  if [ "$OS" = macos ]; then ditto -x -k "$TMP/package" "$TMP/x"; else tar -xzf "$TMP/package" -C "$TMP/x"; fi \
    || die "The package is damaged: try again." "Il pacchetto è danneggiato: riprova."
  rm -f "$TMP/package"
}

swap_in() { # $1 = the new version; the old one is deleted only when the new one is in its place
  check_closed
  if [ -e "$DEST" ]; then mv "$DEST" "$TMP/old"; fi
  if ! mv "$1" "$DEST"; then
    if [ -e "$TMP/old" ]; then mv "$TMP/old" "$DEST"; fi
    die "The new version cannot be put in $DEST: the previous one stays." "Non riesco a mettere la versione nuova in $DEST: resta quella di prima."
  fi
}

# ---------------------------------------------------------------- macOS
find_brew() {
  local b
  for b in /opt/homebrew/bin/brew /usr/local/bin/brew; do if [ -x "$b" ]; then BREW=$b; return 0; fi; done
  return 1
}

# Up to 3.2.1 the Mac app came without FFmpeg and took Homebrew's; from 3.3 it is inside the app.
mac_ffmpeg() { # $1 = the app
  local f
  if [ -n "$(find "$1/Contents" -name ffmpeg -type f | head -1)" ]; then return 0; fi
  for f in /opt/homebrew/bin/ffmpeg /usr/local/bin/ffmpeg; do if [ -x "$f" ]; then return 0; fi; done
  log "KnA ${TAG#v} for Mac needs FFmpeg from Homebrew: installing it (from 3.3 it is inside the app)." \
      "KnA ${TAG#v} per Mac usa l'FFmpeg di Homebrew: lo installo (dalla 3.3 è dentro l'app)."
  if ! find_brew; then
    (exec </dev/tty) 2>/dev/null || die "Homebrew is missing and its installer needs a terminal: see https://brew.sh" \
                                        "Manca Homebrew e il suo programma di installazione vuole un terminale: vedi https://brew.sh"
    log "Homebrew is missing: its official installer starts now and asks for the Mac's password." \
        "Manca Homebrew: parte il suo programma di installazione ufficiale, che chiede la password del Mac."
    curl -fsSL -o "$TMP/homebrew.sh" https://raw.githubusercontent.com/Homebrew/install/HEAD/install.sh \
      || die "Homebrew cannot be downloaded." "Homebrew non si scarica."
    /bin/bash "$TMP/homebrew.sh" </dev/tty || true
    find_brew || die "Homebrew was not installed: the reason is above." "Homebrew non è stato installato: il motivo è qui sopra."
  fi
  if [ "$(uname -m)" = x86_64 ]; then
    log "On an Intel Mac Homebrew may have to compile it: that can take an hour or more." "Su un Mac Intel Homebrew può doverlo compilare: può volerci un'ora o più."
  fi
  "$BREW" install ffmpeg </dev/null || die "FFmpeg was not installed: the reason is above." "FFmpeg non è stato installato: il motivo è qui sopra."
}

install_macos() {
  local app="$TMP/x/KnA.app" min have
  [ -x "$app/Contents/MacOS/KnA" ] || die "The package does not contain KnA.app." "Il pacchetto non contiene KnA.app."
  min=$(plist "$app" LSMinimumSystemVersion); have=$(sw_vers -productVersion)
  if [ -n "$min" ] && [ "$(printf '%s\n%s\n' "$min" "$have" | sort -t. -k1,1n -k2,2n | head -1)" != "$min" ]; then
    die "KnA ${TAG#v} needs macOS $min or later (this Mac has $have)." "KnA ${TAG#v} richiede macOS $min o successivo (questo Mac ha $have)."
  fi
  # Packages up to 3.2.1 carry an incomplete signature: it is made again here, on this Mac only.
  if ! codesign --verify --deep --strict "$app" 2>/dev/null; then
    find "$app" -name '._*' -type f -delete
    codesign --force --deep --sign - "$app" 2>/dev/null || true
    codesign --verify --deep --strict "$app" 2>/dev/null \
      || warn "The app's signature is not complete: macOS may refuse to open it." "La firma dell'app non è completa: macOS potrebbe rifiutarsi di aprirla."
  fi
  mac_ffmpeg "$app"
  swap_in "$app"
}

# ---------------------------------------------------------------- Linux
as_root() { log "Administrator rights needed: $*" "Servono i diritti di amministratore: $*"; sudo "$@"; }

# What .NET and the window need from the system: every desktop has them, a minimal one may not.
linux_libraries() {
  local lib known missing="" p icu ssl
  known=$(PATH="$PATH:/sbin:/usr/sbin" ldconfig -p 2>/dev/null || true)
  [ -n "$known" ] || return 0   # no list (NixOS…): nothing to compare with
  for lib in libicuuc libssl libfontconfig libX11 libICE libSM libXext libXi libXrandr libXcursor; do
    case "$known" in *"$lib.so"*) ;; *) missing="$missing $lib" ;; esac
  done
  # Without any font the window cannot open.
  if command -v fc-list >/dev/null 2>&1 && [ -z "$(fc-list 2>/dev/null)" ]; then missing="$missing fonts"; fi
  [ -n "$missing" ] || return 0
  log "Missing from the system:$missing" "Mancano al sistema:$missing"
  if command -v apt-get >/dev/null 2>&1; then
    as_root apt-get update -qq
    icu=$(apt-cache pkgnames libicu | grep -E '^libicu[0-9]+$' | sort -V | tail -1 || true)
    ssl=""; for p in libssl3t64 libssl3; do if apt-cache show "$p" >/dev/null 2>&1; then ssl=$p; break; fi; done
    # shellcheck disable=SC2086  # empty when the system has no such package
    as_root apt-get install -y $icu $ssl fonts-dejavu-core libfontconfig1 libx11-6 libice6 libsm6 libxext6 libxi6 libxrandr2 libxcursor1 </dev/null
  elif command -v dnf >/dev/null 2>&1; then
    as_root dnf install -y libicu openssl-libs dejavu-sans-fonts fontconfig libX11 libICE libSM libXext libXi libXrandr libXcursor </dev/null
  elif command -v pacman >/dev/null 2>&1; then
    as_root pacman -S --needed --noconfirm icu openssl ttf-dejavu fontconfig libx11 libice libsm libxext libxi libxrandr libxcursor </dev/null
  else
    warn "Unknown package manager: install them yourself, KnA may not start without." "Gestore di pacchetti sconosciuto: installale tu, senza KnA potrebbe non partire."
    return 0
  fi || die "The libraries were not installed: the reason is above." "Le librerie non sono state installate: il motivo è qui sopra."
}

install_linux() {
  local new="$TMP/x/KnA"
  [ -f "$new/KnA" ] || die "The package does not contain KnA." "Il pacchetto non contiene KnA."
  linux_libraries
  chmod 755 "$new/KnA"
  # An installed app keeps its settings in the user's folder, not next to the program: no portable marker, no data.
  rm -rf "$new/portable.txt" "$new/data"
  echo "$TAG" > "$new/.kna-installer"
  swap_in "$new"
}

linux_menu() {
  if [ "$DRY" = 1 ]; then printf '  $ %s\n  $ %s\n' "$LINK" "$MENU"; return 0; fi
  mkdir -p "$(dirname "$LINK")" "$(dirname "$MENU")"
  if [ ! -e "$LINK" ] || [ -L "$LINK" ]; then ln -sfn "$PROGRAM" "$LINK"; fi
  cat > "$MENU" <<TXT
[Desktop Entry]
Type=Application
Name=KnA - Konjiki no Autoencoder
Comment=Video and audio encoder
Comment[it]=Encoder video e audio
Exec="$PROGRAM" %F
Icon=$DEST/kna.png
Terminal=false
Categories=AudioVideo;Video;
MimeType=video/x-matroska;video/mp4;video/x-msvideo;video/quicktime;video/webm;video/mp2t;video/mpeg;
TXT
}

# ---------------------------------------------------------------- main
main() {
  local lang="" a
  a=" $* "; case "$a" in *" --lang it "*) lang=it ;; *" --lang en "*) lang=en ;; esac
  choose_language "$lang"
  while [ $# -gt 0 ]; do
    case "$1" in
      --version) [ -n "${2:-}" ] || die "--version needs a number, e.g. 3.2.1" "--version vuole un numero, per esempio 3.2.1"; TAG="v${2#v}"; shift ;;
      --lang) case "${2:-}" in it|en) shift ;; *) die "--lang: it or en" "--lang: it oppure en" ;; esac ;;
      --force) FORCE=1 ;;
      --dry-run) DRY=1 ;;
      --yes|-y) YES=1 ;;
      --uninstall) REMOVE=1 ;;
      -h|--help) usage; exit 0 ;;
      *) usage >&2; die "Unknown option: $1" "Opzione sconosciuta: $1" ;;
    esac
    shift
  done
  [ "$(id -u)" != 0 ] || die "Run it as your own user, without sudo: the app is installed for that user." \
                             "Lancialo con il tuo utente, senza sudo: l'app si installa per quell'utente."
  detect_system
  if [ "$REMOVE" = 1 ]; then uninstall; return 0; fi

  trap 'if [ -n "$TMP" ]; then rm -rf "$TMP"; fi' EXIT
  check_dest
  find_release
  if [ "$(installed_version)" = "${TAG#v}" ] && [ -x "$PROGRAM" ] && [ "$FORCE" = 0 ]; then
    log "KnA ${TAG#v} is already installed and up to date." "KnA ${TAG#v} è già installata e aggiornata."
    if [ "$OS" = linux ]; then linux_menu; fi
    return 0
  fi
  check_closed   # before a long download, not only after
  download
  if [ "$DRY" = 1 ]; then
    log "It would go to $DEST" "Andrebbe in $DEST"
    if [ "$OS" = linux ]; then linux_menu; fi
    log "Only a dry run: nothing was changed." "Era solo una prova: non è cambiato nulla."
    return 0
  fi
  "install_$OS"
  if [ "$OS" = linux ]; then
    linux_menu
    log "KnA ${TAG#v} is installed: open it from the applications menu, or with $LINK" "KnA ${TAG#v} è installata: aprila dal menù delle applicazioni, oppure con $LINK"
  else
    log "KnA ${TAG#v} is installed: open it from $(dirname "$DEST")" "KnA ${TAG#v} è installata: aprila da $(dirname "$DEST")"
  fi
  log "To update it, run the same command again." "Per aggiornarla, rilancia lo stesso comando."
}

main "$@"
