#!/usr/bin/env bash
# One-time local setup: Envoy Gateway + llm-gateway on the current kind cluster, Postgres on :5433.
set -euo pipefail
EG_VERSION=1.9.3

# Replace a previous failed install (the v0.0.0-latest chart's certgen image never pulls).
if helm status eg -n envoy-gateway-system 2>/dev/null | grep -q 'STATUS: failed'; then
  helm uninstall eg -n envoy-gateway-system --wait
  kubectl delete job -n envoy-gateway-system --all --ignore-not-found
fi
helm upgrade --install eg oci://docker.io/envoyproxy/gateway-helm --version "$EG_VERSION" \
  -n envoy-gateway-system --create-namespace
kubectl wait --timeout=5m -n envoy-gateway-system deployment/envoy-gateway --for=condition=Available

kubectl apply -f "$(dirname "$0")/gateway.yaml"
kubectl wait --timeout=2m gateway/llm-gateway --for=condition=Programmed

# Port 5432 is taken by the host's Postgres, so the dev DB lives on 5433.
docker start pg 2>/dev/null || docker run -d --name pg -e POSTGRES_PASSWORD=dev -p 5433:5432 postgres:17

echo "Done. Expose the gateway with: deploy/port-forward.sh"
