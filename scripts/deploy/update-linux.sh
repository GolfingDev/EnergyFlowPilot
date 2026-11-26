#!/usr/bin/env bash

set -euo pipefail

# Updates an existing EnergyFlowPilot Linux installation from the current Git checkout.
# This script assumes scripts/deploy/setup-raspberry.sh has already prepared:
# - systemd service
# - nginx static frontend root
# - persistent config/data/log directories
#
# Usage:
#   sudo ./scripts/deploy/update-linux.sh
#
# Optional environment overrides:
#   APP_NAME=energyflowpilot
#   SERVICE_NAME=energyflowpilot-api.service
#   PUBLISH_RUNTIME=linux-arm64
#   BACKEND_PORT=5094
#   GIT_BRANCH=develop

APP_NAME="${APP_NAME:-energyflowpilot}"
SERVICE_USER="${APP_NAME}"
SERVICE_GROUP="${APP_NAME}"
SERVICE_NAME="${SERVICE_NAME:-${APP_NAME}-api.service}"

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "${SCRIPT_DIR}/../.." && pwd)"

API_PROJECT_PATH="${REPO_ROOT}/src/TibberVictronController.Api/TibberVictronController.Api.csproj"
FRONTEND_PATH="${REPO_ROOT}/src/TibberVictronController.Frontend"

INSTALL_ROOT="/opt/${APP_NAME}"
API_PUBLISH_DIR="${INSTALL_ROOT}/api"
API_STAGING_DIR="${INSTALL_ROOT}/api-next"
FRONTEND_WEB_ROOT="/var/www/${APP_NAME}"
NGINX_SITE_FILE="/etc/nginx/sites-available/${APP_NAME}.conf"
NGINX_SITE_LINK="/etc/nginx/sites-enabled/${APP_NAME}.conf"

BACKEND_PORT="${BACKEND_PORT:-5094}"
PUBLISH_RUNTIME="${PUBLISH_RUNTIME:-linux-arm64}"
HEALTH_CHECK_URL="http://127.0.0.1:${BACKEND_PORT}/health"
GIT_BRANCH="${GIT_BRANCH:-}"

# What is actually installed, independent of the checkout: auto-update-linux.sh compares the remote branch with this,
# so an update that failed after the pull is tried again instead of being taken for done.
DATA_DIR="${DATA_DIR:-/var/lib/${APP_NAME}}"
DEPLOYED_REVISION_FILE="${DEPLOYED_REVISION_FILE:-${INSTALL_ROOT}/deployed-revision}"
DEPLOY_STATUS_FILE="${DEPLOY_STATUS_FILE:-${DATA_DIR}/deploy-status}"
API_PREVIOUS_DIR="${INSTALL_ROOT}/api-previous"
FRONTEND_PREVIOUS_DIR="${INSTALL_ROOT}/frontend-previous"
HEALTH_STABLE_SECONDS="${HEALTH_STABLE_SECONDS:-20}"
SKIP_GIT_UPDATE="${SKIP_GIT_UPDATE:-0}"

CURRENT_PHASE="Start"
FAILURE_MESSAGE=""
DEPLOY_RECORDED=0

require_root() {
  if [[ "${EUID}" -ne 0 ]]; then
    echo "Dieses Update-Skript muss mit Root-Rechten ausgefuehrt werden." >&2
    exit 1
  fi
}

require_command() {
  local command_name="$1"

  if ! command -v "${command_name}" >/dev/null 2>&1; then
    echo "Benoetigter Befehl fehlt: ${command_name}" >&2
    exit 1
  fi
}

print_matching_services() {
  local matches
  matches="$(systemctl list-unit-files --type=service --no-legend 2>/dev/null \
    | awk '{ print $1 }' \
    | grep -Ei 'energy|flow|pilot|tibber|victron' || true)"

  if [[ -n "${matches}" ]]; then
    echo "Gefundene aehnliche Services:" >&2
    echo "${matches}" >&2
  fi
}

# True when systemd knows the unit. Deliberately no "list-unit-files | grep -q": under pipefail an early grep exit
# makes the writer fail with SIGPIPE, and the script reported the existing service as missing (2026-11-26; every
# deployment failed from then on, because the check runs before the new script version is pulled).
unit_exists() {
  [[ "$(systemctl show --property=LoadState --value "$1" 2>/dev/null)" == "loaded" ]]
}

service_unit_exists() {
  unit_exists "${SERVICE_NAME}"
}

validate_environment() {
  require_command git
  require_command dotnet
  require_command npm
  require_command rsync
  require_command systemctl
  require_command curl

  if [[ ! -d "${REPO_ROOT}/.git" ]]; then
    echo "Kein Git-Repository gefunden: ${REPO_ROOT}" >&2
    exit 1
  fi

  if [[ ! -f "${API_PROJECT_PATH}" ]]; then
    echo "Backend-Projekt nicht gefunden: ${API_PROJECT_PATH}" >&2
    exit 1
  fi

  if [[ ! -f "${FRONTEND_PATH}/package.json" ]]; then
    echo "Frontend-Projekt nicht gefunden: ${FRONTEND_PATH}/package.json" >&2
    exit 1
  fi

  if [[ ! -d "${API_PUBLISH_DIR}" ]]; then
    echo "Backend-Publish-Verzeichnis fehlt: ${API_PUBLISH_DIR}" >&2
    echo "Bitte zuerst setup-raspberry.sh ausfuehren." >&2
    exit 1
  fi

  if [[ ! -d "${FRONTEND_WEB_ROOT}" ]]; then
    echo "Frontend-Webroot fehlt: ${FRONTEND_WEB_ROOT}" >&2
    echo "Bitte zuerst setup-raspberry.sh ausfuehren." >&2
    exit 1
  fi

  if ! service_unit_exists; then
    echo "systemd-Service fehlt: ${SERVICE_NAME}" >&2
    print_matching_services
    echo "Falls der Service anders heisst, starte mit SERVICE_NAME=<name>.service." >&2
    echo "Falls APP_NAME abweicht, starte mit APP_NAME=<name>." >&2
    echo "Wenn noch kein Service existiert, bitte zuerst setup-raspberry.sh ausfuehren." >&2
    exit 1
  fi
}

validate_clean_worktree() {
  if [[ -n "$(git -C "${REPO_ROOT}" status --porcelain)" ]]; then
    echo "Das Repository hat lokale Aenderungen. Update wird abgebrochen." >&2
    echo "Bitte committen, stashen oder bewusst bereinigen:" >&2
    git -C "${REPO_ROOT}" status --short >&2
    exit 1
  fi
}

update_repository() {
  git config --global --add safe.directory "${REPO_ROOT}" >/dev/null 2>&1 || true

  if [[ -n "${GIT_BRANCH}" ]]; then
    git -C "${REPO_ROOT}" checkout "${GIT_BRANCH}"
  fi

  validate_clean_worktree
  git -C "${REPO_ROOT}" fetch --prune
  git -C "${REPO_ROOT}" pull --ff-only
}

publish_backend_to_staging() {
  rm -rf "${API_STAGING_DIR}"
  install -d -m 0755 "${API_STAGING_DIR}"

  # Persistent build servers (MSBuild nodes, Roslyn compiler server) outlive this script by 10+ minutes and
  # would inherit the deploy lock (fd 8), keeping later updates waiting long after this one finished.
  # Hence no build servers, and fd 8 is closed for the dotnet processes as a second safeguard.
  dotnet restore "${API_PROJECT_PATH}" --disable-build-servers 8>&-
  dotnet publish "${API_PROJECT_PATH}" \
    --configuration Release \
    --runtime "${PUBLISH_RUNTIME}" \
    --self-contained false \
    --disable-build-servers \
    --output "${API_STAGING_DIR}" 8>&-

  chown -R "${SERVICE_USER}:${SERVICE_GROUP}" "${API_STAGING_DIR}"
}

build_frontend() {
  pushd "${FRONTEND_PATH}" >/dev/null

  if [[ -f package-lock.json ]]; then
    npm ci
  else
    npm install
  fi

  npm run build
  popd >/dev/null
}

deploy_files() {
  local service_was_active=0
  local deploy_status=0

  if systemctl is-active --quiet "${SERVICE_NAME}"; then
    service_was_active=1
  fi

  save_previous_version
  systemctl stop "${SERVICE_NAME}"

  set +e
  rsync -a --delete "${API_STAGING_DIR}/" "${API_PUBLISH_DIR}/" &&
    chown -R "${SERVICE_USER}:${SERVICE_GROUP}" "${API_PUBLISH_DIR}" &&
    rsync -a --delete "${FRONTEND_PATH}/dist/" "${FRONTEND_WEB_ROOT}/" &&
    chown -R www-data:www-data "${FRONTEND_WEB_ROOT}"
  deploy_status="$?"
  set -e

  if [[ "${deploy_status}" -ne 0 ]]; then
    # A half-copied installation must not be started: put the previous one back instead.
    rollback "Dateiaustausch fehlgeschlagen"
    if [[ "${service_was_active}" -eq 1 ]] && ! systemctl is-active --quiet "${SERVICE_NAME}"; then
      systemctl start "${SERVICE_NAME}" || true
    fi

    return "${deploy_status}"
  fi

  # The new binary must be present before adding hooks that use its stop-only entry point.
  # Empty ExecStartPre=/ExecStopPost= lines reset hooks from the base unit, so they never run twice.
  # The "-" prefix keeps a failed pre-start release from blocking the service: the started process
  # keeps single-battery control locked and offers the manual recovery confirmation in the dashboard.
  install -d "/etc/systemd/system/${SERVICE_NAME}.d"
  cat > "/etc/systemd/system/${SERVICE_NAME}.d/joint-battery.conf" <<EOF
[Service]
Type=notify
NotifyAccess=main
WatchdogSec=15
WatchdogSignal=SIGKILL
TimeoutStartSec=90
TimeoutStopSec=20
ExecStartPre=
ExecStartPre=-/usr/bin/dotnet ${API_PUBLISH_DIR}/TibberVictronController.Api.dll --joint-stop
ExecStopPost=
ExecStopPost=/usr/bin/dotnet ${API_PUBLISH_DIR}/TibberVictronController.Api.dll --joint-stop
EOF
  systemctl daemon-reload
  systemctl start "${SERVICE_NAME}"

  if unit_exists nginx.service; then
    systemctl reload nginx || systemctl restart nginx
  fi
}

write_nginx_config() {
  if ! command -v nginx >/dev/null 2>&1; then
    return 0
  fi

  cat > "${NGINX_SITE_FILE}" <<EOF
server {
    listen 80;
    listen [::]:80;
    server_name _;

    root ${FRONTEND_WEB_ROOT};
    index index.html;

    location /api/ {
        proxy_pass http://127.0.0.1:${BACKEND_PORT};
        proxy_http_version 1.1;
        proxy_set_header Upgrade \$http_upgrade;
        proxy_set_header Connection "upgrade";
        proxy_set_header Host \$host;
        proxy_set_header X-Real-IP \$remote_addr;
        proxy_set_header X-Forwarded-For \$proxy_add_x_forwarded_for;
        proxy_set_header X-Forwarded-Proto \$scheme;
        proxy_read_timeout 1h;
        proxy_send_timeout 1h;
    }

    location = /health {
        proxy_pass http://127.0.0.1:${BACKEND_PORT};
        proxy_http_version 1.1;
        proxy_set_header Host \$host;
        proxy_set_header X-Real-IP \$remote_addr;
        proxy_set_header X-Forwarded-For \$proxy_add_x_forwarded_for;
        proxy_set_header X-Forwarded-Proto \$scheme;
    }

    location /hubs/ {
        proxy_pass http://127.0.0.1:${BACKEND_PORT};
        proxy_http_version 1.1;
        proxy_set_header Upgrade \$http_upgrade;
        proxy_set_header Connection "upgrade";
        proxy_set_header Host \$host;
        proxy_set_header X-Real-IP \$remote_addr;
        proxy_set_header X-Forwarded-For \$proxy_add_x_forwarded_for;
        proxy_set_header X-Forwarded-Proto \$scheme;
        proxy_read_timeout 1h;
        proxy_send_timeout 1h;
    }

    location / {
        try_files \$uri \$uri/ /index.html;
    }
}
EOF

  ln -sf "${NGINX_SITE_FILE}" "${NGINX_SITE_LINK}"
}

# The started version counts as working when the API answers /health and is still running a little later.
# 503 ("Unhealthy") also counts as an answer: it reports the devices or their data (Victron offline, no plan yet),
# not the new code, and rolling back would not change it. What is caught: a process that does not start, crashes in
# start-up (for example in the database upgrade) or is killed by the watchdog shortly after.
wait_for_healthcheck() {
  local attempts=45
  local delay_seconds=2
  local attempt
  local code

  for (( attempt=1; attempt<=attempts; attempt++ )); do
    code="$(curl -s -o /dev/null -w '%{http_code}' --max-time 5 "${HEALTH_CHECK_URL}" 2>/dev/null || true)"
    if [[ "${code}" == "200" || "${code}" == "503" ]]; then
      sleep "${HEALTH_STABLE_SECONDS}"
      if systemctl is-active --quiet "${SERVICE_NAME}" &&
        [[ "$(curl -s -o /dev/null -w '%{http_code}' --max-time 5 "${HEALTH_CHECK_URL}" 2>/dev/null || true)" =~ ^(200|503)$ ]]; then
        echo "Health-Check erfolgreich: ${HEALTH_CHECK_URL} (HTTP ${code})"
        return 0
      fi
      echo "Der Dienst hat geantwortet, laeuft aber ${HEALTH_STABLE_SECONDS} Sekunden spaeter nicht mehr." >&2
      return 1
    fi

    sleep "${delay_seconds}"
  done

  echo "Warnung: Health-Check unter ${HEALTH_CHECK_URL} wurde nicht rechtzeitig erfolgreich." >&2
  echo "Bitte pruefen: systemctl status ${SERVICE_NAME} und journalctl -u ${SERVICE_NAME} -n 200 --no-pager" >&2
  return 1
}

# Status of the last update attempt where the API's service user can read it: the operations alerts push a message
# while the last attempt failed (docs/30-operations/security-and-deployment.md, "Automatic update").
write_deploy_status() {
  local result="$1"
  local message="$2"
  local revision
  revision="$(git -C "${REPO_ROOT}" rev-parse HEAD 2>/dev/null || echo unknown)"
  [[ -d "${DATA_DIR}" ]] || return 0
  local temporary="${DEPLOY_STATUS_FILE}.tmp"
  {
    printf 'result=%s\n' "${result}"
    printf 'revision=%s\n' "${revision}"
    printf 'atUtc=%s\n' "$(date -u '+%Y-%m-%dT%H:%M:%SZ')"
    printf 'message=%s\n' "${message//$'\n'/ }"
  } > "${temporary}"
  chmod 0644 "${temporary}"
  mv -f "${temporary}" "${DEPLOY_STATUS_FILE}"
}

phase() {
  CURRENT_PHASE="$1"
}

# Any failure that is not handled further down ends here: the status file then names the step that failed.
on_exit() {
  local status=$?
  if [[ "${DEPLOY_RECORDED}" -eq 0 && "${status}" -ne 0 ]]; then
    write_deploy_status failed "${FAILURE_MESSAGE:-Schritt \"${CURRENT_PHASE}\" fehlgeschlagen}" || true
  fi
}

# Keeps the running version before it is replaced, so a version that does not start can be put back.
save_previous_version() {
  if [[ -z "$(ls -A "${API_PUBLISH_DIR}" 2>/dev/null)" ]]; then
    return 0
  fi
  install -d -m 0755 "${API_PREVIOUS_DIR}" "${FRONTEND_PREVIOUS_DIR}"
  rsync -a --delete "${API_PUBLISH_DIR}/" "${API_PREVIOUS_DIR}/"
  rsync -a --delete "${FRONTEND_WEB_ROOT}/" "${FRONTEND_PREVIOUS_DIR}/"
}

# Puts the previous version back after the new one failed. The database stays as the new version left it: schema
# changes are additive only (AGENTS.md), so the previous version runs on it.
rollback() {
  local reason="$1"

  if [[ -z "$(ls -A "${API_PREVIOUS_DIR}" 2>/dev/null)" ]]; then
    FAILURE_MESSAGE="${reason}; keine vorherige Version zum Zuruecksetzen vorhanden"
    echo "${FAILURE_MESSAGE}" >&2
    return 0
  fi

  echo "${reason}. Die vorherige Version wird wiederhergestellt." >&2
  systemctl stop "${SERVICE_NAME}" || true
  rsync -a --delete "${API_PREVIOUS_DIR}/" "${API_PUBLISH_DIR}/"
  chown -R "${SERVICE_USER}:${SERVICE_GROUP}" "${API_PUBLISH_DIR}"
  rsync -a --delete "${FRONTEND_PREVIOUS_DIR}/" "${FRONTEND_WEB_ROOT}/"
  chown -R www-data:www-data "${FRONTEND_WEB_ROOT}"
  systemctl daemon-reload
  systemctl start "${SERVICE_NAME}" || true
  if unit_exists nginx.service; then
    systemctl reload nginx || systemctl restart nginx || true
  fi

  if wait_for_healthcheck; then
    FAILURE_MESSAGE="${reason}; die vorherige Version $(cat "${DEPLOYED_REVISION_FILE}" 2>/dev/null | cut -c1-7) laeuft wieder"
  else
    FAILURE_MESSAGE="${reason}; auch die vorherige Version startet nicht"
  fi
  echo "${FAILURE_MESSAGE}" >&2
}

cleanup() {
  rm -rf "${API_STAGING_DIR}"
}

print_summary() {
  local head_revision
  head_revision="$(git -C "${REPO_ROOT}" rev-parse --short HEAD)"

  cat <<EOF

EnergyFlowPilot Update abgeschlossen.

- Git-Revision: ${head_revision}
- Backend: ${API_PUBLISH_DIR}
- Frontend: ${FRONTEND_WEB_ROOT}
- Service: ${SERVICE_NAME}
- Health: ${HEALTH_CHECK_URL}

EOF
}

acquire_deploy_lock() {
  # A manual run and the cron auto-update must not build into the same bin/obj folders at once
  # (seen as "GenerateDepsFile ... being used by another process"). This lock is separate from the
  # auto-update lock, so auto-update-linux.sh calling this script cannot deadlock on its own lock.
  local lock_file="${DEPLOY_LOCK_FILE:-/var/lock/${APP_NAME}-deploy.lock}"
  exec 8>"${lock_file}"
  if ! flock -n 8; then
    echo "Ein anderes Update laeuft bereits; warte bis zu 15 Minuten auf dessen Ende ..."
    if ! flock -w 900 8; then
      echo "Das laufende Update ist nach 15 Minuten nicht beendet. Abbruch." >&2
      exit 1
    fi
  fi
}

main() {
  require_root
  acquire_deploy_lock
  trap on_exit EXIT

  phase "Vorpruefung"
  validate_environment
  phase "Git-Aktualisierung"
  # auto-update-linux.sh pulls first and then starts the new version of this script (SKIP_GIT_UPDATE=1), so a fix
  # in this script applies to the very update that brings it.
  if [[ "${SKIP_GIT_UPDATE}" != "1" ]]; then
    update_repository
  fi
  phase "Backend-Build"
  publish_backend_to_staging
  phase "Frontend-Build"
  build_frontend
  phase "nginx-Konfiguration"
  write_nginx_config
  phase "Austausch und Neustart"
  deploy_files
  if ! wait_for_healthcheck; then
    rollback "Die neue Version startet nicht"
    cleanup
    exit 1
  fi
  cleanup

  git -C "${REPO_ROOT}" rev-parse HEAD > "${DEPLOYED_REVISION_FILE}"
  write_deploy_status ok "Update erfolgreich"
  DEPLOY_RECORDED=1
  print_summary
}

main "$@"
