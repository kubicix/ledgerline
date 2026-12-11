# Ledgerline on Azure (AKS demo deployment)

The full system (the six core services, Phase 2 and the demo UI) ran on a short-lived Azure Kubernetes Service cluster
on 2026-12-11, over HTTPS with a Let's Encrypt certificate. It was built with Terraform and the same Helm chart as the
kind cluster ([docs/kubernetes.md](kubernetes.md)), verified, and then shut down. The decision and its trade-offs are in
[ADR 0012](adr/0012-azure-demo-deployment.md). Every claim below links to a file in [results/azure](results/azure).

## Architecture

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="diagrams/architecture-azure-dark.svg">
  <img src="diagrams/architecture-azure.svg" alt="Ledgerline on Azure: one HTTPS host on an Azure load balancer in front of Traefik, which routes to the web UI, the gateway and the ledgerline realm of Keycloak in a one-node AKS cluster; images come from Azure Container Registry, all created by Terraform.">
</picture>

Azure service icons: Microsoft [Azure architecture icons](https://learn.microsoft.com/azure/architecture/icons/), used
under Microsoft's terms for architecture diagrams. Traefik, Let's Encrypt and Grafana logos: [Simple Icons](https://simpleicons.org/)
(CC0). Terraform and Keycloak glyphs: Tabler Icons (MIT) and Simple Icons (CC0). Source:
[architecture-azure.html](diagrams/architecture-azure.html).

- **Azure resources (Terraform, `deploy/azure/terraform`):** one resource group, an Azure Container Registry (Basic,
  admin user off) and a one-node AKS cluster (`Standard_D4as_v5`, 4 vCPU, 16 GiB, Kubernetes 1.37.2, Free tier, Azure
  CNI overlay). The kubelet identity pulls from the registry through an `AcrPull` role assignment.
  [Apply output](results/azure/01-terraform-apply.txt).
- **One public host:** `ledgerline-staging-vfrvw.swedencentral.cloudapp.azure.com`, an Azure DNS label on the Traefik
  load balancer's public IP. Traefik routes by path:

  | Path | Service |
  |---|---|
  | `/` | web (Blazor demo UI) |
  | `/api` | gateway |
  | `/realms/ledgerline`, `/resources` | Keycloak (the application realm and its login page assets) |

  Nothing else of Keycloak is routed: `/realms/master` and `/admin` fall through to the web app.
- **TLS:** cert-manager gets the certificate from Let's Encrypt with an HTTP-01 challenge. Port 80 only redirects to
  HTTPS (308). TLS matters for the login: the web app's OpenID Connect correlation and nonce cookies are `SameSite=None`,
  which browsers accept only with `Secure`.
- **Private:** Grafana (LGTM) and Mailpit have no route. They are reached with `kubectl port-forward`.
- **Keycloak issuer:** as on kind, `KC_HOSTNAME` is the public URL and the services read discovery in the cluster at
  `http://keycloak:8081`, so the discovery `issuer` equals the token `iss`. Only the web app's `Auth__Authority` is the
  public URL. Behind Traefik, Keycloak runs with `KC_PROXY_HEADERS=xforwarded` and the web app with
  `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true`, so it builds `https://…/signin-oidc` redirect URIs.

## Prerequisites

- An Azure subscription with `az login` done, and `ARM_SUBSCRIPTION_ID` set.
- 4 regional vCPUs of quota. A free trial has exactly that, hence one node.
- Terraform 1.9 or later, Helm 4, kubectl, Docker, openssl and Git Bash (the script is bash).
- The resource providers `Microsoft.ContainerService` and `Microsoft.ContainerRegistry` registered
  (`az provider register --namespace … --wait`).

**Region.** The plan used `westeurope`, but it refused new resources for this subscription with
`RequestDisallowedByAzure: The selected region is currently not accepting new customers`. Of the European regions
checked, only `swedencentral` offered the D-series AMD sizes to this subscription, so the Terraform default is
`swedencentral` ([region check](results/azure/00-region-check.txt)).

## Deploy

```bash
export ARM_SUBSCRIPTION_ID="$(az account show --query id -o tsv)"
terraform -chdir=deploy/azure/terraform init
terraform -chdir=deploy/azure/terraform plan -out=demo.tfplan    # Plan: 5 to add
terraform -chdir=deploy/azure/terraform apply demo.tfplan

export LETSENCRYPT_EMAIL=you@example.org    # ACME account address; never written to a file
export DNS_LABEL=ledgerline-staging-<suffix>  # optional, default ledgerline-<registry suffix>
./scripts/azure-deploy.sh
```

`scripts/azure-deploy.sh` does the following:

1. Reads the Terraform outputs and fetches the cluster credentials.
2. Installs Traefik (chart 43.2.0) with the DNS label and `externalTrafficPolicy: Local`.
3. Installs cert-manager v1.21.3 and the `letsencrypt` ClusterIssuer.
4. Builds the nine images and pushes them with a unique tag (`<sha>-<yyyymmddHHMM>`).
5. Installs the chart with [values-azure.yaml](../deploy/azure/values-azure.yaml) in two passes, like `kind-deploy.sh`:
   an infrastructure-only pass only when the release does not exist yet, then the full pass with `--reset-values`.

The Keycloak admin password is generated once per cluster into the gitignored `deploy/azure/.secrets/keycloak-admin`,
and it is never `ledgerline_dev`.

The first run took 10 min 42 s, and every pod was Running at the end ([output](results/azure/02-deploy-first-run.txt)).
A second, unchanged run took the "release exists: single upgrade" path and rolled the nine application pods to the new
tag in 5 min 44 s ([output](results/azure/09-deploy-second-run.txt)).

## Verification

| Check | Result | Evidence |
|---|---|---|
| Certificate | `ledgerline-tls` READY True, issued by Let's Encrypt (YR2) | [03](results/azure/03-certificate.txt) |
| OIDC issuer | discovery `issuer` is `https://<fqdn>/realms/ledgerline` | [04](results/azure/04-discovery-issuer.txt) |
| Plain HTTP | `http://` answers 308 to `https://`, also for the token endpoint | [05](results/azure/05-http-redirect.txt) |
| Smoke flow | `SMOKE OK: alice=6000 bob=2500 shop=1500 trial=0 emails>=4` | [06](results/azure/06-smoke.txt) |
| Phase 2 | Reporting statement `200`, Reporting and Reconciliation 1/1 Running | [07](results/azure/07-reporting-statement.txt) |
| Keycloak exposure | the master realm, the admin console, management endpoints and 13 traversal and encoding variants: none reached Keycloak | [08](results/azure/08-public-exposure-probes.txt) |
| Proxy headers | spoofed `X-Forwarded-*` and `Forwarded` headers change no URL; cookies are `Secure` | [08](results/azure/08-public-exposure-probes.txt) |
| Re-deploy | second run: single upgrade, new image tag on every pod | [09](results/azure/09-deploy-second-run.txt) |
| Browser | alice logs in through Keycloak and transfers 10.00 TRY to bob; the statement shows it | screenshots 10–13 below |
| Tracing | the browser transfer's trace spans web, gateway, payments, accounts, risk and notifications | [18](results/azure/18-trace-services.txt), screenshots 14–15 |
| Cluster | one node, 35 pods Running | [17](results/azure/17-kubectl-get-all.txt) |

![Keycloak login page of the ledgerline realm on the public host](results/azure/10-keycloak-login.jpg)
![The demo UI after the login, signed in as alice](results/azure/11-signed-in.jpg)
![A transfer of 10.00 TRY from alice to bob, status Completed](results/azure/12-transfer-completed.jpg)
![Alice's statement from the Reporting read model, the browser transfer on top](results/azure/13-statement.jpg)
![Tempo trace of the browser transfer: web, gateway, payments](results/azure/14-grafana-trace-web-gateway-payments.jpg)
![The same trace further down: payments sends the transfer command to accounts](results/azure/15-grafana-trace-payments-accounts.jpg)
![Ledgerline overview dashboard on the cluster](results/azure/16-grafana-overview.jpg)

## Pause and resume

`az aks stop` deallocates the node and keeps the cluster state (releases, certificate, volumes, public IP and DNS
label). The registry, the disks, the load balancer and the public IP keep billing. `az aks start` brings it back on the
same host name. Keycloak runs in development mode, so it re-imports the realm on start and existing sessions end.
[Output of the stop](results/azure/19-aks-stop.txt).

```bash
az aks stop  --resource-group rg-ledgerline-demo --name aks-ledgerline-demo
az aks start --resource-group rg-ledgerline-demo --name aks-ledgerline-demo
```

## Teardown

**Status on 2026-12-11:** the cluster is stopped (`az aks stop`), not destroyed. The owner keeps it for now; the
commands below remove everything when it is no longer needed.

```bash
terraform -chdir=deploy/azure/terraform destroy
az group list --query "[?contains(name,'ledgerline')].name" -o tsv    # expect nothing
```

Destroying the resource group also removes the node resource group (`MC_…`) that AKS created.

## Cost

- **Quota:** 4 regional vCPUs, so one 4-vCPU node and no surge node. Automatic upgrades and node auto-provisioning are
  off for that reason.
- **Size:** `Standard_D4as_v5` is not credit-throttled. A burstable B-series node could starve the start of Keycloak
  (214 users), Kafka, LGTM and nine .NET services, and trip their probes.
- **Running cost:** estimated at $0.25–0.35 per hour for the node, registry, disks, load balancer and public IP
  (planning estimate, not measured). Stopped, only the registry, disks, load balancer and public IP bill. The measured
  spend will be added here after the teardown.

## Known limits

- One node: no high availability, and a node failure takes everything down.
- The databases and brokers are the chart's dev-grade, single-replica, in-cluster ones (ADR 0011), on Azure Disks.
- The demo realm users and their passwords are public development values. Anyone can log in as them, including the
  Keycloak account console at `/realms/ledgerline/account`. Restarting Keycloak re-imports the realm.
- No HSTS: the first request typed as `http://` goes out unencrypted before the redirect.
- Terraform state is local and gitignored. There is no remote backend, because this is a one-off.
