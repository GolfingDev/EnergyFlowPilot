# Security And Deployment

## Security Rules

- No secrets in the repository.
- Store runtime settings and required access data in the database.
- Example configuration may show keys but must not contain real values.
- Sensitive values must not be logged or returned to the frontend in plain text.
- The SQLite database file must be protected by operating system permissions on the Raspberry Pi.
- Remote access is only allowed with Entra sign-in enabled (roles `Admin` and `Viewer`); every state-changing request requires `Admin`. Bootstrap credentials of the sign-in live in `/etc/<app-name>/api.env`, not in the settings database. See `authentication-and-remote-access.md`.

## Hardware Rules

- Hardware access must always go through interfaces.
- Local development and tests must use fakes or mocks.
- No implementation should require real Victron hardware to run unit tests.

## Deployment Target

The production target is a Raspberry Pi.

Planned deployment components:

- ASP.NET Core service
- SQLite database
- MQTTnet 5 for Victron/MQTT communication
- Tibber API client
- systemd service
- nginx reverse proxy

## Operational Rules

- Startup failures should be explicit.
- Health information should be visible through API endpoints. `GET /health` is anonymous (update check) and reports
  MQTT, the decision worker and the joint execution with fixed texts and timestamps only, never exception messages.
  The joint execution is `Degraded` while blocked or restoring and `Unhealthy` (HTTP 503) when it owns the batteries but
  has not reported for more than 30 s.
- Unexpected API errors return `{ "message": "<fixed German text>", "traceId": "..." }`; exception type and message
  stay in the file log (`api-errors-*.log`) under the same trace id.
- Background workers should log degraded states.
- Worker processes, cron jobs or scheduled control loops should catch unexpected production exceptions and send a clearly formatted failure email with enough context to identify the failing component, time and error cause quickly.
- Victron MQTT telemetry should be read as a live stream and not as a stale cache layer.
- Tibber and weather forecast fetches may use coarse caching, for example several hours or even one daily refresh where the provider update cadence allows it.

## Automatic Linux Updates

The Raspberry Pi deployment can be updated from Git by cron. The periodic job should run `scripts/deploy/auto-update-linux.sh`; that script fetches the configured branch and compares `origin/<branch>` with the **installed** revision, not with the checkout.

Since 2026-11-26 (before, a build that failed after the pull was taken for done and never retried, and a broken check in the update script blocked every later update):

- **Installed revision:** `update-linux.sh` writes `/opt/<app-name>/deployed-revision` only after the new version has started. Without that file (installations from before) the checkout counts as installed.
- **Order:** the auto updater pulls first (fast-forward only) and then starts the update script from the new checkout with `SKIP_GIT_UPDATE=1`, so a fix in the update script applies to the update that brings it.
- **Start check and rollback:** the running version is kept in `/opt/<app-name>/api-previous` and `/opt/<app-name>/frontend-previous` before it is replaced. The new version counts as started when `/health` answers (HTTP 200 or 503: 503 reports the devices or their data, not the code) and the service is still running 20 seconds later. Otherwise, or when copying the files fails, the previous version is put back and started. The database is not rolled back; schema changes are additive only.
- **Retry:** a revision whose update failed is retried at most every 60 minutes (`FAILED_RETRY_MINUTES`), so a build that fails for good does not load the Pi every five minutes. A new commit is tried at once.
- **Status:** every attempt writes `/var/lib/<app-name>/deploy-status` (`result=ok|failed`, `revision`, `atUtc`, `message` with the failed step). While it says `failed`, the operations alerts send the push message "Update fehlgeschlagen" (`docs/20-domain/time-and-observability.md`). If neither the new nor the previous version starts, there is no process left to send it.

Example root crontab entry:

```cron
*/5 * * * * APP_NAME=energyflowpilot GIT_BRANCH=develop /opt/tibber-victron-controller/scripts/deploy/auto-update-linux.sh
```

The auto updater writes to `/var/log/<app-name>/auto-update.log` by default and uses `/var/lock/<app-name>-auto-update.lock` to prevent overlapping deployments. Local uncommitted changes stop the update, so production-only configuration must stay in `/etc/<app-name>/api.env`, the SQLite database or environment variables rather than in tracked files.

The cron file can also be installed through the helper script:

```bash
sudo APP_NAME=energyflowpilot GIT_BRANCH=develop CRON_SCHEDULE="*/5 * * * *" ./scripts/deploy/install-auto-update-cron.sh
```
