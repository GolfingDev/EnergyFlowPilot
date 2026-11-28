#!/usr/bin/env bash
# Sets up the read-only partner API that FinancePilot uses to fetch the cost split (docs/20-domain/energy-costs.md,
# step 6). Run on the Pi as root: sudo bash financepilot-partner-key.sh
# Generates a new random key and writes it into both environment files; the key is never printed.
# Afterwards both services must be restarted to pick it up (the script asks before doing that).
set -euo pipefail

EFP_ENV=/etc/energyflowpilot/api.env
FP_ENV=/etc/financepilot/app.env
LISTEN_URL=http://172.31.249.1:5095

if [[ $EUID -ne 0 ]]; then echo "Bitte mit sudo ausführen." >&2; exit 1; fi
for file in "$EFP_ENV" "$FP_ENV"; do
  [[ -f $file ]] || { echo "$file fehlt." >&2; exit 1; }
done
ip -4 addr show | grep -q "inet 172.31.249.1/" || \
  echo "Hinweis: 172.31.249.1 (Netz finance-partner von FinancePilot) ist gerade nicht vorhanden; EnergyFlowPilot versucht es jede Minute erneut."

key=$(openssl rand -hex 32)

# Replaces or appends KEY=value without the value ever appearing in the process list or the terminal.
set_value() {
  local file=$1 name=$2 value=$3 tmp
  tmp=$(mktemp)
  grep -v "^${name}=" "$file" > "$tmp" || true
  printf '%s=%s\n' "$name" "$value" >> "$tmp"
  cat "$tmp" > "$file"
  rm -f "$tmp"
}

set_value "$EFP_ENV" PartnerApi__ListenUrl "$LISTEN_URL"
set_value "$EFP_ENV" PartnerApi__Key "$key"
set_value "$FP_ENV" EnergyFlowPilot__BaseUrl "$LISTEN_URL"
set_value "$FP_ENV" EnergyFlowPilot__ApiKey "$key"
unset key
echo "Schlüssel und Adresse in $EFP_ENV und $FP_ENV eingetragen."

read -r -p "EnergyFlowPilot jetzt neu starten (Akkusteuerung pausiert kurz)? [j/N] " answer
if [[ $answer == [jJ] ]]; then systemctl restart energyflowpilot-api.service; fi
echo "FinancePilot übernimmt den Schlüssel beim nächsten Neustart seines Containers (Compose-Projekt financepilot)."
