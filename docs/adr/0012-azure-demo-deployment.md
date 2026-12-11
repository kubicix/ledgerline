# ADR 0012: A short-lived AKS demo with Terraform and the existing Helm chart

Date: 2026-12-11. Status: accepted for the Azure demo deployment ([docs/azure.md](../azure.md)).

## Context

The system runs on Compose and on kind (ADR 0011). The goal was to run all of it once in a public cloud over HTTPS,
keep the evidence in the repository, and delete everything afterwards. The budget was an Azure free account: about
$195 of credit, and a quota of 4 regional vCPUs that a free trial cannot raise.

## Decision

- **AKS, the existing Helm chart and Terraform.** The chart already runs the whole stack on kind, so the application
  side only needs a values file (`deploy/azure/values-azure.yaml`). Terraform creates a resource group, an Azure
  Container Registry and a one-node cluster, and `terraform destroy` removes them all.
- **One node, `Standard_D4as_v5`** (4 vCPU, 16 GiB), the whole quota. D-series is not credit-throttled. A burstable
  B-series node could starve the startup of Keycloak, Kafka, LGTM and nine .NET services and trip their probes.
  Automatic upgrades and node auto-provisioning are off, so the cluster never needs a surge node past the quota.
- **Region `swedencentral`.** `westeurope` was planned, but it refused new resources for this subscription
  ("not accepting new customers").
- **One public HTTPS host with path routing.** Traefik is the ingress controller, and cert-manager gets a
  Let's Encrypt certificate (HTTP-01). Keycloak is routed only at `/realms/ledgerline` and `/resources`, never at the
  master realm or the admin console. Grafana and Mailpit stay private. TLS is required, because the web app's OIDC
  cookies are `SameSite=None` and browsers accept those only with `Secure`.
- **The Keycloak issuer model stays as on kind.** `KC_HOSTNAME` is the public URL, and the services read discovery in
  the cluster.
- **Local Terraform state, gitignored.** There is no remote backend, because the deployment is one-off.

### Alternatives rejected

- **Azure Container Apps.** The Kafka and RabbitMQ consumers cannot scale to zero, and PostgreSQL, Kafka and MongoDB
  on Azure Files risk corruption. Managed replacements (Event Hubs, Cosmos DB for MongoDB, PostgreSQL Flexible Server)
  would take days of configuration.
- **A VM with `docker compose`.** It is faster to set up but weaker evidence: it shows nothing about Kubernetes in a
  cloud.
- **Managed databases and brokers.** Out of scope. The chart's in-cluster, dev-grade infrastructure is accepted for a
  demo.
- **ingress-nginx.** The community project is retired. The AKS application-routing add-on was not used either.
- **Plain HTTP.** It breaks the browser login.

## Pinned versions

| Component | Version |
|---|---|
| AKS Kubernetes | 1.37.2 |
| Terraform provider `hashicorp/azurerm` | 5.16.0 |
| Terraform provider `hashicorp/random` | 3.9.1 |
| Traefik Helm chart (`oci://ghcr.io/traefik/helm/traefik`) | 43.2.0 (Traefik v3.8.1) |
| cert-manager Helm chart (`oci://quay.io/jetstack/charts/cert-manager`) | v1.21.3 |
| Terraform CLI used | 1.17.2 |

## Consequences

- The chart gained an optional Ingress, a public base URL for the realm's redirect URIs, `KC_PROXY_HEADERS` and a
  configurable Kafka log directory. All are off by default: the kind render is byte-identical to before.
- On a fresh Azure Disk, `lost+found` sits at the mount root, so Kafka writes to `/var/lib/kafka/data/logs`.
- Re-running the deploy script upgrades in place. The cert-manager upgrade needs `--force-conflicts`, because AKS's
  admissions enforcer edits the cert-manager webhook's `namespaceSelector`.
- One node with dev-grade infrastructure is not highly available. This is a demo, not a production setup (see the
  README's "What I would do differently in production").
