#!/usr/bin/env bash
# Deploys the full Ledgerline stack (Phase 2 and the demo UI) to the AKS cluster created by deploy/azure/terraform
# (docs/azure.md, ADR 0012). Run `terraform -chdir=deploy/azure/terraform apply` first. Needs az (logged in), terraform,
# docker, helm, kubectl and openssl.
#   LETSENCRYPT_EMAIL  required: the ACME account address for the Let's Encrypt certificate (never written to a file)
#   DNS_LABEL          optional: the Azure DNS label of the public IP, default ledgerline-<registry suffix>
# The public host is ${DNS_LABEL}.<location>.cloudapp.azure.com. Steps: install Traefik (LoadBalancer with the DNS label)
# and cert-manager with the Let's Encrypt ClusterIssuer, build and push the images with a unique tag, then install the
# chart with deploy/azure/values-azure.yaml in two passes exactly as scripts/kind-deploy.sh does (docs/kubernetes.md,
# "Two passes on a first install"): an infrastructure-only pass only when the release does not exist yet, then the full
# pass with --reset-values. Safe to run again: a second run takes the single-upgrade path and rolls the pods to new
# images.
set -euo pipefail

cd "$(dirname "$0")/.."
release=ledgerline
chart=deploy/helm/ledgerline
tf=deploy/azure/terraform
secrets_dir=deploy/azure/.secrets
traefik_chart=oci://ghcr.io/traefik/helm/traefik
traefik_version=43.2.0
cert_manager_chart=oci://quay.io/jetstack/charts/cert-manager
cert_manager_version=v1.21.3
names=(accounts payments risk notifications banksim gateway reporting reconciliation web)

for tool in az terraform docker helm kubectl openssl; do
  command -v "$tool" >/dev/null 2>&1 || { echo "$tool not found on PATH, see docs/azure.md" >&2; exit 1; }
done
email="${LETSENCRYPT_EMAIL:-}"
if [[ ! "$email" =~ ^[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}$ ]]; then
  echo "set LETSENCRYPT_EMAIL to the address for the Let's Encrypt account" >&2
  exit 1
fi
docker info >/dev/null 2>&1 || { echo "docker is not running, start Docker Desktop" >&2; exit 1; }

echo "== Reading Terraform outputs"
rg="$(terraform -chdir="$tf" output -raw resource_group_name)"
cluster="$(terraform -chdir="$tf" output -raw cluster_name)"
acr="$(terraform -chdir="$tf" output -raw acr_login_server)"
acr_name="$(terraform -chdir="$tf" output -raw acr_name)"
location="$(az group show --name "$rg" --query location -o tsv)"
dns_label="${DNS_LABEL:-ledgerline-${acr_name: -5}}"
if [[ ! "$dns_label" =~ ^[a-z]([a-z0-9-]{1,61}[a-z0-9])?$ ]]; then
  echo "DNS_LABEL '$dns_label' is not a valid Azure DNS label (lower-case letters, digits and hyphens)" >&2
  exit 1
fi
fqdn="$dns_label.$location.cloudapp.azure.com"
context="$cluster"
echo "   cluster $cluster, registry $acr, host $fqdn"

az aks get-credentials --resource-group "$rg" --name "$cluster" --overwrite-existing --only-show-errors

echo "== Traefik $traefik_version (LoadBalancer, DNS label $dns_label)"
# externalTrafficPolicy Local: the Azure load balancer probes the health check node port instead of / on the node.
# strictPrefixMatching: pathType Prefix matches whole path segments, so /realms/ledgerlineX is not Keycloak.
# Port 80 only redirects to HTTPS, so nothing (a login, a password grant) is served in clear text. The Let's Encrypt
# HTTP-01 check follows that redirect to port 443.
helm upgrade --install traefik "$traefik_chart" --version "$traefik_version" --kube-context "$context" \
  --namespace traefik --create-namespace \
  --set service.spec.externalTrafficPolicy=Local \
  --set ports.web.http.redirections.entryPoint.to=websecure \
  --set ports.web.http.redirections.entryPoint.scheme=https \
  --set ports.web.http.redirections.entryPoint.permanent=true \
  --set providers.kubernetesIngress.strictPrefixMatching=true \
  --set-string "service.annotations.service\.beta\.kubernetes\.io/azure-dns-label-name=$dns_label" \
  --wait --timeout 10m

echo "== cert-manager $cert_manager_version and the Let's Encrypt ClusterIssuer"
# --force-conflicts: AKS's admissions enforcer adds its own namespaceSelector to the cert-manager webhooks, so a server-side
# apply upgrade (a second run of this script) would otherwise stop on that field conflict. AKS re-adds the selector.
helm upgrade --install cert-manager "$cert_manager_chart" --version "$cert_manager_version" --kube-context "$context" \
  --namespace cert-manager --create-namespace --set crds.enabled=true --force-conflicts --wait --timeout 10m
sed "s|\${LETSENCRYPT_EMAIL}|$email|" deploy/azure/cluster-issuer.yaml | kubectl --context "$context" apply -f -

echo "== Building and pushing the images"
# A new tag on every run, so imagePullPolicy IfNotPresent never keeps an old image.
tag="$(git rev-parse --short HEAD)-$(date +%Y%m%d%H%M)"
docker compose --profile app --profile phase2 --profile ui build
az acr login --name "$acr_name" --only-show-errors
image_args=()
for name in "${names[@]}"; do
  remote="$acr/ledgerline-$name:$tag"
  docker tag "ledgerline-$name:local" "$remote"
  docker push --quiet "$remote"
  docker rmi "$remote" >/dev/null
  image_args+=(--set "services.$name.image=$remote")
done

# The Keycloak admin password: generated once per cluster, kept out of git (.gitignore), never printed. Hex, so it
# needs no escaping in --set.
mkdir -p "$secrets_dir"
if [[ ! -s "$secrets_dir/keycloak-admin" ]]; then
  (umask 077; openssl rand -hex 24 >"$secrets_dir/keycloak-admin")
fi
admin_password="$(tr -d '\r\n' <"$secrets_dir/keycloak-admin")"
if [[ -z "$admin_password" || "$admin_password" == ledgerline_dev ]]; then
  echo "refusing the Keycloak admin password in $secrets_dir/keycloak-admin: empty or the development default" >&2
  exit 1
fi

helm_args=(-f deploy/azure/values-azure.yaml
  --set "ingress.host=$fqdn"
  --set "infra.keycloak.hostname=https://$fqdn"
  --set "infra.keycloak.webBaseUrl=https://$fqdn"
  --set "services.web.env.Auth__Authority=https://$fqdn/realms/ledgerline"
  --set "infra.keycloak.adminPassword=$admin_password"
  "${image_args[@]}")

# Decide on presence with helm list, not helm status: any error must abort instead of being read as "absent", which
# would run the infrastructure-only pass over a running release.
if ! present="$(helm list --kube-context "$context" -q --filter "^$release\$")"; then
  echo "helm list failed: cannot tell whether release '$release' exists, nothing was installed" >&2
  exit 1
fi
if [[ -n "$present" ]]; then
  echo "== Release '$release' exists: single upgrade"
else
  echo "== Release '$release' does not exist: pass 1 of 2, infrastructure only"
  helm upgrade --install "$release" "$chart" --kube-context "$context" "${helm_args[@]}" --set infraOnly=true \
    --wait --timeout 15m
  echo "== Pass 2 of 2, full release"
fi
helm upgrade --install "$release" "$chart" --kube-context "$context" --reset-values "${helm_args[@]}" --wait --timeout 15m

kubectl --context "$context" get pods
kubectl --context "$context" get ingress
echo "== https://$fqdn"
