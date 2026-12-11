# Azure AKS Demo Deployment Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Deploy the full Ledgerline stack (phase 2 + demo UI) to a short-lived Azure Kubernetes Service cluster over HTTPS, collect evidence into the repo, then destroy everything.

**Architecture:** Terraform creates one resource group with an Azure Container Registry and a single-node AKS cluster. A deploy script builds and pushes the images, installs Traefik and cert-manager, and installs the existing Helm chart with a new `values-azure.yaml`. Everything public goes through one HTTPS host (`<label>.westeurope.cloudapp.azure.com`): `/` is the web UI, `/api` is the gateway, `/realms/ledgerline` and `/resources` are Keycloak. Grafana and Mailpit stay private (`kubectl port-forward`).

**Tech Stack:** Terraform (azurerm, random providers), AKS, ACR, Helm, Traefik, cert-manager + Let's Encrypt, existing Ledgerline chart (`deploy/helm/ledgerline`).

**Spec:** No separate spec. Decisions agreed in chat on 2026-12-10: AKS + existing Helm chart + Terraform; free account with ~$195 credit, westeurope quota of 4 vCPU total; deploy, verify, collect evidence, then delete.

## Global Constraints

- Region `westeurope`. Subscription quota: 4 regional vCPUs, no increase on a free trial. One node only: `Standard_D4as_v5` (4 vCPU, 16 GiB, not credit-throttled, so startup of Keycloak + Kafka + LGTM + nine .NET services does not trip probes). Fallbacks, each with its own 4-vCPU family quota: `Standard_B4ms`, then `Standard_B4as_v2`.
- Pin the AKS Kubernetes version (`kubernetes_version`): pick the newest GA version from `az aks get-versions -l westeurope` at execution time. Terraform v1.17.2 is installed locally.
- Work on branch `deploy/azure-aks`, created from `main` before Task 1.
- The chart's default render must not change. The kind path (`scripts/kind-deploy.sh`) and the existing `render_test.sh` assertions keep passing unchanged. Every new chart feature is off by default.
- Pin exact versions (Terraform providers, Traefik chart, cert-manager chart) at execution time and record them in ADR 0012. No floating versions or `latest`.
- Nothing secret is committed: `*.tfstate*`, `.terraform/`, kubeconfig files and the generated Keycloak admin password stay out of git (`.gitignore`).
- The Keycloak admin password in Azure is generated per deploy, never `ledgerline_dev`.
- Scripts are bash, run from Git Bash, matching `scripts/kind-deploy.sh`. No PowerShell twin (YAGNI for a one-off deploy).
- Teardown is part of done: the resource group and its `MC_*` node resource group no longer exist at the end.

## Review Focus

1. **Keycloak master realm exposed to the internet.** Expect: the ingress routes only `/realms/ledgerline` and `/resources` to Keycloak, never `/realms/master` or `/admin` (those fall through to the web app's `/` route), and the admin password is random. Pinned by the render test in Task 1, the script guard in Task 3 and the live check in Task 4 Step 6.
2. **OIDC redirect behind a TLS-terminating proxy.** Expect: the web app builds `https://…/signin-oidc`, not `http://`, so the Keycloak login round-trip works. Pinned by `ASPNETCORE_FORWARDEDHEADERS_ENABLED` in `values-azure.yaml` (Task 3) and the browser login check in Task 4.
3. **Re-running the deploy script on an existing release.** Expect: no infrastructure-only pass over a running release, same two-pass logic as `kind-deploy.sh`. Pinned by the second run in Task 4.
4. **Stale images after a rebuild.** Expect: every deploy pushes a new tag, so `IfNotPresent` never runs an old image. Pinned by the tag format in Task 3.
5. **Destroy leaves billable resources.** Expect: both the main and the `MC_*` resource group are gone. Pinned by the `az group list` check in Task 6.

---

### Task 1: Chart support for a public URL and an ingress

**Files:**
- Modify: `deploy/helm/ledgerline/values.yaml` (add `ingress` block and `infra.keycloak.proxyHeaders`, `infra.keycloak.webBaseUrl`)
- Modify: `deploy/helm/ledgerline/templates/infra/keycloak.yaml` (realm URL replace, optional `KC_PROXY_HEADERS`)
- Create: `deploy/helm/ledgerline/templates/ingress.yaml`
- Test: `deploy/helm/ledgerline/tests/render_test.sh`

**Interfaces:**
- Produces (values, all defaults keep today's render):
  - `ingress.enabled: false`
  - `ingress.className: ""` (Azure uses `traefik`)
  - `ingress.host: ""` (Azure: the FQDN)
  - `ingress.tlsSecretName: ledgerline-tls`
  - `ingress.clusterIssuer: ""` (Azure: `letsencrypt`; when set, rendered as annotation `cert-manager.io/cluster-issuer`)
  - `infra.keycloak.webBaseUrl: http://localhost:5100`. In the realm ConfigMap every `http://localhost:5100` is replaced with this value (Helm `replace`), so the source realm file and the `sync-helm-files.sh` check stay unchanged.
  - `infra.keycloak.proxyHeaders: ""`. When non-empty, rendered as env `KC_PROXY_HEADERS`.
  - `infra.kafka.logDirs: /var/lib/kafka/data`, rendered as `KAFKA_LOG_DIRS` (today hard-coded). Azure sets `/var/lib/kafka/data/logs`: a fresh Azure Disk has `lost+found` at the mount root, which Kafka would read as a bad partition directory. The other volumes are safe as they are: Postgres 18 writes to a versioned subdirectory, RabbitMQ to `mnesia/`, MongoDB ignores `lost+found`. No PVC sets `storageClassName`, so AKS's default `managed-csi` applies.
- Ingress `ledgerline` rules for `ingress.host`, all `pathType: Prefix`:
  - `/realms/ledgerline` → Service `keycloak` port 8081
  - `/resources` → Service `keycloak` port 8081
  - `/api` → Service `gateway` port 8080
  - `/` → Service `web` port 8080, only when `ui.enabled`
  - `tls` block with `ingress.host` and `ingress.tlsSecretName`.

- [ ] **Step 0:** `git switch -c deploy/azure-aks` from an up-to-date `main`.
- [ ] **Step 1: Write the failing render assertions.** Add a section to `render_test.sh` that renders with `--set ingress.enabled=true,ingress.className=traefik,ingress.host=demo.example.test,ingress.clusterIssuer=letsencrypt,ui.enabled=true,infra.keycloak.webBaseUrl=https://demo.example.test,infra.keycloak.proxyHeaders=xforwarded`, then asserts:
  - an `Ingress` named `ledgerline` exists with `ingressClassName: traefik`, host `demo.example.test`, annotation `cert-manager.io/cluster-issuer: letsencrypt` and TLS secret `ledgerline-tls`;
  - the paths `/realms/ledgerline`, `/resources`, `/api` and `/` are present;
  - no path matches `/realms/master` or `/admin`;
  - ConfigMap `keycloak-realm` contains `https://demo.example.test/signin-oidc` and does not contain `localhost:5100`;
  - the keycloak Deployment has `KC_PROXY_HEADERS` with value `xforwarded`;
  - with `phase2.enabled=true,infra.kafka.logDirs=/var/lib/kafka/data/logs`, the kafka StatefulSet has `KAFKA_LOG_DIRS` with value `/var/lib/kafka/data/logs`.

  Also add to the default render: no `Ingress` document, no `KC_PROXY_HEADERS`, the realm still contains `http://localhost:5100/signin-oidc`, and with `phase2.enabled=true` `KAFKA_LOG_DIRS` is still `/var/lib/kafka/data`.
- [ ] **Step 2: Run `./deploy/helm/ledgerline/tests/render_test.sh`.** Expected: FAIL lines for the new ingress and realm assertions only.
- [ ] **Step 3: Implement the values, `templates/ingress.yaml` and the keycloak template changes** listed in Interfaces. The ingress renders only when `ingress.enabled` and not `infraOnly`.
- [ ] **Step 4: Run `./deploy/helm/ledgerline/tests/render_test.sh`.** Expected: `RENDER OK`.
- [ ] **Step 5: Commit** `feat(helm): optional ingress and public URL for Keycloak and the web UI`.

### Task 2: Terraform for the resource group, ACR and AKS

**Files:**
- Create: `deploy/azure/terraform/versions.tf`, `variables.tf`, `main.tf`, `outputs.tf`
- Modify: `.gitignore` (`deploy/azure/terraform/.terraform/`, `*.tfstate`, `*.tfstate.*`, `*.tfplan`, `deploy/azure/.secrets/`)

**Interfaces:**
- Variables: `location` (default `westeurope`), `name_prefix` (default `ledgerline`), `node_vm_size` (default `Standard_D4as_v5`), `kubernetes_version` (default: the pinned version from Global Constraints).
- Resources:
  - `random_string.suffix`: 5 chars, lower-case alphanumeric (the ACR name must be globally unique).
  - `azurerm_resource_group.main`: `rg-${name_prefix}-demo`.
  - `azurerm_container_registry.main`: `acr${name_prefix}${suffix}`, `sku = "Basic"`, `admin_enabled = false`.
  - `azurerm_kubernetes_cluster.main`: `aks-${name_prefix}-demo`, `kubernetes_version = var.kubernetes_version`, `sku_tier = "Free"`, system-assigned identity, one `default_node_pool` (`node_count = 1`, `vm_size = var.node_vm_size`), `network_plugin = "azure"` with `network_plugin_mode = "overlay"`.
  - `azurerm_role_assignment.acr_pull`: `AcrPull` on the registry for `kubelet_identity[0].object_id`, `skip_service_principal_aad_check = true`.
- Outputs: `resource_group_name`, `cluster_name`, `acr_login_server`, `acr_name`, `node_resource_group`.
- Provider auth: `az login` and `ARM_SUBSCRIPTION_ID` from the environment. State stays local.

- [ ] **Step 1: Write the four files and the `.gitignore` lines.**
- [ ] **Step 2: Run** `terraform -chdir=deploy/azure/terraform init`, then `fmt -check`, then `validate`. Expected: `Success! The configuration is valid.`
- [ ] **Step 3: Run** `terraform -chdir=deploy/azure/terraform plan -out=demo.tfplan`. Expected: `Plan: 5 to add, 0 to change, 0 to destroy.` Do not apply yet.
- [ ] **Step 4: Commit** `feat(azure): terraform for the demo AKS cluster and registry`. Check that no state or plan file is staged.

### Task 3: Azure values and the deploy script

**Files:**
- Create: `deploy/azure/values-azure.yaml`
- Create: `deploy/azure/cluster-issuer.yaml` (a `ClusterIssuer` named `letsencrypt`: ACME production server, HTTP-01 solver with ingress class `traefik`, email from an env var substituted by the script)
- Create: `scripts/azure-deploy.sh`

**Interfaces:**
- Consumes: Terraform outputs from Task 2; chart values from Task 1.
- `values-azure.yaml` holds only static values, no placeholders (Helm values files are not templated):
  - `phase2.enabled: true`, `ui.enabled: true`, `ingress.enabled: true`, `ingress.className: traefik`, `ingress.clusterIssuer: letsencrypt`
  - `infra.keycloak.proxyHeaders: xforwarded`, `infra.kafka.logDirs: /var/lib/kafka/data/logs`
  - `services.web.env.ASPNETCORE_FORWARDEDHEADERS_ENABLED: "true"` (values maps deep-merge, so only this key is needed).
- Everything that depends on the host is passed by the script with `--set`: `ingress.host`, `infra.keycloak.hostname=https://${FQDN}`, `infra.keycloak.webBaseUrl=https://${FQDN}`, `services.web.env.Auth__Authority=https://${FQDN}/realms/ledgerline`, plus the image names and the admin password.
- `scripts/azure-deploy.sh` (needs `az`, `terraform`, `docker`, `helm`, `kubectl`; env `LETSENCRYPT_EMAIL`, optional `DNS_LABEL` with default `ledgerline-<acr suffix>`):
  1. Read Terraform outputs and run `az aks get-credentials --overwrite-existing`. Context = cluster name.
  2. `FQDN=${DNS_LABEL}.westeurope.cloudapp.azure.com`.
  3. Install the pinned Traefik chart in namespace `traefik`. Its Service is `LoadBalancer` with annotation `service.beta.kubernetes.io/azure-dns-label-name: ${DNS_LABEL}` and `externalTrafficPolicy: Local`, so the Azure LB probes the health check node port.
  4. Install the pinned cert-manager chart with `crds.enabled=true`, then `kubectl apply` the ClusterIssuer.
  5. `TAG=$(git rev-parse --short HEAD)-$(date +%Y%m%d%H%M)`. Run `docker compose --profile app --profile phase2 --profile ui build`, retag each `ledgerline-<name>:local` as `${ACR}/ledgerline-<name>:${TAG}`, `az acr login`, push.
  6. Admin password: reuse `deploy/azure/.secrets/keycloak-admin` if present, else generate it (`openssl rand -base64 24`) and write it there. Fail if the result is empty or `ledgerline_dev`.
  7. Helm install with the two-pass logic of `kind-deploy.sh` (infra-only pass when the release is absent, then a full pass with `--reset-values`), both passes with `-f deploy/azure/values-azure.yaml` and the `--set` list above, plus each `services.<name>.image`. `--wait --timeout 15m`.
  8. Print `kubectl get pods`, `kubectl get ingress` and the URL.

- [ ] **Step 1: Write the three files.**
- [ ] **Step 2: Run** `bash -n scripts/azure-deploy.sh`. Expected: no output, exit 0.
- [ ] **Step 3: Run** `helm template ledgerline deploy/helm/ledgerline -f deploy/azure/values-azure.yaml --set ingress.host=x.westeurope.cloudapp.azure.com,infra.keycloak.hostname=https://x.westeurope.cloudapp.azure.com,infra.keycloak.webBaseUrl=https://x.westeurope.cloudapp.azure.com,services.web.env.Auth__Authority=https://x.westeurope.cloudapp.azure.com/realms/ledgerline,infra.keycloak.adminPassword=test | grep -E 'kind: Ingress|ASPNETCORE_FORWARDEDHEADERS_ENABLED|KC_PROXY_HEADERS|Auth__Authority: "https://x\.|/var/lib/kafka/data/logs'`. Expected: all five appear. Then `grep -c '\${' deploy/azure/values-azure.yaml` prints `0`.
- [ ] **Step 4: Commit** `feat(azure): values and deploy script for the AKS demo`.

### Task 4: Provision, deploy and verify live

No new files. This task produces evidence for Task 5. Save raw command output under `docs/results/azure/` as you go.

- [ ] **Step 1:** `az provider register --namespace Microsoft.ContainerService` and `--namespace Microsoft.ContainerRegistry`, then `terraform -chdir=deploy/azure/terraform apply demo.tfplan`. Expected: `Apply complete! Resources: 5 added`. If the VM size is refused for capacity, re-plan with the next fallback size from Global Constraints.
- [ ] **Step 2:** `LETSENCRYPT_EMAIL=<user's email> ./scripts/azure-deploy.sh`. Ask the user for the email at this point, do not hard-code it. Expected: every pod `Running` or `Completed`, and the Ingress shows the FQDN.
- [ ] **Step 3:** `kubectl get certificate ledgerline-tls` shows `READY True`. `curl -sSI https://${FQDN}/realms/ledgerline/.well-known/openid-configuration` returns `200`, and the `issuer` field is `https://${FQDN}/realms/ledgerline`.
- [ ] **Step 4:** Port-forward `svc/mailpit` to 8025, then run `MAILPIT_URL=http://localhost:8025 ./scripts/smoke.sh https://${FQDN} https://${FQDN}/realms/ledgerline`. Expected: `SMOKE OK: alice=6000 bob=2500 shop=1500 trial=0 emails>=4`, exit 0. The smoke script covers the phase 1 path only. For phase 2, with a token from the smoke users, `GET https://${FQDN}/api/reporting/accounts/<alice account id>/statement` returns `200` (not `503`), and the Reporting and Reconciliation pods are `1/1 Running`.
- [ ] **Step 5:** In the browser, open `https://${FQDN}`, log in with a demo realm user and make a transfer. Expected: the login returns to `https://…/signin-oidc` without a redirect_uri error, and the transfer shows. Take screenshots.
- [ ] **Step 6:** `curl -s https://${FQDN}/realms/master/.well-known/openid-configuration` and `curl -s https://${FQDN}/admin/`. Expected: neither response is Keycloak's. The first contains no `"issuer"` field, and the second contains no `keycloak` string. Both fall through to the web app's `/` route.
- [ ] **Step 7:** Re-run `./scripts/azure-deploy.sh` unchanged. Expected: the "release exists: single upgrade" path, and pods roll to the new tag.
- [ ] **Step 8:** Port-forward `svc/otel-lgtm` 3000 and screenshot the Ledgerline overview dashboard and one trace that crosses gateway → payments → accounts. Save `kubectl get nodes,pods,ingress,certificate -A -o wide` to `docs/results/azure/`.

### Task 5: Evidence and documentation

**Files:**
- Create: `docs/azure.md`: architecture (one host, path routing, private Grafana/Mailpit), prerequisites, exact deploy and teardown commands, cost notes (quota, single node, observed spend), evidence links, known limits (single node, dev-grade in-cluster databases, public demo users).
- Create: `docs/adr/0012-azure-demo-deployment.md`: decision (AKS + existing chart vs Container Apps vs VM + compose), consequences, pinned versions.
- Create: `docs/results/azure/` (screenshots and command output from Task 4)
- Modify: `README.md` (short "Deployed on Azure" section linking `docs/azure.md`)

- [ ] **Step 1:** Write the docs from the Task 4 evidence. No claim without a file in `docs/results/azure/` behind it.
- [ ] **Step 2:** Check that every relative link in the changed Markdown resolves: `grep -o '](docs/[^)]*)' README.md` and the same for `docs/azure.md`, then `ls` each target.
- [ ] **Step 3: Commit** `docs: Azure AKS demo deployment and evidence`.

### Task 6: Teardown and PR

- [ ] **Step 1:** `terraform -chdir=deploy/azure/terraform destroy`. Expected: `Destroy complete! Resources: 5 destroyed.`
- [ ] **Step 2:** `az group list --query "[?contains(name,'ledgerline')].name" -o tsv`. Expected: empty (no `rg-ledgerline-demo`, no `MC_*`). Save the output and a screenshot of Cost Management's spend to `docs/results/azure/`.
- [ ] **Step 3:** Add the teardown result and the final spend to `docs/azure.md`. Commit `docs: record Azure teardown`.
- [ ] **Step 4:** Run `./deploy/helm/ledgerline/tests/render_test.sh` once more (expected `RENDER OK`), push the branch and open the PR.
