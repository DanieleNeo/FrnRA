#!/usr/bin/env bash
set -euo pipefail

# =============================================================================
# FRNRA CLIENT UPDATER (Armbian)
# Commands:
#   (default)  : update-if-needed (or init if first install)
#   --init     : force init + download/install
#   --insecure : skip TLS certificate verification for the private update feed
#   --status   : show status (no update)
#   --stop     : disable cron line + kill process
#   --start    : enable cron line
# =============================================================================

# =========================
# CONFIG
# =========================
SERVER_BASE_URL="${SERVER_BASE_URL:-}"
PACKAGE_LATEST_NAME="FrnRA.Client-latest.tar.gz"

INSTALL_DIR="/opt/frnra-client"
START_SCRIPT="start.sh"

CRON_USER="root"
CRON_SCHEDULE="*/1 * * * *"
CRON_MARKER="#FRNRA_CLIENT_AUTOSTART"

PROCESS_MATCH='^([^[:space:]]*/)?dotnet[[:space:]]+([^[:space:]]*/)?FrnRA\.Client\.dll([[:space:]]|$)|^([^[:space:]]*/)?FrnRA\.Client([[:space:]]|$)'

WORK_DIR="/var/lib/frnra-updater"
STATE_DIR="/var/lib/frnra-updater/state"

# Runtime richiesto dal pacchetto client
DOTNET_CHANNEL="10.0"
DOTNET_RUNTIME="dotnet"
DOTNET_INSTALL_DIR="/opt/dotnet"

# Impostare CURL_INSECURE=true solo per compatibilita con un server senza certificato attendibile.
CURL_INSECURE="${CURL_INSECURE:-false}"

# Init defaults
DEFAULT_MQTT_HOST=""
DEFAULT_MQTT_PORT="8883"
DEFAULT_MQTT_TLS="true"
DEFAULT_MQTT_CLEAN="true"
DEFAULT_MQTT_KEEPALIVE="30"
DEFAULT_CLIENT_ID=""

# Password input behaviour (true = visibile/incollabile)
PASSWORD_VISIBLE=false
# =========================
# END CONFIG
# =========================

ARCHIVE_URL="${SERVER_BASE_URL%/}/${PACKAGE_LATEST_NAME}"
SHA1_URL="${ARCHIVE_URL}.sha1"

LOCAL_SHA1_FILE="${STATE_DIR}/latest.sha1"
STAGING_DIR="${WORK_DIR}/staging"
DOWNLOAD_DIR="${WORK_DIR}/downloads"
TMP_DIR="${WORK_DIR}/tmp"

# -------------------------
# UI helpers
# -------------------------
if [[ -t 1 ]]; then
  C0=$'\033[0m'; C1=$'\033[1m'
  CG=$'\033[32m'; CY=$'\033[33m'; CB=$'\033[36m'; CR=$'\033[31m'; CM=$'\033[35m'
else
  C0=""; C1=""; CG=""; CY=""; CB=""; CR=""; CM=""
fi

ts() { date -Is; }
log()  { echo "${CB}[$(ts)]${C0} $*"; }
warn() { echo "${CY}[$(ts)] WARN${C0} $*"; }
err()  { echo "${CR}[$(ts)] ERROR${C0} $*" >&2; }
die()  { err "$*"; exit 1; }

header() {
  echo "${C1}${CM}"
  echo "══════════════════════════════════════════════════════════════════════"
  echo "  FrnRA Client Updater  |  Host: $(hostname)  |  $(date)"
  echo "══════════════════════════════════════════════════════════════════════"
  echo "${C0}"
  echo "${C1}Server:${C0}       ${SERVER_BASE_URL}"
  echo "${C1}Install dir:${C0}  ${INSTALL_DIR}"
  echo "${C1}Cron user:${C0}    ${CRON_USER}"
  echo
}

need_root() {
  if [[ "${EUID:-$(id -u)}" -ne 0 ]]; then
    die "Esegui come root (sudo)."
  fi
}

have_cmd() { command -v "$1" >/dev/null 2>&1; }

ensure_dirs() {
  mkdir -p "$WORK_DIR" "$STATE_DIR" "$DOWNLOAD_DIR" "$TMP_DIR"
  chmod 0755 "$WORK_DIR" "$STATE_DIR"
}

# -------------------------
# APT helpers (robust, 1x update)
# -------------------------
APT_UPDATED="false"

apt_update_safe_once() {
  if [[ "${APT_UPDATED}" == "true" ]]; then
    return 0
  fi

  log "APT: update"
  apt-get update -y || return 1
  APT_UPDATED="true"
}

apt_pkg_available() {
  # vero se il pacchetto esiste nei repo (non necessariamente installato)
  local p="$1"
  apt-cache show "$p" >/dev/null 2>&1
}

install_one_of() {
  # installa il primo pacchetto disponibile tra quelli passati
  local p
  for p in "$@"; do
    if apt_pkg_available "$p"; then
      apt_install_safe "$p" || return 1
      return 0
    fi
  done
  warn "Nessuno dei pacchetti disponibili: $* (skip)"
  return 1
}

ensure_dotnet_deps() {
  log "Installo prerequisiti necessari"

  # Base + runtime essentials
  apt_install_safe \
    libc6 \
    libgcc-s1 \
    libgssapi-krb5-2 \
    libstdc++6 \
    zlib1g \
    rsync \
    ffmpeg

  # SSL: sui tuoi repo è libssl3t64, ma teniamo fallback
  install_one_of libssl3t64 libssl3 || die "Nessun pacchetto OpenSSL 3 disponibile."

  # ICU: approccio robusto (tu hai libicu-dev già ok)
  install_one_of libicu78 libicu77 libicu76 libicu75 libicu74 libicu73 libicu72 libicu71 libicu70 libicu-dev \
    || die "Nessun pacchetto ICU compatibile disponibile."

  # GPIO: sul tuo sistema il pacchetto corretto è libgpiod3
  install_one_of libgpiod3 libgpiod2 libgpiod-dev gpiod || warn "Prerequisito GPIO non disponibile."
}

apt_install_safe() {
  # installa pacchetti; se fallisce, fallisce davvero (la dipendenza serve)
  local pkgs=("$@")
  apt_update_safe_once || die "Aggiornamento APT fallito. Controlla i repository Armbian."
  log "APT: install ${pkgs[*]}"
  DEBIAN_FRONTEND=noninteractive apt-get install -y "${pkgs[@]}"
}

# Lazy ensures (solo se servono)
ensure_rsync() {
  if ! have_cmd rsync; then
    apt_install_safe rsync
  fi
}

ensure_cron_pkg() {
  if ! have_cmd crontab; then
    apt_install_safe cron
    systemctl enable --now cron || true
  fi
}

ensure_python3() {
  if ! have_cmd python3; then
    apt_install_safe python3
  fi
}

# -------------------------
# HTTP helpers
# -------------------------
http_get() {
  local url="$1" out="$2" insecure="${3:-$CURL_INSECURE}"
  if have_cmd curl; then
    local args=(-fsSL --proto '=https' --proto-redir '=https' --retry 3 --connect-timeout 10)
    [[ "$insecure" == "true" ]] && args+=(-k)
    curl "${args[@]}" "$url" -o "$out"
  elif have_cmd wget; then
    local args=(--https-only -qO "$out")
    [[ "$insecure" == "true" ]] && args+=(--no-check-certificate)
    wget "${args[@]}" "$url"
  else
    die "Serve curl o wget."
  fi
}

sha1_file() {
  if have_cmd sha1sum; then
    sha1sum "$1" | awk '{print $1}'
  elif have_cmd openssl; then
    openssl sha1 "$1" | awk '{print $2}'
  else
    die "Serve sha1sum o openssl."
  fi
}

# -------------------------
# Rilevamento e installazione del runtime
# -------------------------
dotnet_runtime_path() {
  local host runtimes major="${DOTNET_CHANNEL%%.*}"
  for host in "$(command -v dotnet || true)" "${DOTNET_INSTALL_DIR}/dotnet"; do
    [[ -n "$host" && -x "$host" ]] || continue
    runtimes="$("$host" --list-runtimes 2>/dev/null)" || continue
    if grep -qE "^Microsoft\.NETCore\.App ${major}\.0\." <<< "$runtimes"; then
      printf '%s\n' "$host"
      return 0
    fi
  done
  return 1
}

ensure_dotnet_runtime() {
  local host arch="$1"
  if host="$(dotnet_runtime_path)"; then
    log "Runtime .NET ${DOTNET_CHANNEL} già disponibile ($host)."
    return 0
  fi

  ensure_dotnet_deps

  log "Installazione runtime .NET ${DOTNET_CHANNEL} in ${DOTNET_INSTALL_DIR}"
  mkdir -p "${DOTNET_INSTALL_DIR}"
  chmod 0755 "${DOTNET_INSTALL_DIR}"

  local installer="${TMP_DIR}/dotnet-install.sh"
  http_get "https://dot.net/v1/dotnet-install.sh" "$installer" false

  TMPDIR="$TMP_DIR" bash "$installer" \
    --channel "$DOTNET_CHANNEL" \
    --runtime "$DOTNET_RUNTIME" \
    --architecture "$arch" \
    --install-dir "$DOTNET_INSTALL_DIR" \
    --no-path

  dotnet_runtime_path >/dev/null || die "Runtime .NET ${DOTNET_CHANNEL} non trovato dopo l'installazione."
  log "Runtime .NET ${DOTNET_CHANNEL} installato correttamente."
}

# -------------------------
# cron management
# -------------------------
cron_enabled_line() { echo "${CRON_SCHEDULE} ${INSTALL_DIR%/}/${START_SCRIPT} ${CRON_MARKER}"; }
cron_disabled_line() { echo "# ${CRON_SCHEDULE} ${INSTALL_DIR%/}/${START_SCRIPT} ${CRON_MARKER} DISABLED"; }

ensure_cron_enabled() {
  local user="$1"
  local enabled disabled tmpfile
  enabled="$(cron_enabled_line)"
  disabled="$(cron_disabled_line)"
  tmpfile="$(mktemp -p "$TMP_DIR" crontab.XXXXXX)"

  crontab -u "$user" -l 2>/dev/null >"$tmpfile" || true

  if grep -Fqx "$disabled" "$tmpfile"; then
    sed -i "s|^# ${CRON_SCHEDULE} ${INSTALL_DIR%/}/${START_SCRIPT} ${CRON_MARKER} DISABLED$|${enabled}|" "$tmpfile"
  fi

  if ! grep -Fqx "$enabled" "$tmpfile" && ! grep -Fqx "$disabled" "$tmpfile"; then
    echo "$enabled" >>"$tmpfile"
  fi

  crontab -u "$user" "$tmpfile"
  rm -f "$tmpfile"
  log "Crontab per '${user}' ok (enabled)."
}

disable_cron_line() {
  local user="$1"
  local tmpfile
  tmpfile="$(mktemp -p "$TMP_DIR" crontab.XXXXXX)"

  crontab -u "$user" -l 2>/dev/null >"$tmpfile" || true

  if grep -F "$CRON_MARKER" "$tmpfile" | grep -v '^#' >/dev/null; then
    sed -i "/${CRON_MARKER}/ s/^/# /" "$tmpfile"
    crontab -u "$user" "$tmpfile"
    log "Crontab per '${user}' disabilitata (linee commentate)."
  else
    log "Crontab: nessuna riga attiva da disabilitare."
  fi

  rm -f "$tmpfile"
}


cron_state() {
  local user="$1"
  local enabled disabled
  enabled="$(cron_enabled_line)"
  disabled="$(cron_disabled_line)"
  local cur
  cur="$(crontab -u "$user" -l 2>/dev/null || true)"
  if echo "$cur" | grep -Fqx "$enabled"; then
    echo "ENABLED"
  elif echo "$cur" | grep -Fqx "$disabled"; then
    echo "DISABLED"
  else
    echo "MISSING"
  fi
}

# -------------------------
# process control
# -------------------------
kill_client_processes() {
  [[ -n "${PROCESS_MATCH}" ]] || { warn "PROCESS_MATCH vuoto: salto kill."; return 0; }
  log "Kill processi matching: ${PROCESS_MATCH}"
  pkill -f -TERM "$PROCESS_MATCH" 2>/dev/null || true
  sleep 1
  pkill -f -KILL "$PROCESS_MATCH" 2>/dev/null || true
}

process_state() {
  if pgrep -f "$PROCESS_MATCH" >/dev/null 2>&1; then
    echo "RUNNING"
  else
    echo "STOPPED"
  fi
}

# -------------------------
# rsync install (deterministico)
# -------------------------
sync_install_dir() {
  local staged="$1" target="$2"
  ensure_rsync
  mkdir -p "$target"

  local backup="${target}.bak.$(date +%Y%m%d_%H%M%S)"
  mkdir -p "$backup"
  rsync -a --delete "$target"/ "$backup"/ >/dev/null 2>&1 || true
  log "Backup creato: $backup"

  rsync -a --delete "$staged"/ "$target"/
}

# -------------------------
# Python JSON helpers (robust + atomic + no trailing junk)
# -------------------------
PY_MERGE='
import json, sys, re, os, tempfile
preserve = sys.argv[1].split(",") if len(sys.argv)>1 and sys.argv[1] else []
old_path = sys.argv[2]; new_path = sys.argv[3]
def load(path):
    with open(path, "r", encoding="utf-8-sig") as f: raw=f.read()
    raw = raw.lstrip("\ufeff")
    raw = re.sub(r"/\*.*?\*/", "", raw, flags=re.S)
    raw = re.sub(r"//.*?$", "", raw, flags=re.M)
    i = raw.rfind("}")
    if i != -1: raw = raw[:i+1]
    raw = raw.strip()
    return json.loads(raw) if raw else {}
old = load(old_path) if old_path else {}
new = load(new_path)
for k in preserve:
    if k in old: new[k] = old[k]
d = os.path.dirname(new_path) or "."
fd, tmp = tempfile.mkstemp(prefix="appsettings.", suffix=".tmp", dir=d); os.close(fd)
with open(tmp, "w", encoding="utf-8") as f:
    json.dump(new, f, indent=2, ensure_ascii=False)
    f.write("\n")
os.replace(tmp, new_path)
'

PY_APPLY_INIT='
import json, sys, re, os, tempfile
cfg_path=sys.argv[1]
mqtt_host=sys.argv[2]; mqtt_port=int(sys.argv[3])
use_tls=sys.argv[4].lower() in ("1","true","yes","y")
user=sys.argv[5]; pwd=sys.argv[6]
client=sys.argv[7]
clean=sys.argv[8].lower() in ("1","true","yes","y")
keepalive=int(sys.argv[9])
def load(path):
    with open(path, "r", encoding="utf-8-sig") as f: raw=f.read()
    raw = raw.lstrip("\ufeff")
    raw = re.sub(r"/\*.*?\*/", "", raw, flags=re.S)
    raw = re.sub(r"//.*?$", "", raw, flags=re.M)
    i = raw.rfind("}")
    if i != -1: raw = raw[:i+1]
    raw = raw.strip()
    return json.loads(raw) if raw else {}
data=load(cfg_path)
data.setdefault("Mqtt", {})
data["Mqtt"]["Host"]=mqtt_host
data["Mqtt"]["Port"]=mqtt_port
data["Mqtt"]["UseTls"]=use_tls
data["Mqtt"]["Username"]=user
data["Mqtt"]["Password"]=pwd
data["Mqtt"]["CleanSession"]=clean
data["Mqtt"]["KeepAliveSeconds"]=keepalive
data["Client"]=client
d = os.path.dirname(cfg_path) or "."
fd, tmp = tempfile.mkstemp(prefix="appsettings.", suffix=".tmp", dir=d); os.close(fd)
with open(tmp, "w", encoding="utf-8") as f:
    json.dump(data, f, indent=2, ensure_ascii=False)
    f.write("\n")
os.replace(tmp, cfg_path)
'

PY_READ_EXISTING='
import json, re, sys
p=sys.argv[1]
raw=open(p,"r",encoding="utf-8-sig").read()
raw=raw.lstrip("\ufeff")
raw=re.sub(r"/\*.*?\*/","",raw,flags=re.S)
raw=re.sub(r"//.*?$","",raw,flags=re.M)
i=raw.rfind("}")
if i!=-1: raw=raw[:i+1]
raw=raw.strip()
j=json.loads(raw) if raw else {}
m=j.get("Mqtt",{})
def s(x): return "" if x is None else str(x)
print(s(m.get("Host","")), s(m.get("Port","")), s(m.get("UseTls","")),
      s(m.get("Username","")), s(m.get("Password","")),
      s(j.get("Client","")), s(m.get("CleanSession","")), s(m.get("KeepAliveSeconds","")))
'

sanitize_json_file() {
  local path="$1"
  [[ -f "$path" ]] || return 0
  have_cmd python3 || return 0
  python3 - "$path" <<'PY'
import json, re, os, tempfile, sys
p=sys.argv[1]
raw=open(p,"r",encoding="utf-8-sig").read()
raw=raw.lstrip("\ufeff")
raw=re.sub(r"/\*.*?\*/","",raw,flags=re.S)
raw=re.sub(r"//.*?$","",raw,flags=re.M)
i=raw.rfind("}")
if i!=-1: raw=raw[:i+1]
raw=raw.strip()
j=json.loads(raw) if raw else {}
d=os.path.dirname(p) or "."
fd,tmp=tempfile.mkstemp(prefix="appsettings.",suffix=".tmp",dir=d); os.close(fd)
with open(tmp,"w",encoding="utf-8") as f:
    json.dump(j,f,indent=2,ensure_ascii=False); f.write("\n")
os.replace(tmp,p)
PY
}

# -------------------------
# init prompts (TTY-safe, aligned)
# -------------------------
tty_required() { [[ -e /dev/tty ]] || die "Init interattivo senza TTY. Suggerito: salva lo script e lancialo localmente."; }
pad_label() { printf "%-18s" "$1"; }

prompt() {
  local label="$1" default="$2" secret="${3:-false}"
  local val=""
  tty_required
  local pfx; pfx="$(pad_label "$label")"

  if [[ "$secret" == "true" && "${PASSWORD_VISIBLE}" != "true" ]]; then
    read -r -s -p "${C1}${pfx}${C0} [${default}]: " val </dev/tty
    echo >/dev/tty
  else
    read -r -e -p "${C1}${pfx}${C0} [${default}]: " val </dev/tty
  fi

  [[ -z "$val" ]] && val="$default"
  printf "%s" "$val"
}

read_existing_config_vars() {
  local cfg="$1"
  MQTT_HOST=""; MQTT_PORT=""; MQTT_TLS=""; MQTT_USER=""; MQTT_PASS=""; MQTT_CLIENT=""; MQTT_CLEAN=""; MQTT_KEEPALIVE=""
  [[ -f "$cfg" ]] || return 0
  ensure_python3
  read -r MQTT_HOST MQTT_PORT MQTT_TLS MQTT_USER MQTT_PASS MQTT_CLIENT MQTT_CLEAN MQTT_KEEPALIVE < <(
    python3 - "$cfg" <<<"$PY_READ_EXISTING"
  )
}

run_init_questions_into_staging() {
  local staging_cfg="${STAGING_DIR%/}/appsettings.json"
  [[ -f "$staging_cfg" ]] || die "Init richiesto ma appsettings.json non trovato in staging."
  ensure_python3

  sanitize_json_file "$staging_cfg"
  read_existing_config_vars "$staging_cfg"

  echo
  echo "${C1}${CM}--- Configurazione iniziale ---${C0}"
  echo "${CY}(Invio = mantieni valore proposto)${C0}"
  echo

  local host port tls user pwd client clean keepalive
  host="$(prompt 'MQTT Host'         "${MQTT_HOST:-$DEFAULT_MQTT_HOST}")"
  port="$(prompt 'MQTT Port'         "${MQTT_PORT:-$DEFAULT_MQTT_PORT}")"
  tls="$(prompt  'Use TLS'           "${MQTT_TLS:-$DEFAULT_MQTT_TLS}")"
  user="$(prompt 'MQTT Username'     "${MQTT_USER:-}")"
  pwd="$(prompt  'MQTT Password'     "${MQTT_PASS:-}" true)"
  client="$(prompt 'Client'          "${MQTT_CLIENT:-$DEFAULT_CLIENT_ID}")"
  clean="$(prompt  'CleanSession'    "${MQTT_CLEAN:-$DEFAULT_MQTT_CLEAN}")"
  keepalive="$(prompt 'KeepAliveSec' "${MQTT_KEEPALIVE:-$DEFAULT_MQTT_KEEPALIVE}")"

  python3 - "$staging_cfg" "$host" "$port" "$tls" "$user" "$pwd" "$client" "$clean" "$keepalive" <<<"$PY_APPLY_INIT" \
    || die "Scrittura config init fallita."

  sanitize_json_file "$staging_cfg"
  log "Configurazione applicata (init)."
}

preserve_config_into_staging() {
  local old_cfg="${INSTALL_DIR%/}/appsettings.json"
  local new_cfg="${STAGING_DIR%/}/appsettings.json"

  [[ -f "$new_cfg" ]] || { warn "Nuovo pacchetto senza appsettings.json: skip merge."; return 0; }
  [[ -f "$old_cfg" ]] || { log "Nessun appsettings.json esistente: niente da preservare."; return 0; }
  ensure_python3

  sanitize_json_file "$old_cfg"
  sanitize_json_file "$new_cfg"

  log "Merge appsettings.json: preservo chiavi [Mqtt,Client]"
  if ! python3 - "Mqtt,Client" "$old_cfg" "$new_cfg" <<<"$PY_MERGE"; then
    warn "Merge fallito: procedo senza merge (uso config del pacchetto)."
    return 0
  fi
  sanitize_json_file "$new_cfg"
}

# -------------------------
# update logic
# -------------------------
read_remote_sha1() {
  local sha_file="$1" sha
  http_get "$SHA1_URL" "$sha_file" || return 1
  sha="$(awk 'NR == 1 {print $1; exit}' "$sha_file" | tr -d '\r')" || return 1
  [[ "$sha" =~ ^[0-9a-fA-F]{40}$ ]] || return 1
  printf '%s\n' "${sha,,}"
}

read_local_sha1() { [[ -f "$LOCAL_SHA1_FILE" ]] && awk '{print $1}' "$LOCAL_SHA1_FILE" | tr -d '\r\n' || echo ""; }
save_local_sha1() { local sha="$1"; echo "$sha  ${PACKAGE_LATEST_NAME}" >"$LOCAL_SHA1_FILE"; }
download_archive() { http_get "$ARCHIVE_URL" "$1"; }

verify_archive_sha1() {
  local archive="$1" expected="$2"
  local got; got="$(sha1_file "$archive")"
  [[ "$got" == "$expected" ]] || die "SHA1 mismatch: atteso $expected, ottenuto $got"
}

extract_archive_to() {
  local archive="$1" dest="$2"
  rm -rf "$dest"
  mkdir -p "$dest"
  tar -xzf "$archive" -C "$dest"
}

post_install_checks() {
  [[ -f "${INSTALL_DIR%/}/FrnRA.Client.dll" ]] || die "Install incompleta: manca FrnRA.Client.dll"
  [[ -f "${INSTALL_DIR%/}/${START_SCRIPT}" ]] || die "Install incompleta: manca ${START_SCRIPT}"
  chmod +x "${INSTALL_DIR%/}/${START_SCRIPT}" || true
  sanitize_json_file "${INSTALL_DIR%/}/appsettings.json" || true
}

prepare_staged_client() {
  local config="${STAGING_DIR}/FrnRA.Client.runtimeconfig.json"
  local arch kind
  [[ -f "${STAGING_DIR}/FrnRA.Client.dll" && -f "${STAGING_DIR}/${START_SCRIPT}" ]] \
    || die "Pacchetto incompleto: manca FrnRA.Client.dll o ${START_SCRIPT}."

  case "$(dpkg --print-architecture)" in
    armhf) arch=arm ;;
    arm64) arch=arm64 ;;
    amd64) arch=x64 ;;
    *) die "Architettura non supportata da FrnRA Client." ;;
  esac

  ensure_python3
  kind="$(python3 - "$config" "$DOTNET_CHANNEL" "$arch" <<'PY'
import json, sys
from pathlib import Path

config, channel, arch = sys.argv[1:]
path = Path(config)
options = json.loads(path.read_text(encoding="utf-8-sig"))["runtimeOptions"]
if options.get("tfm") != f"net{channel}":
    sys.exit(f"Pacchetto incompatibile: atteso net{channel}.")
apphost = path.with_name("FrnRA.Client")
with apphost.open("rb") as binary:
    header = binary.read(20)
expected = {"arm": (1, 40), "arm64": (2, 183), "x64": (2, 62)}[arch]
if len(header) != 20 or header[:4] != b"\x7fELF" or header[5] != 1 or (header[4], int.from_bytes(header[18:20], "little")) != expected:
    sys.exit(f"Pacchetto non adatto a linux-{arch}.")
frameworks = options.get("includedFrameworks", [])
if any(framework["name"] == "Microsoft.NETCore.App" for framework in frameworks):
    if not path.with_name("libcoreclr.so").is_file():
        sys.exit("Pacchetto self-contained incompleto: manca libcoreclr.so.")
    print("self-contained")
else:
    print("framework-dependent")
PY
  )" || die "Controllo del pacchetto in staging fallito: il client installato non e' stato modificato."

  if [[ "$kind" == "self-contained" ]]; then
    ensure_dotnet_deps
    chmod +x "${STAGING_DIR}/FrnRA.Client"
  else
    ensure_dotnet_runtime "$arch"
  fi
  chmod +x "${STAGING_DIR}/${START_SCRIPT}"
  ensure_rsync
}

do_update() {
  local archive_file="${DOWNLOAD_DIR}/${PACKAGE_LATEST_NAME}"
  local remote_sha="$1"

  log "Scarico archivio: ${ARCHIVE_URL}"
  download_archive "$archive_file"
  verify_archive_sha1 "$archive_file" "$remote_sha"
  log "Archivio verificato."

  log "Estraggo in staging: ${STAGING_DIR}"
  extract_archive_to "$archive_file" "$STAGING_DIR"
  prepare_staged_client

  if [[ "${FORCE_INIT}" != "true" ]]; then
    preserve_config_into_staging
  else
    run_init_questions_into_staging
  fi

  disable_cron_line "$CRON_USER"
  kill_client_processes
  log "Install (rsync --delete) -> ${INSTALL_DIR}"
  sync_install_dir "$STAGING_DIR" "$INSTALL_DIR"
  rm -rf "$STAGING_DIR"

  post_install_checks
  save_local_sha1 "$remote_sha"
  log "SHA locale aggiornato: $remote_sha"

  ensure_cron_enabled "$CRON_USER"
  log "Update completato."
}

do_update_if_needed() {
  local remote_sha_file="${TMP_DIR}/latest.remote.sha1"
  local remote_sha local_sha

  remote_sha="$(read_remote_sha1 "$remote_sha_file")" || die "Impossibile leggere un checksum SHA1 valido dal feed: $SHA1_URL"
  local_sha="$(read_local_sha1)"

  if [[ "${FORCE_INIT}" == "true" ]]; then
    log "--init attivo: forzo download e install."
    do_update "$remote_sha"
    return 0
  fi

  if [[ -n "$local_sha" && "$local_sha" == "$remote_sha" ]]; then
    log "Nessun aggiornamento: SHA uguale ($remote_sha)"
    return 0
  fi

  log "Aggiornamento necessario. SHA locale='${local_sha:-<none>}' remoto='$remote_sha'"
  do_update "$remote_sha"
}

# -------------------------
# STATUS / STOP / START
# -------------------------
safe_remote_sha() {
  local tmp="${TMP_DIR}/status.remote.sha1"
  read_remote_sha1 "$tmp" 2>/dev/null || echo "N/A"
}

cmd_status() {
  ensure_cron_pkg
  echo "${C1}${CM}--- STATUS ---${C0}"
  local d runtime="NO"
  if d="$(dotnet_runtime_path)"; then runtime="YES"; fi
  if [[ -x "${INSTALL_DIR}/FrnRA.Client" && -f "${INSTALL_DIR}/libcoreclr.so" ]]; then
    runtime="self-contained"
  fi

  local cronst; cronst="$(cron_state "$CRON_USER")"
  local procst; procst="$(process_state)"
  local lsha; lsha="$(read_local_sha1)"
  local rsha; rsha="$(safe_remote_sha)"

  printf "%-18s %s\n" "Dotnet:" "${d:-<not found>}"
  printf "%-18s %s\n" "Runtime .NET ${DOTNET_CHANNEL}:" "$runtime"
  printf "%-18s %s\n" "Install dir:" "$INSTALL_DIR"
  printf "%-18s %s\n" "Cron user:" "$CRON_USER"
  printf "%-18s %s\n" "Cron state:" "$cronst"
  printf "%-18s %s\n" "Process:" "$procst"
  printf "%-18s %s\n" "Local SHA:" "${lsha:-<none>}"
  printf "%-18s %s\n" "Remote SHA:" "$rsha"
  printf "%-18s %s\n" "Archive URL:" "$ARCHIVE_URL"
  echo
}

cmd_stop() {
  ensure_cron_pkg
  log "STOP: disabilito cron e kill processo"
  disable_cron_line "$CRON_USER" || true
  kill_client_processes || true
  log "STOP completato."
}

cmd_start() {
  ensure_cron_pkg
  log "START: abilito cron"
  ensure_cron_enabled "$CRON_USER"
  log "START completato."
}

# -------------------------
# MAIN / ARGS
# -------------------------
ACTION="update"
FORCE_INIT="false"

for arg in "${@:-}"; do
  case "$arg" in
    --init)   FORCE_INIT="true" ;;
    --insecure) CURL_INSECURE="true" ;;
    --status) ACTION="status" ;;
    --stop)   ACTION="stop" ;;
    --start)  ACTION="start" ;;
    *) ;;
  esac
done

if [[ "$ACTION" == "update" && "$SERVER_BASE_URL" != https://* ]]; then
  die 'Imposta SERVER_BASE_URL con l’URL HTTPS dei pacchetti client.'
fi

need_root
header
if [[ "$CURL_INSECURE" == "true" && ( "$ACTION" == "update" || "$ACTION" == "status" ) ]]; then
  warn "Verifica del certificato TLS disattivata per il feed di aggiornamento."
fi
ensure_dirs

# cron può servire a tutti i comandi (status/stop/start/update)
ensure_cron_pkg
mkdir -p "$INSTALL_DIR"
chmod 0755 "$INSTALL_DIR"

# prima installazione: se manca config -> init
if [[ ! -f "${INSTALL_DIR%/}/appsettings.json" ]]; then
  FORCE_INIT="true"
  log "Prima installazione rilevata (manca appsettings.json): modalità init."
fi

case "$ACTION" in
  status) cmd_status ;;
  stop)   cmd_stop ;;
  start)  cmd_start ;;
  update|*)
    do_update_if_needed
    ;;
esac

echo
echo "${CG}${C1}✓ Fine.${C0}"
