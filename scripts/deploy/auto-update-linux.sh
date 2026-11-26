#!/usr/bin/env bash

set -euo pipefail

# Checks the configured Git branch for new commits and runs update-linux.sh when the installed version differs from
# the remote branch. "Installed" is the revision update-linux.sh records after a successful start
# (/opt/<app>/deployed-revision), not the checkout: an update that failed after the pull is tried again. A revision
# whose update failed is retried at most every FAILED_RETRY_MINUTES (default 60), so a build that fails for good does
# not load the Raspberry Pi every five minutes. The outcome of every attempt is in /var/lib/<app>/deploy-status, which
# the API turns into a push alert while it says "failed".
#
# Intended cron usage:
#   */5 * * * * APP_NAME=energyflowpilot GIT_BRANCH=develop /path/to/repo/scripts/deploy/auto-update-linux.sh
#
# Optional environment overrides:
#   APP_NAME=energyflowpilot
#   SERVICE_NAME=energyflowpilot-api.service
#   PUBLISH_RUNTIME=linux-arm64
#   BACKEND_PORT=5094
#   GIT_BRANCH=develop

APP_NAME="${APP_NAME:-energyflowpilot}"
GIT_BRANCH="${GIT_BRANCH:-develop}"

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "${SCRIPT_DIR}/../.." && pwd)"
UPDATE_SCRIPT="${SCRIPT_DIR}/update-linux.sh"

LOG_DIR="${LOG_DIR:-/var/log/${APP_NAME}}"
LOG_FILE="${LOG_FILE:-${LOG_DIR}/auto-update.log}"
LOCK_FILE="${LOCK_FILE:-/var/lock/${APP_NAME}-auto-update.lock}"
DEPLOYED_REVISION_FILE="${DEPLOYED_REVISION_FILE:-/opt/${APP_NAME}/deployed-revision}"
DEPLOY_STATUS_FILE="${DEPLOY_STATUS_FILE:-/var/lib/${APP_NAME}/deploy-status}"
FAILED_RETRY_MINUTES="${FAILED_RETRY_MINUTES:-60}"

require_root() {
  if [[ "${EUID}" -ne 0 ]]; then
    echo "Dieses Auto-Update-Skript muss mit Root-Rechten ausgefuehrt werden." >&2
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

prepare_logging() {
  install -d -m 0755 "${LOG_DIR}"
  touch "${LOG_FILE}"
  chmod 0644 "${LOG_FILE}"

  exec >>"${LOG_FILE}" 2>&1
}

log() {
  printf '[%s] %s\n' "$(date --iso-8601=seconds)" "$*"
}

validate_environment() {
  require_command flock
  require_command git

  if [[ ! -d "${REPO_ROOT}/.git" ]]; then
    echo "Kein Git-Repository gefunden: ${REPO_ROOT}" >&2
    exit 1
  fi

  if [[ ! -f "${UPDATE_SCRIPT}" ]]; then
    echo "Update-Skript nicht gefunden: ${UPDATE_SCRIPT}" >&2
    exit 1
  fi
}

validate_clean_worktree() {
  if [[ -n "$(git -C "${REPO_ROOT}" status --porcelain)" ]]; then
    log "Lokale Aenderungen gefunden. Auto-Update wird uebersprungen."
    git -C "${REPO_ROOT}" status --short
    exit 0
  fi
}

remote_ref() {
  printf 'origin/%s' "${GIT_BRANCH}"
}

fetch_remote_branch() {
  git config --global --add safe.directory "${REPO_ROOT}" >/dev/null 2>&1 || true
  git -C "${REPO_ROOT}" fetch --prune origin "+refs/heads/${GIT_BRANCH}:refs/remotes/origin/${GIT_BRANCH}"
}

# Before the marker existed, the checkout was what had been deployed.
deployed_revision() {
  if [[ -s "${DEPLOYED_REVISION_FILE}" ]]; then
    head -n 1 "${DEPLOYED_REVISION_FILE}"
  else
    git -C "${REPO_ROOT}" rev-parse HEAD
  fi
}

status_value() {
  sed -n "s/^$1=//p" "${DEPLOY_STATUS_FILE}" 2>/dev/null | head -n 1
}

# Same format as update-linux.sh writes; used for failures before that script runs.
write_failed_status() {
  local message="$1"
  [[ -d "$(dirname "${DEPLOY_STATUS_FILE}")" ]] || return 0
  {
    printf 'result=failed
'
    printf 'revision=%s
' "$(git -C "${REPO_ROOT}" rev-parse HEAD 2>/dev/null || echo unknown)"
    printf 'atUtc=%s
' "$(date -u '+%Y-%m-%dT%H:%M:%SZ')"
    printf 'message=%s
' "${message}"
  } > "${DEPLOY_STATUS_FILE}.tmp"
  chmod 0644 "${DEPLOY_STATUS_FILE}.tmp"
  mv -f "${DEPLOY_STATUS_FILE}.tmp" "${DEPLOY_STATUS_FILE}"
}

# False while the last attempt for this very revision failed less than FAILED_RETRY_MINUTES ago.
retry_is_due() {
  local target="$1"
  local failed_at
  if [[ "$(status_value result)" != "failed" || "$(status_value revision)" != "${target}" ]]; then
    return 0
  fi
  failed_at="$(date -d "$(status_value atUtc)" +%s 2>/dev/null)" || return 0
  (( $(date +%s) - failed_at >= FAILED_RETRY_MINUTES * 60 ))
}

ensure_fast_forward() {
  local target="$1"
  if ! git -C "${REPO_ROOT}" merge-base --is-ancestor HEAD "${target}"; then
    log "Lokaler Branch ist nicht per Fast-Forward auf $(remote_ref) aktualisierbar. Auto-Update abgebrochen."
    git -C "${REPO_ROOT}" log --oneline --decorate --graph --max-count=12 HEAD "${target}"
    write_failed_status "Der Stand auf dem Pi ist nicht per Fast-Forward aktualisierbar"
    exit 1
  fi
}

run_update() {
  local deployed="$1"
  local target="$2"

  log "Neuer Stand: installiert ${deployed:0:7}, Branch ${target:0:7}. Starte Deployment."
  # Pull here, then start the update script from the new checkout: a fix in update-linux.sh (or in its checks)
  # applies to the update that brings it. Before 2026-11-26 the old script ran first and a broken check blocked
  # every later update.
  if [[ "$(git -C "${REPO_ROOT}" rev-parse HEAD)" != "${target}" ]]; then
    if ! git -C "${REPO_ROOT}" checkout -q "${GIT_BRANCH}" || ! git -C "${REPO_ROOT}" pull -q --ff-only origin "${GIT_BRANCH}"; then
      log "Git-Aktualisierung fehlgeschlagen."
      write_failed_status "Git-Aktualisierung fehlgeschlagen"
      exit 1
    fi
  fi

  if GIT_BRANCH="${GIT_BRANCH}" SKIP_GIT_UPDATE=1 bash "${UPDATE_SCRIPT}"; then
    log "Deployment abgeschlossen: $(git -C "${REPO_ROOT}" rev-parse --short HEAD)"
  else
    log "Deployment fehlgeschlagen: $(status_value message)"
    exit 1
  fi
}

main() {
  require_root
  prepare_logging
  validate_environment

  exec 9>"${LOCK_FILE}"
  if ! flock -n 9; then
    log "Ein Auto-Update laeuft bereits. Ueberspringe diesen Lauf."
    exit 0
  fi

  log "Pruefe Git-Updates fuer Branch ${GIT_BRANCH}."
  validate_clean_worktree
  fetch_remote_branch

  local target
  local deployed
  if ! target="$(git -C "${REPO_ROOT}" rev-parse --verify --quiet "$(remote_ref)")"; then
    log "Remote-Branch nicht gefunden: $(remote_ref)"
    exit 1
  fi
  deployed="$(deployed_revision)"

  if [[ "${deployed}" == "${target}" ]]; then
    log "Keine neuen Commits gefunden."
    exit 0
  fi

  if ! retry_is_due "${target}"; then
    log "Das letzte Update auf ${target:0:7} ist fehlgeschlagen ($(status_value message)); naechster Versuch fruehestens ${FAILED_RETRY_MINUTES} Minuten danach."
    exit 0
  fi

  ensure_fast_forward "${target}"
  run_update "${deployed}" "${target}"
}

main "$@"
