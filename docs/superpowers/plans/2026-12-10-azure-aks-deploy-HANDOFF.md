# Handoff — Azure AKS demo deployment, INFRA/DEPLOY (execution prompt)

> Paste this whole file as the first message to the executing (orchestrator) agent. Attach:
> - `docs/superpowers/plans/2026-12-10-azure-aks-deploy.md` (the plan);
> - `docs/kubernetes.md` (the kind deploy, two-pass install, Phase 2, Demo UI and Keycloak issuer sections);
> - `deploy/helm/ledgerline/values.yaml` and `scripts/kind-deploy.sh` (the patterns this run extends).
>
> Tag the `superpowers:executing-plans` skill. Execution runs **inline (Native)**: you implement every task yourself, then one fresh whole-branch reviewer checks the branch (§3).

---

You are the **orchestrator and implementer** (Claude **Opus 5.5**, medium), executing an approved implementation plan in **Ledgerline**, a .NET 10 microservices portfolio repo (9 services, gateway, Blazor UI, Postgres, RabbitMQ, Redis, Keycloak, Kafka, MongoDB, Grafana LGTM, Mailpit) with a working Helm chart for kind. Repo root: `C:\Users\kubicix\Desktop\microservices`. All commands run from the repo root in **Git Bash** (the repo's scripts are bash). OS: Windows 11. Terraform v1.17.2, Helm v4.3.2, kubectl v1.36.1, az CLI 2.94.0 and Docker 29.9.2 are installed; `az login` is done on subscription "Azure subscription 1".

Nothing needs designing. The owner and the planning agent decided everything on 2026-12-10. The decisions are in the plan's header, its Global Constraints and Review Focus, and in §0 below. Handing you this plan is the owner's approval of it.

Your job:
1. Execute **Tasks 1 → 6** faithfully, with a local checkpoint commit after each task.
2. Verify everything (§6).
3. Squash into two commits (§5).
4. Report (§8).

Where the plan and the codebase disagree on a detail (template helper name, values key, line number), **the codebase wins**. Record each adaptation as a ledger `Ruling:` line. Two things never change: the chart's **default** render stays unchanged (every existing assertion passes untouched, so the kind path keeps working), and nothing secret is committed.

## 0. What this work is (so every reviewer understands the why)

- **Goal:** deploy the full Ledgerline stack (Phase 2 + demo UI) to a short-lived Azure cluster over HTTPS, collect evidence (screenshots, command output, docs, an ADR) into the repo as portfolio proof, then destroy everything. The owner wants to try it hands-on and keep the evidence. Cost matters little: the cluster lives a few days at most.
- **Budget:** Azure free account, about $195 of the $200 / 30-day credit left. The cluster is deleted after the owner approves the evidence.
- **Decisions — final, do not reopen:**
  - **AKS + the existing Helm chart + Terraform.** The chart already runs the whole stack on kind, so the app side only needs a values file. "Kubernetes in the cloud via Terraform and Helm, cleanly destroyed" is the strongest evidence.
  - **One node, `Standard_D4as_v5` (4 vCPU, 16 GiB).** The subscription has a 4-vCPU regional quota in `westeurope`, and free trials cannot raise it. D-series is not credit-throttled; B-series could starve the startup (Keycloak imports 214 users, plus Kafka, LGTM and nine .NET services) and trip probes. Fallbacks, in order: `Standard_B4ms`, `Standard_B4as_v2`.
  - **One public HTTPS host**, `<label>.westeurope.cloudapp.azure.com` (Azure DNS label on the ingress LoadBalancer). Path routing: `/` → web, `/api` → gateway, `/realms/ledgerline` and `/resources` → Keycloak. Grafana and Mailpit stay private (`kubectl port-forward`).
  - **TLS is required.** The reason is browser cookies, not Keycloak. The realm already has `"sslRequired": "none"`. But the web app's OIDC correlation and nonce cookies are `SameSite=None`, which browsers accept only with `Secure`. That works on `localhost` and breaks on public HTTP.
  - **Traefik as the ingress controller** (pinned Helm chart) **+ cert-manager + Let's Encrypt** (HTTP-01). The community ingress-nginx project is retired, so it is not used.
  - **Keycloak issuer model stays as in kind:** `KC_HOSTNAME` is the public URL, `KC_HOSTNAME_BACKCHANNEL_DYNAMIC=true`, and services keep `Auth__Authority=http://keycloak:8081/realms/ledgerline` in-cluster. The issuer in the discovery document equals the token `iss` (see `docs/kubernetes.md`, "Keycloak and the token issuer"). Only the web app's `Auth__Authority` changes to the public URL.
  - **Realm redirect URIs are rewritten at render time** (Helm `replace` of `http://localhost:5100` with `infra.keycloak.webBaseUrl`). The realm JSON files themselves are not edited, because `scripts/sync-helm-files.sh` and the render test check that the chart copy matches `deploy/compose/keycloak/ledgerline-realm.json`.
  - **Terraform state is local, gitignored.** No remote backend: this is a one-off and gets destroyed.
  - **Scripts are bash only.** No PowerShell twin for this one-off.
- **Rejected alternatives — do not reintroduce:**
  - Azure Container Apps: Kafka and RabbitMQ consumers can't scale to zero, Postgres/Kafka/Mongo on Azure Files risk corruption, and managed replacements (Event Hubs Standard, Cosmos DB for MongoDB, Postgres Flexible) would take days of config work.
  - VM + `docker compose`: faster, but weaker evidence. The owner chose AKS.
  - Managed Azure databases or brokers: out of scope. The in-cluster, dev-grade infra from the chart is accepted.
  - ingress-nginx, or the AKS application-routing add-on.
  - Plain HTTP (breaks the UI login).
- **Out of scope:** the open Dependabot PRs (kubicix/ledgerline#27, #28, #29, #35, #36, #37). Do not act on, block on, or re-raise them. Same for HA, autoscaling and CI for Terraform.
- **No EF migrations in this run.** No .NET source changes at all: if a task seems to need one, stop (§7).

## 1. Read first, in this order

1. The plan: header, Global Constraints and Review Focus in full before Task 1. Then one task at a time.
2. `docs/kubernetes.md`: "Two passes on a first install", "Phase 2", "Demo UI", "Keycloak and the token issuer", "Check the deploy".
3. House rules: the repo has no CLAUDE.md or AGENTS.md. The rules that apply are in this file (§4, §5, §7).
4. Code to know before touching it:
   - **Task 1:** `deploy/helm/ledgerline/values.yaml` (services.web, infra.keycloak, infra.kafka); `templates/infra/keycloak.yaml` (realm ConfigMap and env list); `templates/infra/kafka.yaml` (the hard-coded `KAFKA_LOG_DIRS`); `templates/service/service.yaml` and `_helpers.tpl` (the `ledgerline.services`, `ledgerline.labels` and `ui`/`phase2` filtering patterns to copy); `tests/render_test.sh` (its helpers `split_docs`, `find_doc`, `block`, `fail` and how it renders variants).
   - **Task 3:** `scripts/kind-deploy.sh` (the two-pass logic, the `helm list` presence check and `--reset-values`, copied as-is); `compose.yaml` profiles `app`, `phase2`, `ui` and the image names `ledgerline-<name>:local`; `scripts/smoke.sh` (arguments, `MAILPIT_URL`, the final `SMOKE OK:` line).
   - **Task 4:** `src/Services/Reporting/Ledgerline.Reporting/Features/StatementEndpoint.cs` (`GET /accounts/{accountId}/statement`, reached as `/api/reporting/accounts/{id}/statement`).

## 2. Current repo state (2026-12-10)

- Branch `main`, HEAD `11a84cf` (merge of kubicix/ledgerline#38), equal to `origin/main`.
- Untracked: `.playwright-mcp/`, `.superpowers/`, `screenshots/`, `docs/plan-M4-HANDOFF.md`, `docs/plan-M5A-HANDOFF.md`, `docs/plan-M5B-HANDOFF.md`, `docs/plan-M6-HANDOFF.md`, and `docs/superpowers/` (this plan and handoff). Commit **only** the plan and this handoff in the first checkpoint. Leave the other untracked items alone: they are the owner's.
- No migrations in this run.
- **Docker Desktop was down** when this handoff was written. Check `docker ps` right before Task 3's build and Task 4. If it is down, raise a `user_action`. Never reuse an earlier "Docker is down".
- Tests: this run changes no .NET code, so the .NET suite (~11 min) is **not** run. The gate is `deploy/helm/ledgerline/tests/render_test.sh` (CI runs it too), and it must print `RENDER OK` before and after.
- Other branches: many old milestone branches and the open Dependabot PRs. Never touch or merge them.
- Nothing is implemented yet. Start at Task 1, Step 0.

## 3. How to execute

- Engine: `superpowers:executing-plans`, inline. You implement each task, run its verification, and make a checkpoint commit.
- After Task 3, before going live, dispatch **one whole-branch reviewer** on the code (Tasks 1–3). Give it Review Focus verbatim, every `Ruling:` line, and §0 and §4 of this file. Doing this before Task 4 catches a security miss before anything is internet-facing.
- After that review is clean, dispatch the **one-time Fable audit** on the same diff (★ tasks below: public exposure of Keycloak, secret handling). Only then run Task 4.
- Tasks 5–6 are docs and teardown. You review them yourself against §6.

### 3.1 Models and effort

| Role | Model / effort | How |
|---|---|---|
| Orchestrator + implementer (all tasks) | Opus 5.5 / `medium` | this session |
| Whole-branch reviewer (after Task 3) | Opus 5.5 / `medium` | Agent tool, `model: "opus"`, `effort: "medium"` |
| One-time critical audit (★ Tasks 1, 3) | Fable 5.2 / `medium` | Agent tool, `model: "fable"`, `effort: "medium"`, once, after the Opus review is clean |
| Fixer, simple (lint, typo, assertion wording) | yourself, or `sonnet` / `low` | inline preferred |
| Fixer, standard | yourself (Opus medium) | inline |
| Fixer, escalation (same failure after 2 genuine fix rounds) | Fable 5.2 / `medium` | Agent tool; ledger `Ruling: escalated to fable …` |

This section is the explicit authorization to set `model` and `effort` on those Agent dispatches.

### 3.2 Implementer per task

| Task | Implementer | Effort | Why |
|---|---|---|---|
| 1 ★ Chart: ingress, public URL, Kafka log dir | orchestrator (Opus 5.5) | medium | Helm templating plus bash render tests. Decides what Keycloak paths are public. |
| 2 Terraform | orchestrator (Opus 5.5) | medium | Standard azurerm resources, validated offline. |
| 3 ★ Azure values + deploy script | orchestrator (Opus 5.5) | medium | Secret generation, public host wiring, two-pass install. |
| 4 Provision, deploy, verify live | orchestrator (Opus 5.5) | medium | Live debugging. Needs owner actions (§5b). |
| 5 Docs and evidence | orchestrator (Opus 5.5) | medium | Docs from real evidence only. |
| 6 Teardown and PR | orchestrator (Opus 5.5) | medium | Destroy, verify, push only with owner's OK. |

### 3.3 Dispatch mechanics

Serial, in plan order. No parallel tasks: Task 3 consumes Task 1's values and Task 2's outputs, and Task 4 needs everything. Reviewer briefs contain `git diff <BASE_SHA>..HEAD`, the plan, Review Focus, §0, §4 and the ledger `Ruling:` lines.

### 3.4 Review findings and fixes

A finding counts only if it cites the plan, a §0 decision, a §4 trap, Review Focus, or a failing check. Findings that re-litigate §0 (for example "use Container Apps" or "use ingress-nginx") are rejected and ledgered. At most 5 fix rounds per review.

### 3.5 Files that span tasks

| File | Tasks |
|---|---|
| `deploy/helm/ledgerline/values.yaml` | 1 (new keys), 3 (consumed by `values-azure.yaml`) |
| `.gitignore` | 2 (Terraform and `.secrets` lines) |
| `docs/azure.md` | 5 (written), 6 (teardown result appended) |
| `docs/results/azure/` | 4 (evidence saved), 5 (linked), 6 (teardown output) |

## 4. Known traps

1. **`lost+found` on Azure Disk.** A fresh disk has `lost+found` at the mount root. Kafka's log dir is the mount root today (`/var/lib/kafka/data`), so Azure uses `/var/lib/kafka/data/logs` via the new `infra.kafka.logDirs` value. Postgres 18 (versioned subdir), RabbitMQ (`mnesia/`) and MongoDB are fine as they are. No PVC sets `storageClassName`, so AKS's default `managed-csi` applies.
2. **Helm values files are not templated.** `values-azure.yaml` must contain no `${...}`. Every host-dependent value goes through `--set` in the script. Values maps deep-merge, so `values-azure.yaml` sets only the keys it changes.
3. **`/realms/master` and `/admin` must not reach Keycloak.** With `/` as a Prefix route to the web app, they fall through to Blazor, so expect "not Keycloak", not a 404. The Keycloak admin password is still generated randomly (never `ledgerline_dev`), stored in gitignored `deploy/azure/.secrets/keycloak-admin`, and never printed into evidence.
4. **Forwarded headers.** Behind Traefik's TLS termination, the web app would build an `http://` redirect URI unless `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true` is set (ASP.NET Core then trusts any proxy, which is fine inside the cluster). Keycloak needs `KC_PROXY_HEADERS=xforwarded`.
5. **Phase 2 must be a fresh install.** Turning `phase2.enabled` on by upgrading a running non-Phase-2 release times out (hooks run before the Kafka and Secret they wait for). The first install here is Phase 2 from the start, which is fine. If you ever `helm uninstall`, the Postgres PVC survives and `init-databases.sql` won't run again: delete the PVCs too, or recreate the cluster.
6. **Two-pass install.** Copy `kind-deploy.sh`'s logic exactly: presence via `helm list` (an error must abort, never be read as "absent"), an infra-only pass only when the release is absent, and the full pass with `--reset-values`. Both passes get `-f values-azure.yaml` and the full `--set` list.
7. **Azure LoadBalancer health probe.** The Traefik Service uses `externalTrafficPolicy: Local`, so Azure probes the health check node port. Without it the default HTTP probe on `/` can mark the backend down and the site is unreachable.
8. **Let's Encrypt.** HTTP-01 needs port 80 reachable through Traefik and DNS resolving the label. Check `nslookup <fqdn>` before blaming cert-manager. If issuance fails twice, switch the ClusterIssuer to the ACME **staging** server to debug, then back. Don't loop on production (rate limits).
9. **Quota and capacity.** 4 regional vCPUs total, so one 4-vCPU node only: no second pool, no surge node. If AKS upgrade or surge settings would need extra vCPUs, keep the defaults that don't. If the size is refused for capacity, re-plan with the next fallback and ledger a `Ruling:`.
10. **Resource providers.** Free subscriptions may lack `Microsoft.ContainerService` and `Microsoft.ContainerRegistry` registration. Register them first (`az provider register --namespace … --wait`).
11. **Git Bash path mangling.** Arguments starting with `/` (for example `--scope /subscriptions/...`, or `kubectl exec ... -- ls /var/lib`) get rewritten. Prefix such commands with `MSYS_NO_PATHCONV=1`.
12. **Unique image tags.** Tag `<short sha>-<yyyymmddHHMM>`, so `IfNotPresent` never runs a stale image. Build on this amd64 machine: the node is amd64 too.
13. **`*.sh` files are LF** (`.gitattributes`). Keep the new script LF and executable (`git update-index --chmod=+x scripts/azure-deploy.sh`).
14. **Evidence must not leak secrets.** No admin password, no access tokens and no `kubeconfig` in `docs/results/azure/` or screenshots. Redact `Authorization:` headers. The demo realm users' passwords are dev values already public in the repo, so showing the demo login is fine.
15. **Cost.** Roughly $0.25–0.35/hour all-in. Don't leave the cluster up waiting. Teardown happens only after the owner approves the evidence (§7).
16. **Disk hygiene (owner rule).** After pushing images, prune the local build cache (`docker builder prune -f`) and dangling images. Earlier milestones left ~230 GB.
17. **Showcase screenshots (owner rule).** Save key-moment screenshots (login, transfer, Grafana trace, `kubectl get pods`, certificate, Cost Management) as you go, under `docs/results/azure/`.

## 5. Git workflow for this run

- Branch: `git switch -c deploy/azure-aks main`, then `git rev-parse --short main` must print `11a84cf`. That is **BASE_SHA**.
- First checkpoint: `git add docs/superpowers/plans/2026-12-10-azure-aks-deploy.md docs/superpowers/plans/2026-12-10-azure-aks-deploy-HANDOFF.md`, then commit `docs: plan and handoff for the Azure AKS demo deployment`.
- After each task: a checkpoint commit with the task's exact files only, using the plan's commit message. Allowed without asking. Conventional Commits, English. **No `Co-Authored-By` or other trailer** (the repo's `main` history has none).
- Forbidden: push before the owner says so, `reset --hard`, rebase or merge, branch deletion, `--amend`, `--no-verify`, `git add -A` / `git add .`.
- **Squash at the end into two commits** (two phases: the deployable code, then the evidence). Do it after Task 6's teardown is verified and `render_test.sh` is green:
  1. `git status` is clean.
  2. `git reset --soft <BASE_SHA>`.
  3. Stage the code files (chart, terraform, values, issuer, script, `.gitignore`) plus the plan and handoff, and commit them as `feat(azure): deploy the full stack to AKS with Terraform and Helm`, with a real body.
  4. Stage the docs (`docs/azure.md`, ADR 0012, `docs/results/azure/`, README) and commit them as `docs: Azure AKS deployment evidence and teardown`.
  5. `git diff --stat BASE_SHA..HEAD` shows only this plan's files.

  Ledger `Final: squash → <sha1>, <sha2>`. If anything is red, don't squash: leave the checkpoints and report.
- Push and PR: only after the owner confirms in chat. Then `git push -u origin deploy/azure-aks` and open a PR into `main` whose body ends with the Claude Code generated line. Pushing a branch does not deploy anything; merging to `main` runs CI only.

## 5b. Progress reporting (the plan-progress mod)

The owner's `plan-progress` mod draws the live band **only from the ledger** `.superpowers/sdd/2026-12-10-azure-aks-deploy/progress.md` and the task briefs. Progress is shown there: no manual ✅/⏳/⬜ checklist anywhere in the run.

- Start each task with superpowers `task-start` / `task-brief`. The band and the "approve after each task" pause watch those calls.
- Ledger line formats, exactly:
  - `Task N: complete (commits a..b, review clean)`
  - `Task N: Ruling: <what> — cost if wrong: <x>`
  - `Task N: fix round R/5 (<model>/<effort>: <finding>)`
  - `Task N: implementer opus/medium`
  - `Final: review (…)` / `Final: fix wave (K)` / `Final: review clean`
  - `Final: squash → <sha>`
- If a call is refused with `plan-progress: … on hold`, end the turn and wait: one short line, no checklist.
- Owner actions go through `mcp__plan-progress__user_action` (load it with ToolSearch): `text` with the commands verbatim, plus `task`. Send `clear: true` when the owner confirms ("Yaptım: …"). Say it once in chat too, in Turkish. Expected owner actions in this run:
  - Docker Desktop'ı başlat (if `docker ps` fails).
  - **Before `terraform apply`:** confirm cloud spend starts ("Onay: terraform apply").
  - `LETSENCRYPT_EMAIL` for the ACME account. Ask for it, pass it as an env var only, never write it to a file.
  - Browser check, Task 4 Step 5: the owner logs in at `https://<fqdn>` with a demo user, makes a transfer and confirms. You may take screenshots.
  - **Before `terraform destroy`:** the owner confirms the evidence is enough ("Onay: destroy").
  - Before push/PR: the owner confirms.

## 6. Definition of done

1. Tasks 1–6 are complete, with ledger lines.
2. `./deploy/helm/ledgerline/tests/render_test.sh` prints `RENDER OK` at BASE_SHA and at the end. The new assertions exist: the ingress paths, no `/realms/master` or `/admin` path, the realm URL rewrite, `KC_PROXY_HEADERS`, `KAFKA_LOG_DIRS` (default and override), and the default render has no Ingress.
3. `terraform fmt -check` and `terraform validate` pass. The first plan showed `5 to add`.
4. Live, all recorded in `docs/results/azure/`:
   - all pods Running/Completed;
   - certificate `READY True`;
   - the discovery `issuer` is `https://<fqdn>/realms/ledgerline`;
   - `SMOKE OK: alice=6000 bob=2500 shop=1500 trial=0 emails>=4`;
   - the Reporting statement returns `200`;
   - `/realms/master` and `/admin/` are not Keycloak;
   - a second script run takes the single-upgrade path;
   - a Grafana trace spans gateway → payments → accounts;
   - the owner confirmed the browser login and transfer.
5. Teardown: `terraform destroy` completed, and `az group list --query "[?contains(name,'ledgerline')].name" -o tsv` is empty (no `rg-ledgerline-demo`, no `MC_*`). The final spend is recorded.
6. The diff, checked on new lines:
   - no `src/` or `tests/` change;
   - no `*.tfstate`, `*.tfplan`, `.terraform/`, kubeconfig or `.secrets/` tracked (`git ls-files | grep -E 'tfstate|tfplan|\.terraform/|\.secrets/|kubeconfig'` is empty);
   - `grep -rn "ledgerline_dev" deploy/azure` is empty;
   - realm JSON files are unchanged;
   - Traefik, cert-manager, the provider and Kubernetes versions are pinned exactly and listed in ADR 0012.
7. `docs/azure.md`, `docs/adr/0012-azure-demo-deployment.md`, `docs/results/azure/` and the README section exist, and every relative link resolves.
8. Nothing was pushed without the owner's OK.

## 7. Stop and ask the owner (don't guess) if

- `render_test.sh` is red at BASE_SHA.
- A task seems to need a .NET source change (for example the web app ignoring forwarded headers even with the env var). Report what you saw; don't edit `src/`.
- An existing default render assertion would have to change for the new feature: that breaks the "default unchanged" rule.
- Quota or capacity refuses all three VM sizes, or a step would need a second node, a quota request or a subscription upgrade to pay-as-you-go.
- Spend: before the first `terraform apply`, and before anything that adds a billable resource beyond RG + ACR + AKS (its node, disks, one public IP and LB are expected).
- Let's Encrypt still fails after the staging-issuer debug, or the Azure DNS label is taken.
- The same live step fails twice after a genuine fix plus one Fable escalation.
- Before `terraform destroy`, before push or PR, and before any `helm uninstall` or PVC deletion on the live cluster.
- Anything would touch `main`, other branches, the Dependabot PRs, or the owner's untracked files.

## 8. Final report to the owner (Turkish, short)

- Sonuç: branch `deploy/azure-aks`, squash commit SHA'ları ve başlıkları, PR linki (açıldıysa).
- Canlı doğrulama: FQDN (artık silinmiş), smoke çıktısı, sertifika, Reporting 200, master realm kontrolü, ikinci deploy, Grafana trace.
- Kullanılan VM boyutu ve sürümler (Kubernetes, Traefik, cert-manager, azurerm).
- Harcama: Cost Management'tan gerçek tutar.
- Her `Ruling:` satırı, yanlışsa maliyetiyle birlikte. Ertelenen küçük konular.
- Reviewer'lar: Opus whole-branch ve Fable audit sonuçları, fix round sayısı.
- Senin yapman gerekenler, sırayla: PR'ı incele/merge et; Azure portalda kalan bir şey olmadığını gözle kontrol et; istersen Free account'u kapat veya bırak.
- Push durumu: owner onayıyla push edildi, ya da "Hiçbir şey push edilmedi."

## 9. Squash commit message template

```
feat(azure): deploy the full stack to AKS with Terraform and Helm

- Add an optional Ingress to the chart (one host: web at /, gateway at /api,
  Keycloak at /realms/ledgerline and /resources), a public URL for the realm
  redirect URIs, KC_PROXY_HEADERS and a configurable Kafka log dir. All off by
  default, so the kind release renders as before.
- Add Terraform for a resource group, an ACR and a single-node AKS cluster
  (westeurope, 4-vCPU free-trial quota) with AcrPull for the kubelet identity.
- Add values-azure.yaml, a Let's Encrypt ClusterIssuer and azure-deploy.sh:
  Traefik, cert-manager, image build and push with unique tags, and the
  two-pass Helm install with a generated Keycloak admin password.
```

```
docs: Azure AKS deployment evidence and teardown

- Document the deploy, verification and teardown in docs/azure.md, with ADR
  0012 for AKS over Container Apps and a VM, and the pinned versions.
- Add screenshots and command output under docs/results/azure/ and link the
  deployment from the README.
```
