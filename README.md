# Ledgerline

[![ci](https://github.com/kubicix/ledgerline/actions/workflows/ci.yml/badge.svg)](https://github.com/kubicix/ledgerline/actions/workflows/ci.yml)
[![codeql](https://github.com/kubicix/ledgerline/actions/workflows/codeql.yml/badge.svg)](https://github.com/kubicix/ledgerline/actions/workflows/codeql.yml)

A payment and wallet backend built as .NET 10 microservices. An event-sourced
double-entry ledger, payment sagas with bank compensation, Risk and email services
communicate through RabbitMQ with a transactional outbox and inbox.

> **Scope.** A portfolio system that shows how money-moving services stay correct:
> idempotent APIs, an event-sourced double-entry ledger, sagas with compensation, and
> reconciliation. Payments go to a simulated bank in this repository; it is not a
> production payment service and is outside PCI DSS scope. Why microservices here, and
> when a modular monolith fits better: [When would I build this as a monolith?](docs/when-monolith.md)

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/diagrams/architecture-core-dark.svg">
  <img src="docs/diagrams/architecture-core.svg" alt="Ledgerline core services: a client calls the YARP gateway with Keycloak tokens; Payments and Accounts and Ledger exchange saga commands and ledger replies over RabbitMQ, with Risk, Notifications and a simulated bank alongside. Each service owns its PostgreSQL database.">
</picture>

**Contents:** [Status](#status) · [Quick start](#quick-start) · [Architecture](#architecture) ·
[Decisions](#decisions) · [Failure scenarios](#failure-scenarios) · [Measurements](#measurements) ·
[Run on Kubernetes](#run-on-kubernetes) · [Deployed on Azure](#deployed-on-azure) ·
[Phase 2](#phase-2-event-stream-read-model-reconciliation) ·
[Demo UI](#demo-ui) · [Security scans in CI](#security-scans-in-ci) ·
[Monolith?](#when-would-i-build-this-as-a-monolith) · [Production](#what-i-would-do-differently-in-production) ·
[Repository layout](#repository-layout)

## Status

All six milestones are done and verified locally, and the full system was deployed once to Azure.

| Milestone | Scope | Verified by |
|---|---|---|
| Design | Design, specs, ADRs, plan, walking skeleton | Review |
| M1 | Accounts and Ledger, Payments, RabbitMQ, outbox and inbox, one command | Smoke flow on Compose |
| M2 | Sagas with compensation, Risk, Notifications, gateway, auth | 505 tests; [integration record](https://github.com/kubicix/ledgerline/pull/2) |
| M3 | Failure-scenario tests, k6, OpenTelemetry dashboards, CI security scans | [Integration record](https://github.com/kubicix/ledgerline/pull/3) |
| M4 | Kubernetes with Helm and health checks | Deploy, smoke flow, pod deletion and rolling restart on a local kind cluster |
| M5 | Kafka event stream, MongoDB read model, reconciliation job | Phase 2 system tests on Compose and a fresh kind install |
| M6 | Blazor demo UI | Compose profile `ui` and kind `ui.enabled`, see [Demo UI](#demo-ui). An Angular admin panel was left out of scope |
| Azure | The full system on AKS over HTTPS, Terraform and the same Helm chart | Smoke flow, browser login and transfer, exposure probes on the public host, see [Deployed on Azure](#deployed-on-azure) |

Accounts, Payments, Risk, Notifications, BankSimulator and Gateway run together.
Redis supports idempotency and Risk velocity windows; Keycloak issues JWTs.
Reporting and Reconciliation run with Phase 2 switched on (see
[Phase 2](#phase-2-event-stream-read-model-reconciliation)); the demo UI runs with Compose
profile `ui` (see [Demo UI](#demo-ui)). See [progress and agent handoff](docs/progress.md).

## Quick start

Requirements: Docker with Compose v2 or later. The Bash smoke script uses curl and
standard shell utilities; Windows users can use the PowerShell script instead.
The .NET 10 SDK is needed only to build or test from source.

```bash
docker compose --profile app up --build -d --wait
./scripts/smoke.sh
# SMOKE OK: alice=6000 bob=2500 shop=1500 trial=0 emails>=4

docker compose --profile app down
```

PowerShell: run the same Compose command, then `./scripts/smoke.ps1`, and the same
shutdown command. Both scripts use seeded synthetic users, open customer and merchant
wallets, top up 10,000 minor units, transfer 2,500, authorize a merchant payment,
capture 2,000 and refund 500. They verify balances, zero trial balance and Mailpit
delivery. Local data survives
`down`. To run infrastructure alone, use `docker compose up -d`.
Mailpit uses a persistent local database volume so a restart preserves the email
evidence used by repeated smoke runs.

Compose runs migration jobs before starting each application. Applications run as
non-root users and expose anonymous `/health/live` and `/health/ready` endpoints;
readiness checks their own database and RabbitMQ connection.

APIs validate Keycloak JWT bearer tokens with the `ledgerline-api` audience. POST
requests require `Idempotency-Key`. The local realm seeds `alice` and `bob` as
customers, `shop` as merchant, and `admin`; development passwords are `<name>_dev`.
It also seeds the k6 load users `load-customer-001` to `load-customer-200` and
`load-merchant-01` to `load-merchant-10`, with the same `<username>_dev` pattern.
Smoke scripts obtain tokens through the development-only `ledgerline-k6` client and
reuse stable idempotency keys so retained demo data can be checked repeatedly.

| What | URL | Credentials (local development only) |
|---|---|---|
| API gateway | http://localhost:8080/api | Keycloak tokens; service ports are internal |
| Keycloak | http://localhost:8081 | `admin` / `ledgerline_dev` |
| RabbitMQ management | http://localhost:15672 | `ledgerline` / `ledgerline_dev` |
| Grafana | http://localhost:3000 | anonymous |
| Mailpit | http://localhost:8025 | none |
| Demo UI (profile `ui`) | http://localhost:5100 | the realm users above, see [Demo UI](#demo-ui) |

Build and test from source:

```bash
dotnet build Ledgerline.slnx
dotnet test --solution Ledgerline.slnx --max-parallel-test-modules 1
```

## Architecture

The diagram at the top shows the core services; the Phase 2 event stream has its own diagram under
[Phase 2](#phase-2-event-stream-read-model-reconciliation). Diagram sources (HTML, light and dark) are in
[docs/diagrams](docs/diagrams).

- **Accounts and Ledger** is the only writer of money. Append-only event store,
  double-entry journal, balances as projections.
- **Payments** orchestrates top-up, transfer, merchant authorization/capture/void,
  refunds and bank compensation. Broker outages do not consume unpublished attempts.
- **Risk** evaluates limits with database serialization and Redis velocity windows.
- **Notifications** consumes events independently of SMTP and retries failed delivery.
- Services own their databases and talk only through RabbitMQ. Every outgoing message
  goes through a transactional outbox; every consumer deduplicates through an inbox.
- **Gateway** (YARP) validates Keycloak tokens, enforces route policies and rate
  limits, and forwards correlation and idempotency headers. APIs validate tokens again.
- **Web UI** (Blazor, optional) is a demo client: it logs users in with Keycloak and calls only
  the gateway, with the user's token. It holds no business rules ([Demo UI](#demo-ui)).

The Compose `rabbitmq-init` job declares `local.events`, a durable quorum queue
bound to journal-entry-posted, payment-completed and payment-failed events, and to
`reconciliation.event.reconciliation-completed.v1` on the `ledgerline.reconciliation` exchange. It retains
these events even when no business consumer is bound, so mandatory publication can complete. It does not
consume commands or replay events to other services. The queue retains local demo
history; it is not a production retention policy.

Account replication and ledger replies retain their normal mandatory routing: if
the required consumer has not started yet, the event stays in the outbox for retry.

Full design: [docs/design.md](docs/design.md). Per-service specs: [docs/specs](docs/specs).
Payment flows: [docs/specs/payments.md](docs/specs/payments.md).

## Decisions

| ADR | Decision |
|---|---|
| [0000](docs/adr/0000-verified-versions.md) | Versions and licenses, verified against official sources |
| [0001](docs/adr/0001-microservices-vs-modular-monolith.md) | Microservices, with the trade-off against a modular monolith written down |
| [0002](docs/adr/0002-messaging-library.md) | Raw RabbitMQ client, no bus library |
| [0003](docs/adr/0003-outbox-inbox.md) | Transactional outbox with a polling relay, inbox table |
| [0004](docs/adr/0004-identity-provider.md) | Keycloak |
| [0005](docs/adr/0005-compose-vs-aspire.md) | Docker Compose as the one command |
| [0006](docs/adr/0006-saga-orchestration.md) | Orchestrated saga, hand-written state machine |
| [0007](docs/adr/0007-event-sourcing-scope.md) | Event sourcing for the ledger only |
| [0008](docs/adr/0008-test-strategy.md) | Test strategy |
| [0009](docs/adr/0009-observability.md) | OpenTelemetry to Grafana LGTM |
| [0010](docs/adr/0010-scheduler.md) | Quartz.NET for reconciliation |
| [0011](docs/adr/0011-kubernetes-packaging.md) | kind, one Helm chart, dev-grade infrastructure |
| [0012](docs/adr/0012-azure-demo-deployment.md) | A short-lived AKS demo with Terraform and the same chart |

## Failure scenarios

Each scenario has deterministic integration tests that run on every push. The first
three also have a system test that kills real containers; system tests run on `main`
and nightly, and locally with `LEDGERLINE_SYSTEM_TESTS=1`. Tests that move money end
with the ledger invariant check (trial balance zero in every currency). Steps and assertions
per test: [docs/testing.md](docs/testing.md).

| Scenario | Test | Level | File |
|---|---|---|---|
| Broker down: outbox keeps messages and delivers once after recovery | `Outbox_keeps_messages_while_broker_is_down_and_delivers_after_recovery` | integration | [FailureScenarioTests.cs](tests/Ledgerline.BuildingBlocks.Messaging.IntegrationTests/FailureScenarioTests.cs) |
| Broker down: top-ups accepted during the outage complete afterwards | `Topups_accepted_during_broker_outage_complete_after_recovery` | integration | [TimeoutTests.cs](tests/Ledgerline.Payments.IntegrationTests/TimeoutTests.cs) |
| Broker down: RabbitMQ stopped under 50 top-ups and 50 transfers | `Broker_outage_loses_no_money` | system | [FailureSystemTests.cs](tests/Ledgerline.SystemTests/FailureSystemTests.cs) |
| Crash after ledger commit, before ack | `Crash_after_ledger_commit_before_ack_does_not_double_post` | integration | [CrashTests.cs](tests/Ledgerline.Accounts.IntegrationTests/CrashTests.cs) |
| Crash after saga transition commit | `Crash_after_saga_transition_commit_resumes_from_outbox` | integration | [CrashTests.cs](tests/Ledgerline.Payments.IntegrationTests/CrashTests.cs) |
| Crash after bank capture, before commit | `Crash_after_bank_capture_before_commit_does_not_capture_twice` | integration | [BankCallTests.cs](tests/Ledgerline.Payments.IntegrationTests/BankCallTests.cs) |
| Crash after publish, before the outbox row is marked processed | `Crash_after_publish_before_marking_processed_republishes_and_consumer_deduplicates` | integration | [FailureScenarioTests.cs](tests/Ledgerline.BuildingBlocks.Messaging.IntegrationTests/FailureScenarioTests.cs) |
| Payments killed with 100 top-ups in flight | `Killing_payments_mid_saga_completes_after_restart` | system | [FailureSystemTests.cs](tests/Ledgerline.SystemTests/FailureSystemTests.cs) |
| Accounts killed during 200 transfers | `Killing_accounts_mid_posting_completes_after_restart` | system | [FailureSystemTests.cs](tests/Ledgerline.SystemTests/FailureSystemTests.cs) |
| Same message delivered twice | `Same_message_delivered_twice_is_handled_once` | integration | [ConsumerTests.cs](tests/Ledgerline.BuildingBlocks.Messaging.IntegrationTests/ConsumerTests.cs) |
| Same message delivered to two consumers at once | `Same_message_delivered_concurrently_to_two_consumers_is_handled_once` | integration | [ConsumerTests.cs](tests/Ledgerline.BuildingBlocks.Messaging.IntegrationTests/ConsumerTests.cs) |
| Same operation with a new message id | `Same_operation_with_new_message_id_returns_same_reply_without_second_entry` | integration | [LedgerCommandTests.cs](tests/Ledgerline.Accounts.IntegrationTests/LedgerCommandTests.cs) |
| Duplicate and late saga replies | `Duplicate_and_late_replies_do_not_move_a_final_payment` | integration | [TransferFlowTests.cs](tests/Ledgerline.Payments.IntegrationTests/TransferFlowTests.cs) |
| Every message replayed during a mixed workload | `Replaying_every_message_changes_nothing` | system | [ReplaySystemTests.cs](tests/Ledgerline.SystemTests/ReplaySystemTests.cs) |
| 50 concurrent debits on one account | `Concurrent_debits_never_overdraw` | integration | [ConcurrencyTests.cs](tests/Ledgerline.Accounts.IntegrationTests/ConcurrencyTests.cs) |
| Opposite-direction transfers | `Opposite_direction_transfers_do_not_deadlock` | integration | [ConcurrencyTests.cs](tests/Ledgerline.Accounts.IntegrationTests/ConcurrencyTests.cs) |
| Concurrent capture and void of one payment | `Capture_and_void_race_has_exactly_one_winner` | integration | [MerchantPaymentFlowTests.cs](tests/Ledgerline.Payments.IntegrationTests/MerchantPaymentFlowTests.cs) |
| Same idempotency key sent concurrently | `Same_idempotency_key_sent_concurrently_creates_one_payment` | integration | [PaymentsApiTests.cs](tests/Ledgerline.Payments.IntegrationTests/PaymentsApiTests.cs) |
| Poison message | `Poison_message_goes_to_dead_queue_after_max_attempts` | integration | [RetryAndDeadLetterTests.cs](tests/Ledgerline.BuildingBlocks.Messaging.IntegrationTests/RetryAndDeadLetterTests.cs) |
| Bank times out after succeeding | `Bank_timeout_with_success_is_resolved_by_lookup` | integration | [BankCallTests.cs](tests/Ledgerline.Payments.IntegrationTests/BankCallTests.cs) |
| Ledger rejects after the bank captured | `Ledger_rejection_after_bank_capture_refunds_at_bank` | integration | [TopUpFlowTests.cs](tests/Ledgerline.Payments.IntegrationTests/TopUpFlowTests.cs) |
| Compensation exhausted | `Exhausted_compensation_ends_in_manual_review` | integration | [TopUpFlowTests.cs](tests/Ledgerline.Payments.IntegrationTests/TopUpFlowTests.cs) |

The table lists the main tests per scenario; the full list is in
[docs/testing.md](docs/testing.md). Load results, including the misses, are under
[Measurements](#measurements).

## Measurements

Seven k6 scenarios ran through the gateway against the Compose stack on one desktop PC:
AMD Ryzen 5 7500F (6 cores, 12 threads), 32 GB RAM, a DRAM-less 1 TB NVMe, Docker Desktop
on WSL2 with its defaults (12 CPUs, 15.5 GiB), one replica of every service, the scripts of commit
`d165fea`. The load generator ran on the same machine, so these are not capacity
numbers. Hardware, method, per-threshold tables and every miss are in
[docs/results/k6-2026-11-26.md](docs/results/k6-2026-11-26.md).

| Scenario | Load | p95 accept | p95 saga completion | Errors | Target met |
|---|---|---|---|---|---|
| Smoke | 5 users, 60 s | 30.31 ms | top-up 1.57 s, transfer 0.97 s | 0 % | Yes in 1 of 4 runs (see results) |
| Transfers, steady | 100/s offered, 13.5/s sent (k6 VU ceiling) | 252.12 ms | 30 s timeout (server side 174.9 s) | 0 % | No |
| Top-ups, steady | 50/s offered, 10.1/s sent (k6 VU ceiling) | 359.44 ms | 30 s timeout (server side 196.2 s) | 0 % | No |
| Hot account | 100/s offered, 13.5/s sent (k6 VU ceiling) | 467.57 ms | 30 s timeout (server side 218 s) | 0 % | No |
| Payment mix | 50/s offered, 13.3/s sent (k6 VU ceiling) | 624.90 ms | 30 s timeout | 0 % | No |
| Spike | 20 to 300/s | 233.43 ms | 120 s probe timeout | 0 % | No |
| Broker outage | 50/s, RabbitMQ stopped 30 s, all accepted | 119.7 ms | 150 s probe timeout; recovery at least 148 s against 60 s | 0 % | Acceptance yes, recovery no |

What held in every run: no lost or duplicated money (trial balance 0 in every currency),
no payment in `ManualReview`, every outbox row relayed, and every accepted
payment reached a final state once the backlog drained. What missed: latency and
throughput. The stack completed about 2 to 6 sagas per second during the load, and k6 could send only
10 to 13.5 per second of the 50 to 100 offered because every VU was waiting on a slow
saga. Three measured reasons: the disk behind Docker Desktop stalls for about 17 s every
55 to 90 s under the fsync load of commits and broker confirms; the outbox relay
publishes and confirms one message at a time, so Payments' outbox lag p95 reached 61 to
96 s; and k6's 100 ms status polling (about 1 300 to 2 000 requests per second) ran on
the same CPU. The same transfer as one local transaction, without the broker, ran at 472
to 1 032 per second with a p95 of 23.72 to 67.09 ms. The hot-account result and the
decision not to shard are in [ADR 0007](docs/adr/0007-event-sourcing-scope.md).

The provisioned Grafana dashboard during the top-up load run. Panels hold only about the first
40 s of the load because the OpenTelemetry collector in the dev telemetry container
ran out of memory (see the results page):

![Ledgerline Grafana dashboard during the topup-steady run](docs/results/img/dashboard.png)

One top-up traced from the HTTP request through the outbox and RabbitMQ across six
services (gateway, Payments, Risk, BankSimulator, Accounts, Notifications); database
spans are filtered out:

![Tempo trace of one top-up](docs/results/img/trace-topup.png)

## Run on Kubernetes

The same system runs on a local [kind](https://kind.sigs.k8s.io/) cluster, packaged as one umbrella Helm chart
(`deploy/helm/ledgerline`). You need Docker, kind, Helm 4 and kubectl (install steps in
[docs/kubernetes.md](docs/kubernetes.md)). Stop the Compose stack first: both use host ports 8080, 8081, 3000 and 8025
(and 5100 for the demo UI).

```bash
./scripts/kind-up.sh                       # create the cluster "ledgerline"
./scripts/kind-deploy.sh                   # build and load the images, install the chart, wait until ready
./scripts/smoke.sh http://localhost:8080   # the same smoke flow as on Compose
```

PowerShell has twins for each script: `kind-up.ps1`, `kind-deploy.ps1`, `smoke.ps1` and `kind-down.ps1`. The
resilience proof is `./scripts/kind-resilience.sh`: it deletes Payments and Accounts pods and then does a rolling
restart of Payments during a k6 workload, and it passes only when no payment is stuck and the trial balance is zero.
The `kind` job in [ci.yml](.github/workflows/ci.yml) runs the deploy, the smoke flow and the resilience proof on every
push to `main`.

The demo UI is off by default on kind as well. `./scripts/kind-deploy.sh --set ui.enabled=true` also builds and loads
its image and deploys it as a NodePort that the cluster maps to http://localhost:5100. A cluster created before that
mapping existed must be created again (`./scripts/kind-down.sh && ./scripts/kind-up.sh`).

Every service has the same startup, liveness and readiness probes, and drains in-flight messages on shutdown; the
settings are in [docs/kubernetes.md](docs/kubernetes.md#health-probes-and-shutdown). Readiness checks only the
service's own dependencies, never another service. Migrations are not run by the services: a Helm hook Job per database runs the service image's `migrate` command, and a
first install runs in two passes so that PostgreSQL exists before the first migration (explained in
[docs/kubernetes.md](docs/kubernetes.md)).

The infrastructure is dev-grade on purpose (ADR 0011). Limits:

- One single-node kind cluster, one replica of PostgreSQL, RabbitMQ, Redis, Keycloak and the telemetry container: no
  high availability, no operators.
- Only PostgreSQL and RabbitMQ keep their data on a volume. Redis, Mailpit and the telemetry data are in `emptyDir`
  volumes and are lost when their pod is replaced; telemetry is disposable.
- Credentials are dev values committed in `values.yaml` and rendered as plain Kubernetes Secrets. A real deployment
  would use an external secret store.
- No ingress controller and no TLS. The gateway is a NodePort mapped to `localhost:8080`, and it stays the only public
  entry for the API. Keycloak runs in dev mode on `localhost:8081`.
- The application images are tagged `:local` and loaded into the node, not pulled from a registry.

The production path is CloudNativePG, the RabbitMQ Cluster Operator and a managed Redis or Valkey, an external
secret store and an ingress with TLS; the reasoning is in [ADR 0011](docs/adr/0011-kubernetes-packaging.md). Details of the cluster, the two-pass deploy
and the resilience checks are in [docs/kubernetes.md](docs/kubernetes.md).

## Deployed on Azure

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/diagrams/architecture-azure-dark.svg">
  <img src="docs/diagrams/architecture-azure.svg" alt="Ledgerline on Azure: a browser reaches one HTTPS host on an Azure load balancer; Traefik, with a Let's Encrypt certificate from cert-manager, sends / to the web UI, /api to the gateway and only the ledgerline realm to Keycloak; nine .NET services and their databases run on Azure Disks in a one-node AKS cluster and pull images from Azure Container Registry, all created by Terraform.">
</picture>

On 2026-12-11 the full system (core services, Phase 2 and the demo UI) ran on a one-node Azure Kubernetes Service
cluster over HTTPS. Terraform created the registry and the cluster, and the same Helm chart installed the stack with
one extra values file. Traefik and cert-manager served one host with a Let's Encrypt certificate: the UI at `/`, the
gateway at `/api`, and only the application realm of Keycloak. The smoke flow passed against the public URL, a browser
login and transfer worked end to end, and no probe reached Keycloak's master realm or admin console. The cluster was
stopped after the checks. Commands, checks and evidence are in [docs/azure.md](docs/azure.md), and the decision is in
[ADR 0012](docs/adr/0012-azure-demo-deployment.md).

![A transfer in the demo UI on the AKS deployment, status Completed](docs/results/azure/12-transfer-completed.jpg)

## Phase 2: event stream, read model, reconciliation

Phase 2 is additive and off by default: `docker compose --profile app up` and a plain `kind-deploy` start the system
above without Kafka, MongoDB, Reporting or Reconciliation.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/diagrams/architecture-phase2-dark.svg">
  <img src="docs/diagrams/architecture-phase2.svg" alt="Ledgerline Phase 2: Accounts and Ledger and Payments publish events to Kafka; Reporting projects them into MongoDB read models, and Reconciliation stages them, compares them with the BankSimulator settlement file, and publishes the result on RabbitMQ for Payments and email.">
</picture>

- **Kafka is the replayable history, not a second bus.** With Phase 2 on, Accounts and Payments also publish their
  events to Kafka through the same transactional outbox (a second transport, `Messaging:Kafka:Enabled`). Commands and
  saga replies stay on RabbitMQ. Topics keep every record (`retention.ms=-1`).
- **Reporting** projects the stream into MongoDB read models: account statements, payment timelines and merchant daily
  totals, served under `/api/reporting/...` ([spec](docs/specs/reporting.md)). This is CQRS: writes stay in each
  service's PostgreSQL, reads that span time ranges come from documents shaped for the query. The cost is eventual
  consistency (a statement can be seconds behind) and a second datastore. At today's data volume a PostgreSQL view
  would also work; the read model is built the way it has to be once statements span large histories.
- **Deduplication window of the daily totals.** Counters cannot be upserted by replacement, so each merchant-day
  document remembers the IDs of the messages it applied, capped to the last 1 000 (`appliedMessageIds`). A redelivery
  older than that window would be counted twice. Kafka redelivery windows are far shorter, so the cap is a stated
  trade-off of bounded document size against an unbounded ID list.
- **Reconciliation** compares, once per day, three independent records of external money movement for the previous
  UTC day: the bank's settlement file, the completed and compensated top-ups of Payments, and the ledger lines on the
  bank clearing account ([spec](docs/specs/reconciliation.md)). It stages both Kafka topics in its own PostgreSQL
  database, runs as a Quartz.NET job at 00:30 UTC (clustered job store, a Redis lock and a unique business date against
  a double run), records mismatches and publishes the result on RabbitMQ: Payments stamps the matched payments, and
  Notifications mails each mismatch to the operations address. It never corrects anything; corrections are a human
  decision. Admins can start a run with `POST /api/reconciliation/runs`. A Kubernetes CronJob would be a valid
  production alternative to Quartz; Quartz was chosen because it runs the same under Compose and inside the code the
  tests reach ([ADR 0010](docs/adr/0010-scheduler.md)).

Start Phase 2 on Compose:

```bash
docker compose -f compose.yaml -f compose.phase2.yaml --profile app --profile phase2 up --build -d --wait
./scripts/smoke.sh
docker compose -f compose.yaml -f compose.phase2.yaml --profile app --profile phase2 down
```

`compose.phase2.yaml` turns Kafka publishing on for Accounts and Payments and sets the operations address
(`operations@ledgerline.test`, visible in Mailpit). On kind, deploy Phase 2 on a fresh cluster:

```bash
./scripts/kind-up.sh
./scripts/kind-deploy.sh --set phase2.enabled=true
```

Switching Phase 2 on by upgrading a running default release is not supported; [docs/kubernetes.md](docs/kubernetes.md)
explains why. Phase 2 also needs a PostgreSQL data directory initialised by this version of
`deploy/compose/postgres/init-databases.sql`, which runs only on an empty data directory and creates the
`reconciliation` login and database. With an older volume, use a fresh Compose project
(`docker compose -p <new-name> ...`) or a fresh kind cluster (`./scripts/kind-down.sh && ./scripts/kind-up.sh`), or
create the role and database once by hand:
`CREATE USER reconciliation WITH PASSWORD 'reconciliation_dev'; CREATE DATABASE reconciliation_db OWNER reconciliation;`. The system tests `Read_model_catches_up_and_matches_ledger_after_workload` and
`Reconciliation_of_today_is_clean_after_workload_and_flags_a_tampered_row`
([Phase2SystemTests.cs](tests/Ledgerline.SystemTests/Phase2SystemTests.cs)) run on their own Compose project with this
stack shape: the first checks that every statement catches up with the ledger balance after a workload, the second
drops one capture from today's settlement file and checks that the run flags exactly that top-up, stamps the others
as reconciled and mails the mismatch.

## Demo UI

A thin Blazor web app (`src/Web/Ledgerline.Web`, interactive Server rendering) lets a reviewer click through the flows
instead of calling the API with curl. It is a demo client with no business rules: validation, money rules, roles and
idempotency stay in the services, and the UI shows what the API answers. Hiding the admin menu from non-admins is
cosmetic; the gateway and the services enforce the roles.

Start it next to the system with Compose profile `ui`, then open http://localhost:5100:

```bash
docker compose --profile app --profile ui up --build -d --wait
docker compose --profile app --profile ui down   # stop it later; without --profile ui the UI keeps running
```

The realm seeds four demo users: `alice` and `bob` (customers), `shop` (merchant) and `admin` (admin). Their
development passwords are in `deploy/compose/keycloak/ledgerline-realm.json`.

### Login and token flow

Login is OpenID Connect against Keycloak ([ADR 0004](docs/adr/0004-identity-provider.md)): the public client
`ledgerline-web`, authorization code with PKCE, no client secret. The browser keeps an encrypted, HttpOnly session
cookie that also carries the access, refresh and ID tokens, so the server can re-seed its store from it after a restart;
page scripts never see a token. The Blazor server keeps the tokens in a server-side store, refreshes them,
and calls the gateway with the user's bearer token. It never calls a service directly.

```mermaid
sequenceDiagram
    participant B as Browser
    participant W as Blazor server
    participant K as Keycloak
    participant G as Gateway
    B->>W: open a page, no session yet
    W->>K: authorization request with a PKCE challenge
    W-->>B: redirect to the Keycloak login page
    B->>K: user name and password
    K-->>B: authorization code, posted back to localhost:5100
    B->>W: authorization code
    W->>K: code and PKCE verifier for tokens
    W->>W: keep the tokens in the token store
    W-->>B: page and session cookie
    B->>W: user action over the Blazor circuit
    W->>G: API call with Bearer token (Idempotency-Key on writes)
    G-->>W: API answer, shown as it is
```

The browser reaches Keycloak at `localhost:8081`, which is also the issuer in every token. Inside Compose and kind the
server reads the discovery document, the signing keys and the tokens through the internal address `keycloak:8081`
(`Auth__MetadataAddress`), the same split the services use. Every POST that needs one gets a fresh `Idempotency-Key` per
user action, and a retry of that action reuses it.

### Pages by role

| Page | Path | Role | What it does |
|---|---|---|---|
| Wallets | `/wallets` | any signed-in user | Lists your wallets and opens a customer or merchant wallet |
| Top up | `/topup` | customer | Tops up a wallet from a test card (`tok_ok` is approved) |
| Transfer | `/transfer` | customer | Moves money between two wallets |
| Pay | `/pay` | customer | Pays a merchant wallet; a payment link fills in the merchant |
| Payment | `/payments/{id}` | any signed-in user; Payments decides who may see a payment | Status, amounts, refunds and the saga timeline |
| Statement | `/statement` | any signed-in user | Ledger lines of one of your wallets |
| Notifications | `/notifications` | any signed-in user | Your own notifications |
| Merchant payments | `/merchant/payments` | merchant | Payment links; capture in full or in part, void and refund |
| Risk rules | `/admin/risk-rules` | admin | Lists and edits the risk rules |
| Accounts | `/admin/accounts` | admin | Looks up any account, freezes and unfreezes it, shows the trial balance |
| Reconciliation | `/admin/reconciliation` | admin | Starts a run and lists runs and mismatches; needs [Phase 2](#phase-2-event-stream-read-model-reconciliation), otherwise the gateway answers `503` |

### 60-second demo script

Log in as `alice`, top up, pay `shop`, log in as `shop`, capture, refund. The merchant wallet has to exist before
`alice` can pay it, so `shop` opens it first:

1. Open http://localhost:5100 and log in as `shop`. On **Wallets**, open a **Merchant wallet** in TRY. Open
   **Merchant payments** and copy the payment link. Log out.
2. Open the payment link and log in as `alice`. On **Wallets**, open a **Customer wallet** in TRY if she has none.
3. On **Top up**, top up 100.00 with the test card `tok_ok` and wait for `Completed`.
4. Open the payment link again. The merchant wallet is filled in; pay 40.00 and wait for `Authorized`. Log out.
5. Log in as `shop`. On **Merchant payments**, press **Capture full** on the new payment, then refund 10.00 of it.
6. Open the payment from its id to see its saga timeline step by step, and the refund below it.

![Wallets page of a customer with a balance](docs/results/img/ui-wallets.png)

![Merchant payments page with a payment link and capture and refund actions](docs/results/img/ui-merchant-payments.png)

![Payment detail page with the saga timeline](docs/results/img/ui-payment-timeline.png)

![Admin risk rules page](docs/results/img/ui-admin-risk-rules.png)

On kind the UI is off by default; `./scripts/kind-deploy.sh --set ui.enabled=true` builds, loads and deploys it on
the same port 5100 ([docs/kubernetes.md](docs/kubernetes.md)). Limits of this demo setup: it runs one replica, because
the session tokens live in the memory of that one process; it serves plain HTTP on localhost; and its data protection
keys live inside the container, so a new container (a rebuild or a replaced pod) ends every session and users log in
again. Over plain HTTP on localhost the session cookie is not marked Secure, and browsers send a `localhost` cookie to
every port on `localhost`; that is acceptable for a local demo only.

## Security scans in CI

The `security` and `images` jobs in [ci.yml](.github/workflows/ci.yml) and the
[codeql.yml](.github/workflows/codeql.yml) workflow run these scans:

| Scan | Covers | Runs |
|---|---|---|
| Dependency review (`actions/dependency-review-action`) | Dependencies added or changed in a pull request: known vulnerabilities and licenses | Pull requests |
| Vulnerable NuGet packages (`dotnet list package --vulnerable --include-transitive`) | Direct and transitive packages of the whole solution; any hit fails the job | Push to `main`, pull requests, nightly |
| Secret scan (gitleaks, [.gitleaks.toml](.gitleaks.toml)) | Committed secrets: the pull request's commits on pull requests, the pushed commits on push, the full git history on the nightly run | Push to `main`, pull requests, nightly |
| Static analysis (CodeQL, C#) | Code-level vulnerabilities in the source, using a manual build | Push to `main`, pull requests |
| Image scan (Trivy) | Fixed HIGH and CRITICAL vulnerabilities in the eight service images and the web UI image | Push to `main` |

On a private repository, dependency review and the CodeQL result upload need GitHub
Advanced Security. The scans are meant to run unchanged once the repository is public.

## When would I build this as a monolith?

Microservices here are a deliberate choice, so that the distributed-systems patterns (outbox and inbox, sagas,
idempotent consumers, independent deployment) are real rather than simulated. For a small team and this load a modular
monolith is the simpler option. The trade-off, the cost table and the order in which a monolith would be split are in
[docs/when-monolith.md](docs/when-monolith.md).

## What I would do differently in production

- Publish the outbox in batches with pipelined publisher confirms. The relay confirms one message at a time, and
  under load Payments' outbox lag reached a p95 of 61 to 96 s ([Measurements](#measurements)).
- Use a maintained messaging library instead of a hand-rolled layer (ADR 0002).
- Separate database instances per service, managed or run by operators (ADR 0011).
- A hardened identity provider setup instead of Keycloak dev mode (ADR 0004).
- An external secret store.
- Distributed rate limiting at the gateway.
- A Kafka cluster with replicated topics instead of one broker with replication factor 1, and a MongoDB replica set
  with authentication instead of one unauthenticated node.
- For the UI: HTTPS, a shared data protection key store and a shared session token store, so it
  survives restarts and can run more than one replica.

## Repository layout

```
docs/         design, specs, ADRs, testing, plan
src/          BuildingBlocks, Contracts, Services, Gateway, Web (Blazor demo UI)
tests/        unit, integration, architecture, system tests; k6 scripts
deploy/       Compose support files; Helm chart; Azure Terraform and values
```

## Implementation plan

[docs/plan.md](docs/plan.md): six milestones, small test-first tasks, each with the
command that proves it is done.

## License

MIT, see [LICENSE](LICENSE).
