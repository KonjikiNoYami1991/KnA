#!/usr/bin/env bash
# KnA web edition in Docker, guided: asks where your videos are, finds the GPUs, writes the compose.yaml and starts it.
# Bind mounts only (no Docker volumes): settings, presets, logs and models are plain files next to the compose.yaml.
#
#   Install (wizard):   curl -fsSL https://raw.githubusercontent.com/KonjikiNoYami1991/KnA/master/deploy/install-docker.sh | sudo bash
#   Unattended:         sudo KNA_MEDIA=/srv/videos KNA_PASSWORD='secret' bash install-docker.sh --unattended
#   Update:             sudo bash /opt/kna-docker/install-docker.sh --update     (a copy is kept next to the compose.yaml)
#   Remove:             sudo bash /opt/kna-docker/install-docker.sh --uninstall [--purge]
#
# What it does, step by step (the wizard shows each step and a summary before changing anything):
#   1. checks Docker and Docker Compose;
#   2. finds the GPUs: Intel / AMD render nodes (/dev/dri) and NVIDIA (driver on this host); for NVIDIA it installs
#      NVIDIA's Container Toolkit when Docker cannot use the GPU yet (NVIDIA's documented steps, apt or dnf);
#   3. asks for the video folder (and an optional read-only one), the folder for KnA's files, the port, the password,
#      the user the files belong to (the owner of the video folder) and the network mode;
#   4. writes compose.yaml with only what applies (a backup of the old one is kept), pulls the image, starts it and
#      waits until the page answers.
#
# Unattended settings (environment variables, all optional except KNA_MEDIA on a first install):
#   KNA_DIR        /opt/kna-docker   folder of compose.yaml and of KnA's files (config/ inside)
#   KNA_MEDIA      host folder with your videos (read/write, /media in the container)
#   KNA_READONLY   host folder only read (archive, /archive in the container)
#   KNA_PORT       8585              KNA_PASSWORD   administrator's password (3.3+) / password of the page (3.2.x)
#   PUID / PGID    owner of the files KnA writes (default: the owner of KNA_MEDIA)
#   TZ             time zone (default: this host's)
#   KNA_GPU        auto | none | "intel amd nvidia"
#   KNA_NVIDIA_TOOLKIT  auto | no — install NVIDIA's Container Toolkit when an NVIDIA GPU is found and Docker lacks it
#   KNA_NETWORK    bridge | host — host: the desktop apps (3.3+) find the server on the local network by themselves
#   KNA_IMAGE      ghcr.io/konjikinoyami1991/kna:latest
# shellcheck disable=SC1090  # the settings file is read at run time
set -euo pipefail

REPO="${KNA_REPO:-KonjikiNoYami1991/KnA}"
BRANCH="${KNA_BRANCH:-master}"
TITLE="KnA - Konjiki no Autoencoder (Docker)"

# ---------------------------------------------------------------- language, output
case "${KNA_INSTALL_LANG:-${LC_ALL:-${LC_MESSAGES:-${LANG:-}}}}" in it*) IT=1 ;; *) IT=0 ;; esac
t() { if ((IT)); then printf '%s' "$2"; else printf '%s' "$1"; fi; }
log() { printf '\033[1;35m[KnA]\033[0m %s\n' "$*"; }
warn() { printf '\033[1;33m[KnA] %s\033[0m\n' "$*" >&2; }
die() { printf '\033[1;31m[KnA] %s\033[0m\n' "$*" >&2; exit 1; }

usage() {
  cat <<EOF
KnA in Docker
  (no option)      install or reconfigure, with a wizard when run in a terminal
  --unattended     no questions: settings from KNA_* variables (see the top of this script)
  --update         pull the newest image and restart (keeps compose.yaml and settings)
  --uninstall      stop and remove the container (keeps compose.yaml and KnA's files)
  --purge          with --uninstall: also delete the folder of KnA's files (never your videos)
EOF
}

MODE=install UNATTENDED=0 PURGE=0
for a in "$@"; do
  case "$a" in
    --unattended) UNATTENDED=1 ;;
    --update) MODE=update ;;
    --uninstall) MODE=uninstall ;;
    --purge) PURGE=1 ;;
    -h|--help) usage; exit 0 ;;
    *) usage; die "$(t "Unknown option: $a" "Opzione sconosciuta: $a")" ;;
  esac
done
[[ $EUID -eq 0 ]] || die "$(t "Run as root (sudo)." "Esegui come root (sudo).")"

# ---------------------------------------------------------------- settings: previous install, then defaults
# Run from the copy kept next to compose.yaml: that folder is the install.
here=$(cd "$(dirname "${BASH_SOURCE[0]:-.}")" 2>/dev/null && pwd || true)
[[ -z ${KNA_DIR:-} && -n $here && -f $here/compose.yaml && -f $here/install.conf ]] && KNA_DIR=$here
KNA_DIR="${KNA_DIR:-/opt/kna-docker}"
CONF="$KNA_DIR/install.conf"
if [[ -f $CONF ]]; then . "$CONF"; fi
KNA_MEDIA="${KNA_MEDIA:-}"
KNA_READONLY="${KNA_READONLY:-}"
KNA_PORT="${KNA_PORT:-8585}"
KNA_PASSWORD="${KNA_PASSWORD:-}"
KNA_GPU="${KNA_GPU:-auto}"
KNA_NVIDIA_TOOLKIT="${KNA_NVIDIA_TOOLKIT:-auto}"
KNA_NETWORK="${KNA_NETWORK:-bridge}"
KNA_IMAGE="${KNA_IMAGE:-ghcr.io/konjikinoyami1991/kna:latest}"
TZ="${TZ:-$(timedatectl show -p Timezone --value 2>/dev/null || cat /etc/timezone 2>/dev/null || echo UTC)}"
PUID="${PUID:-}" PGID="${PGID:-}"
COMPOSE="$KNA_DIR/compose.yaml"
# The password is not kept in install.conf: a reconfiguration keeps the one in compose.yaml unless a new one is given.
OLD_PASSWORD=""
[[ -f $COMPOSE ]] && OLD_PASSWORD=$(sed -n 's/^ *KNA_PASSWORD: "\([^"]*\)".*/\1/p' "$COMPOSE" | head -1)
KNA_PASSWORD="${KNA_PASSWORD:-$OLD_PASSWORD}"

# ---------------------------------------------------------------- Docker
command -v docker >/dev/null 2>&1 && docker info >/dev/null 2>&1 \
  || die "$(t "Docker is not installed or not running. Install Docker Engine (https://docs.docker.com/engine/install/), then run this script again." \
              "Docker non è installato o non è in esecuzione. Installa Docker Engine (https://docs.docker.com/engine/install/), poi riesegui questo script.")"
if docker compose version >/dev/null 2>&1; then DC=(docker compose)
elif command -v docker-compose >/dev/null 2>&1; then DC=(docker-compose)
else die "$(t "Docker Compose is missing: install the docker-compose-plugin package (https://docs.docker.com/compose/install/linux/)." \
              "Manca Docker Compose: installa il pacchetto docker-compose-plugin (https://docs.docker.com/compose/install/linux/).")"; fi
dc() { "${DC[@]}" -f "$COMPOSE" --project-directory "$KNA_DIR" "$@"; }

# Before any question: is there an image to install? The ready-made one is published from KnA 3.3 on.
if [[ $MODE != uninstall ]] && ! docker image inspect "$KNA_IMAGE" >/dev/null 2>&1 && ! docker manifest inspect "$KNA_IMAGE" >/dev/null 2>&1; then
  die "$(t "The image $KNA_IMAGE cannot be downloaded: KnA's ready-made image comes with KnA 3.3 (if that is already out, check the connection). Nothing was changed. Until then: install-linux.sh, without Docker." \
           "L'immagine $KNA_IMAGE non si scarica: quella già pronta di KnA arriva con KnA 3.3 (se è già uscita, controlla la connessione). Non è cambiato nulla. Fino ad allora: install-linux.sh, senza Docker.")"
fi

# ---------------------------------------------------------------- update / uninstall
if [[ $MODE == update ]]; then
  [[ -f $COMPOSE ]] || die "$(t "No KnA Docker install in $KNA_DIR." "Nessuna installazione Docker di KnA in $KNA_DIR.")"
  log "$(t "Pulling the newest image…" "Scarico l'immagine più recente…")"
  dc pull && dc up -d
  log "$(t "Updated." "Aggiornato.")  →  http://$(hostname -I 2>/dev/null | awk '{print $1}'):$KNA_PORT"
  exit 0
fi
if [[ $MODE == uninstall ]]; then
  [[ -f $COMPOSE ]] && dc down || true
  if ((PURGE)); then
    rm -rf "$KNA_DIR"
    log "$(t "Removed, with KnA's files ($KNA_DIR). Your video folders were not touched." "Rimosso, con i file di KnA ($KNA_DIR). Le cartelle dei video non sono state toccate.")"
  else
    log "$(t "Container removed; compose.yaml and KnA's files kept in $KNA_DIR (--purge deletes them)." \
             "Container rimosso; compose.yaml e i file di KnA restano in $KNA_DIR (--purge li elimina).")"
  fi
  exit 0
fi

# ---------------------------------------------------------------- GPUs of this host
detect_gpus() {
  local d v found=()
  for d in /sys/class/drm/renderD*; do
    [[ -r $d/device/vendor ]] || continue
    v=$(<"$d/device/vendor")
    case "$v" in 0x8086) found+=(intel) ;; 0x1002) found+=(amd) ;; esac
  done
  # NVIDIA counts only with NVIDIA's own driver loaded (nouveau gives no NVENC).
  [[ -r /sys/module/nvidia/version ]] && found+=(nvidia)
  printf '%s\n' "${found[@]}" | sort -u | tr '\n' ' ' | sed 's/ $//'
}
has_gpu() { [[ " $KNA_GPU " == *" $1 "* ]]; }
docker_has_nvidia() { docker info --format '{{json .Runtimes}}' 2>/dev/null | grep -q '"nvidia"'; }
DETECTED=$(detect_gpus)
[[ $KNA_GPU == auto ]] && KNA_GPU=$DETECTED
[[ $KNA_GPU == none ]] && KNA_GPU=""

# ---------------------------------------------------------------- wizard
INTERACTIVE=0
if ((!UNATTENDED)) && (exec </dev/tty) 2>/dev/null; then INTERACTIVE=1; fi
if ((INTERACTIVE)) && ! command -v whiptail >/dev/null; then
  log "$(t "Installing whiptail for the wizard…" "Installazione di whiptail per il wizard…")"
  if command -v apt-get >/dev/null; then apt-get update -qq && apt-get install -y -qq whiptail >/dev/null
  elif command -v dnf >/dev/null; then dnf install -y -q newt >/dev/null
  elif command -v pacman >/dev/null; then pacman -Sy --noconfirm --needed libnewt >/dev/null; fi
  command -v whiptail >/dev/null || die "$(t "whiptail is missing: install it, or run with --unattended and KNA_* variables." \
                                            "Manca whiptail: installalo, oppure usa --unattended con le variabili KNA_*.")"
fi
wt() { whiptail --title "$TITLE" "$@" 3>&1 1>&2 2>&3 </dev/tty; }
cancelled() { die "$(t "Installation cancelled: nothing was changed." "Installazione annullata: non è stato cambiato nulla.")"; }
abs_ok() { [[ $1 == /?* && $1 != *[\"\'\$\`\\]* ]]; }

if ((INTERACTIVE)) && [[ -z ${KNA_INSTALL_LANG:-} ]]; then
  lang=$(wt --notags --default-item "$( ((IT)) && echo it || echo en)" --ok-button "OK" --cancel-button "Cancel / Annulla" \
    --menu "Language / Lingua" 10 50 2 it "Italiano" en "English") || { echo "Cancelled / Annullato" >&2; exit 1; }
  [[ $lang == it ]] && IT=1 || IT=0
fi

gpu_text() {
  local out=""
  has_gpu intel && out+="Intel (VA-API, Quick Sync) "
  has_gpu amd && out+="AMD (VA-API) "
  has_gpu nvidia && out+="NVIDIA (NVENC) "
  echo "${out:-$(t "none: encoding on the CPU" "nessuna: codifica su CPU")}"
}

if ((INTERACTIVE)); then
  wt --msgbox "$(t "This wizard installs the KnA web edition in Docker, in 4 steps:

 1. the folder with your videos (and an optional read-only one)
 2. where KnA keeps its own files, the port and the password
 3. the GPUs: found by themselves, you can change the choice
 4. a summary: nothing is changed before you confirm

Only bind mounts, no Docker volumes: everything is a real folder you can see and back up. The compose.yaml is written for you." \
"Questa procedura installa l'edizione web di KnA in Docker, in 4 passi:

 1. la cartella dei tuoi video (e una facoltativa in sola lettura)
 2. dove KnA tiene i suoi file, la porta e la password
 3. le GPU: trovate da sole, puoi cambiare la scelta
 4. un riepilogo: nulla viene cambiato prima della tua conferma

Solo bind mount, nessun volume Docker: tutto è una cartella vera che puoi vedere e salvare. Il compose.yaml viene scritto per te.")" 18 78

  # 1. videos
  while :; do
    v=$(wt --inputbox "$(t "1/4 — Folder with your videos on THIS machine (KnA reads and writes there; /media in the container):" \
                          "1/4 — Cartella dei tuoi video su QUESTA macchina (KnA legge e scrive lì; /media nel container):")" 10 78 "${KNA_MEDIA:-/srv/videos}") || cancelled
    abs_ok "$v" || { wt --msgbox "$(t "An absolute path (starting with /), without quotes, \$, \` or \\." "Un percorso assoluto (che inizia con /), senza virgolette, \$, \` o \\.")" 8 70; continue; }
    if [[ ! -d $v ]]; then
      wt --yesno "$(t "$v does not exist. Create it?" "$v non esiste. Crearla?")" 8 70 || continue
    fi
    KNA_MEDIA=${v%/}; break
  done
  v=$(wt --inputbox "$(t "1/4 — Optional: a folder KnA only reads (an archive; /archive in the container). Empty = none:" \
                        "1/4 — Facoltativa: una cartella che KnA legge soltanto (un archivio; /archive nel container). Vuoto = nessuna:")" 10 78 "$KNA_READONLY") || cancelled
  if [[ -n $v ]] && abs_ok "$v" && [[ -d $v ]]; then KNA_READONLY=${v%/}; else KNA_READONLY=""; [[ -n $v ]] && wt --msgbox "$(t "Not an existing folder: left out." "Non è una cartella esistente: esclusa.")" 8 60; fi

  # 2. KnA's files, port, password
  while :; do
    v=$(wt --inputbox "$(t "2/4 — Folder for compose.yaml and KnA's own files (settings, presets, logs, models):" \
                          "2/4 — Cartella per compose.yaml e i file di KnA (impostazioni, preset, log, modelli):")" 10 78 "$KNA_DIR") || cancelled
    abs_ok "$v" && { KNA_DIR=${v%/}; break; }
  done
  while :; do
    v=$(wt --inputbox "$(t "2/4 — Port of the web page:" "2/4 — Porta della pagina web:")" 9 60 "$KNA_PORT") || cancelled
    [[ $v =~ ^[0-9]+$ ]] && ((v > 0 && v < 65536)) && { KNA_PORT=$v; break; }
  done
  if [[ -n $OLD_PASSWORD ]] && wt --yesno "$(t "2/4 — Keep the password already set in compose.yaml?" "2/4 — Tenere la password già impostata in compose.yaml?")" 8 70; then
    KNA_PASSWORD=$OLD_PASSWORD
  elif wt --yesno "$(t "2/4 — Choose a password now?

From KnA 3.3 it is the password of the administrator account 'admin' (without it, the first person who opens the page creates the administrator). Up to 3.2.x it protects the page (any user name): without it anyone on your network can use KnA." \
"2/4 — Scegliere una password adesso?

Da KnA 3.3 è la password dell'account amministratore 'admin' (senza, il primo che apre la pagina crea l'amministratore). Fino alla 3.2.x protegge la pagina (qualsiasi nome utente): senza, chiunque nella tua rete può usare KnA.")" 15 78; then
    while :; do
      p1=$(wt --passwordbox "$(t "Password (no quotes):" "Password (senza virgolette):")" 9 60) || break
      p2=$(wt --passwordbox "$(t "Repeat the password:" "Ripeti la password:")" 9 60) || break
      [[ -n $p1 && $p1 == "$p2" && $p1 != *[\"\']* ]] && { KNA_PASSWORD=$p1; break; }
      wt --msgbox "$(t "The passwords differ, are empty or contain quotes." "Le password sono diverse, vuote o contengono virgolette.")" 8 60
    done
  else
    KNA_PASSWORD=""
  fi

  # 3. GPUs and network
  on() { has_gpu "$1" && echo ON || echo OFF; }
  items=()
  [[ " $DETECTED " == *" intel "* ]] && items+=(intel "Intel: VA-API, Quick Sync" "$(on intel)")
  [[ " $DETECTED " == *" amd "* ]] && items+=(amd "AMD: VA-API" "$(on amd)")
  [[ " $DETECTED " == *" nvidia "* ]] && items+=(nvidia "NVIDIA: NVENC ($(t "driver" "driver") $(cat /sys/module/nvidia/version))" "$(on nvidia)")
  if ((${#items[@]})); then
    sel=$(wt --checklist "$(t "3/4 — GPUs found on this machine (space to toggle). The selected ones are given to the container:" \
                             "3/4 — GPU trovate su questa macchina (spazio per selezionare). Quelle scelte vengono date al container:")" 14 78 4 "${items[@]}") || cancelled
    KNA_GPU=$(echo "$sel" | tr -d '"')
  else
    wt --msgbox "$(t "3/4 — No GPU was found (no /dev/dri render node, no NVIDIA driver loaded): KnA will encode on the CPU. If this machine has a GPU, install its driver and run this script again." \
                     "3/4 — Nessuna GPU trovata (nessun render node /dev/dri, nessun driver NVIDIA caricato): KnA codificherà su CPU. Se questa macchina ha una GPU, installane il driver e riesegui questo script.")" 11 78
    KNA_GPU=""
  fi
  if has_gpu nvidia && ! docker_has_nvidia; then
    if wt --yesno "$(t "3/4 — Docker cannot use the NVIDIA GPU yet: it needs NVIDIA's Container Toolkit. Install it now (NVIDIA's repository, then Docker is restarted)?" \
                       "3/4 — Docker non può ancora usare la GPU NVIDIA: serve il Container Toolkit di NVIDIA. Installarlo adesso (repository di NVIDIA, poi Docker viene riavviato)?")" 11 78; then
      KNA_NVIDIA_TOOLKIT=auto
    else
      KNA_NVIDIA_TOOLKIT=no
    fi
  fi
  if wt --defaultno --yesno "$(t "3/4 — Use the host's network (network_mode: host)?

Yes: the desktop apps (KnA 3.3+) find this server on the local network by themselves; the port is the one chosen above.
No (default, Docker's usual network): the server is reached the same way, but in the desktop app you type its address." \
"3/4 — Usare la rete dell'host (network_mode: host)?

Sì: le app desktop (KnA 3.3+) trovano questo server nella rete locale da sole; la porta è quella scelta sopra.
No (predefinito, la rete abituale di Docker): il server si raggiunge allo stesso modo, ma nell'app desktop ne scrivi l'indirizzo.")" 15 78; then
    KNA_NETWORK=host
  else
    KNA_NETWORK=bridge
  fi
fi

# ---------------------------------------------------------------- checks and the user that owns the files
[[ -n $KNA_MEDIA ]] || die "$(t "KNA_MEDIA (the folder with your videos) is required." "KNA_MEDIA (la cartella dei tuoi video) è obbligatoria.")"
abs_ok "$KNA_MEDIA" || die "KNA_MEDIA: $(t "absolute path without quotes" "percorso assoluto senza virgolette")"
[[ -z $KNA_READONLY ]] || { abs_ok "$KNA_READONLY" && [[ -d $KNA_READONLY ]]; } || die "KNA_READONLY: $(t "not an existing folder" "non è una cartella esistente")"
abs_ok "$KNA_DIR" || die "KNA_DIR: $(t "absolute path without quotes" "percorso assoluto senza virgolette")"
[[ $KNA_PASSWORD != *[\"\']* ]] || die "KNA_PASSWORD: $(t "no quotes" "niente virgolette")"
[[ $KNA_NETWORK == host || $KNA_NETWORK == bridge ]] || die "KNA_NETWORK: bridge | host"
mkdir -p "$KNA_MEDIA"
[[ -n $PUID ]] || PUID=$(stat -c %u "$KNA_MEDIA")
[[ -n $PGID ]] || PGID=$(stat -c %g "$KNA_MEDIA")
COMPOSE="$KNA_DIR/compose.yaml"; CONF="$KNA_DIR/install.conf"

# ---------------------------------------------------------------- 4. summary
summary="$(t "Videos (read/write)" "Video (lettura/scrittura)"): $KNA_MEDIA → /media
$(t "Read-only folder" "Cartella in sola lettura"): ${KNA_READONLY:-$(t "none" "nessuna")}
$(t "KnA's files" "File di KnA"): $KNA_DIR (compose.yaml, config/)
$(t "Files written as" "File scritti come") PUID $PUID / PGID $PGID ($(t "owner of the video folder" "proprietario della cartella video"))
$(t "Port" "Porta"): $KNA_PORT  ·  $(t "network" "rete"): $KNA_NETWORK  ·  TZ: $TZ
$(t "Password" "Password"): $([[ -n $KNA_PASSWORD ]] && t "set" "impostata" || t "none" "nessuna")
GPU: $(gpu_text)$(has_gpu nvidia && ! docker_has_nvidia && [[ $KNA_NVIDIA_TOOLKIT != no ]] && t "
NVIDIA Container Toolkit: to be installed" "
NVIDIA Container Toolkit: da installare")
$(t "Image" "Immagine"): $KNA_IMAGE"
if ((INTERACTIVE)); then
  wt --yesno "$(t "4/4 — Summary. Install with these settings?" "4/4 — Riepilogo. Installare con queste impostazioni?")

$summary" 20 78 || cancelled
else
  log "$(t "Settings:" "Impostazioni:")"; printf '%s\n' "$summary" | sed 's/^/      /'
fi

# ---------------------------------------------------------------- NVIDIA Container Toolkit (NVIDIA's documented steps)
if has_gpu nvidia && ! docker_has_nvidia; then
  if [[ $KNA_NVIDIA_TOOLKIT == no ]]; then
    warn "$(t "NVIDIA left out: Docker cannot use it without NVIDIA's Container Toolkit." "NVIDIA esclusa: Docker non può usarla senza il Container Toolkit di NVIDIA.")"
    KNA_GPU=${KNA_GPU//nvidia/}
  else
    log "$(t "Installing NVIDIA's Container Toolkit…" "Installazione del Container Toolkit di NVIDIA…")"
    if command -v apt-get >/dev/null; then
      apt-get update -qq && apt-get install -y -qq --no-install-recommends ca-certificates curl gnupg2 >/dev/null
      curl -fsSL https://nvidia.github.io/libnvidia-container/gpgkey | gpg --dearmor --yes -o /usr/share/keyrings/nvidia-container-toolkit-keyring.gpg
      curl -fsSL https://nvidia.github.io/libnvidia-container/stable/deb/nvidia-container-toolkit.list \
        | sed 's#deb https://#deb [signed-by=/usr/share/keyrings/nvidia-container-toolkit-keyring.gpg] https://#g' \
        > /etc/apt/sources.list.d/nvidia-container-toolkit.list
      apt-get update -qq && apt-get install -y -qq nvidia-container-toolkit >/dev/null
    elif command -v dnf >/dev/null; then
      curl -fsSL https://nvidia.github.io/libnvidia-container/stable/rpm/nvidia-container-toolkit.repo > /etc/yum.repos.d/nvidia-container-toolkit.repo
      dnf install -y -q nvidia-container-toolkit >/dev/null
    else
      warn "$(t "Install NVIDIA's Container Toolkit for this distribution by hand: https://docs.nvidia.com/datacenter/cloud-native/container-toolkit/latest/install-guide.html" \
                "Installa a mano il Container Toolkit di NVIDIA per questa distribuzione: https://docs.nvidia.com/datacenter/cloud-native/container-toolkit/latest/install-guide.html")"
    fi
    if command -v nvidia-ctk >/dev/null; then
      nvidia-ctk runtime configure --runtime=docker >/dev/null
      systemctl restart docker 2>/dev/null || service docker restart 2>/dev/null || true
      for _ in $(seq 1 30); do docker info >/dev/null 2>&1 && break; sleep 1; done
    fi
    if docker_has_nvidia; then log "  ✓ NVIDIA Container Toolkit"; else
      warn "$(t "Docker still cannot use the NVIDIA GPU: it is left out (run this script again once the toolkit works)." \
                "Docker non riesce ancora a usare la GPU NVIDIA: viene esclusa (riesegui lo script quando il toolkit funziona).")"
      KNA_GPU=${KNA_GPU//nvidia/}
    fi
  fi
fi

# ---------------------------------------------------------------- compose.yaml, written from the answers
mkdir -p "$KNA_DIR/config"
chown "$PUID:$PGID" "$KNA_DIR/config"
[[ -f $COMPOSE ]] && cp "$COMPOSE" "$COMPOSE.bak-$(date +%Y%m%d-%H%M%S)"
{
  echo "# KnA web edition — written by install-docker.sh ($(date +%Y-%m-%d)). Run it again to change the settings;"
  echo "# a hand edit stays until then (the old file is kept as compose.yaml.bak-…). Bind mounts only, no Docker volumes."
  echo "name: kna"
  echo "services:"
  echo "  kna:"
  echo "    image: $KNA_IMAGE"
  echo "    container_name: kna"
  echo "    restart: unless-stopped"
  if [[ $KNA_NETWORK == host ]]; then
    echo "    network_mode: host                 # the desktop apps (3.3+) find the server on the local network"
  else
    echo "    ports:"
    echo "      - \"$KNA_PORT:$KNA_PORT\""
  fi
  echo "    environment:"
  echo "      TZ: \"$TZ\""
  echo "      PUID: \"$PUID\"                    # owner of the files KnA writes (the video folder's owner)"
  echo "      PGID: \"$PGID\""
  echo "      KNA_URLS: \"http://0.0.0.0:$KNA_PORT\""
  echo "      KNA_MEDIA_ROOTS: \"/media\""
  echo "      KNA_UPLOAD_DIR: \"/media/uploads\""
  [[ -n $KNA_READONLY ]] && echo "      KNA_READONLY_ROOTS: \"/archive\""
  [[ -n $KNA_PASSWORD ]] && echo "      KNA_PASSWORD: \"$KNA_PASSWORD\"   # 3.3+: the administrator's, at the first start; 3.2.x: the page's"
  has_gpu nvidia && echo "      NVIDIA_DRIVER_CAPABILITIES: \"all\""
  echo "    volumes:"
  echo "      - type: bind                     # KnA's settings, presets, queue, logs, models"
  echo "        source: $KNA_DIR/config"
  echo "        target: /config"
  echo "      - type: bind                     # your videos"
  echo "        source: $KNA_MEDIA"
  echo "        target: /media"
  if [[ -n $KNA_READONLY ]]; then
    echo "      - type: bind"
    echo "        source: $KNA_READONLY"
    echo "        target: /archive"
    echo "        read_only: true"
  fi
  if has_gpu intel || has_gpu amd; then
    echo "    devices:                           # Intel / AMD: VA-API, Quick Sync, Vulkan"
    echo "      - /dev/dri:/dev/dri"
  fi
  if has_gpu nvidia; then
    echo "    deploy:                            # NVIDIA: NVENC and CUDA (NVIDIA Container Toolkit)"
    echo "      resources:"
    echo "        reservations:"
    echo "          devices:"
    echo "            - driver: nvidia"
    echo "              count: all"
    echo "              capabilities: [gpu, video, compute, utility, graphics]"
  fi
  if [[ $KNA_NETWORK != host ]]; then
    echo "    extra_hosts:                       # LLMs on this host: http://host.docker.internal:<port>/v1"
    echo "      - \"host.docker.internal:host-gateway\""
  fi
} > "$COMPOSE"
chmod 600 "$COMPOSE"   # it may hold the password

# Settings for the next run (reconfigure / update) and a copy of this script next to them.
{
  for v in KNA_DIR KNA_MEDIA KNA_READONLY KNA_PORT KNA_GPU KNA_NETWORK KNA_IMAGE PUID PGID TZ; do printf '%s=%q\n' "$v" "${!v}"; done
} > "$CONF"
if [[ -f ${BASH_SOURCE[0]:-} && ${BASH_SOURCE[0]} != "$KNA_DIR/install-docker.sh" ]]; then cp "${BASH_SOURCE[0]}" "$KNA_DIR/install-docker.sh"
else curl -fsSL "https://raw.githubusercontent.com/$REPO/$BRANCH/deploy/install-docker.sh" -o "$KNA_DIR/install-docker.sh" 2>/dev/null || true; fi
chmod 755 "$KNA_DIR/install-docker.sh" 2>/dev/null || true

# ---------------------------------------------------------------- start
dc config -q || die "$(t "The written compose.yaml is not valid: $COMPOSE" "Il compose.yaml scritto non è valido: $COMPOSE")"
log "$(t "Downloading the image (the first time it takes a while)…" "Download dell'immagine (la prima volta ci vuole un po')…")"
dc pull
dc up -d
log "$(t "Waiting for KnA to start…" "Attendo l'avvio di KnA…")"
up=0
for _ in $(seq 1 120); do
  curl -fsS -o /dev/null "http://127.0.0.1:$KNA_PORT/api/auth/status" 2>/dev/null && { up=1; break; }
  sleep 1
done

# ---------------------------------------------------------------- summary
ip=$(hostname -I 2>/dev/null | awk '{print $1}')
echo
if ((up)); then log "$(t "Done!" "Fatto!")  →  http://${ip:-<ip>}:$KNA_PORT"
else warn "$(t "KnA did not answer yet on port $KNA_PORT. Look at: docker logs kna" "KnA non risponde ancora sulla porta $KNA_PORT. Guarda: docker logs kna")"; fi
log "$(t "Files" "File"): $KNA_DIR  ·  $(t "logs" "log"): docker logs -f kna"
log "$(t "Update" "Aggiornamento"): sudo bash $KNA_DIR/install-docker.sh --update  ·  $(t "settings" "impostazioni"): sudo bash $KNA_DIR/install-docker.sh"
log "GPU: $(gpu_text)$( ((up)) && t " — KnA tests every encoder at the first start (Hardware card)." " — KnA prova ogni encoder al primo avvio (scheda Hardware).")"
# The image :latest is the newest release: user accounts from 3.3, the page's password before.
tag=$(curl -fsSLI -o /dev/null -w '%{url_effective}' "https://github.com/$REPO/releases/latest" 2>/dev/null | sed 's#.*/##')
v=${tag#v}
if [[ -n $v && $(printf '%s\n%s\n' 3.3 "${v%%-*}" | sort -V | head -1) == 3.3 ]]; then
  if [[ -n $KNA_PASSWORD ]]; then log "$(t "Sign in as admin with the password you chose." "Accedi come admin con la password scelta.")"
  else log "$(t "The first person who opens the page creates the administrator account." "Il primo che apre la pagina crea l'account amministratore.")"; fi
  log "$(t "Lost password" "Password persa"): docker exec -it kna dotnet /app/kna-server.dll --reset-password admin"
elif [[ -z $KNA_PASSWORD ]]; then
  warn "$(t "This release has no accounts and no password was set: anyone on your network can use the page. Run this script again and choose a password." \
            "Questa release non ha account e non è stata impostata una password: chiunque nella tua rete può usare la pagina. Riesegui lo script e scegli una password.")"
fi
