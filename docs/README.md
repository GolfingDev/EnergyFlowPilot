# Project Documentation

This folder is the source of truth for project decisions, user requirements and implementation constraints.

When a requirement in this folder changes, future code changes must follow the updated requirement. If code already exists and conflicts with these documents, the conflict should be made explicit before implementation continues.

## Reading Order

1. `00-governance/working-agreement.md`
2. `00-governance/requirement-handling.md`
3. `00-governance/coding-standards.md`
4. `10-architecture/target-architecture.md`
5. `10-architecture/project-structure.md`
6. `20-domain/battery-decision-engine.md`
7. `20-domain/time-and-observability.md`
8. `30-operations/security-and-deployment.md`
9. `30-operations/configuration-and-access-data.md`
10. `30-operations/tibber-api.md`
11. `40-delivery/testing-strategy.md`
12. `40-delivery/backlog.md`
13. `30-operations/weishaupt-warmwasser.md`
14. `40-delivery/acceptance-zentrale.md`
15. `10-architecture/frontend-architecture.md`
16. `20-domain/energy-costs.md`
17. `20-domain/ev-charging.md`
18. `30-operations/persistence-model.md`
19. `30-operations/authentication-and-remote-access.md`
20. `30-operations/e3dc-rscp.md`
21. `30-operations/electricity-price-providers.md`
22. `30-operations/homematic-telemetry.md`
23. `30-operations/backup-and-restore.md`
24. `20-domain/fixed-tariff.md`

Audit reports are in `audits/`. They describe a past state and are not requirements.

## Rule

Before implementing non-trivial code, check the relevant documents here first and update them when the requested behavior changes the project direction.
