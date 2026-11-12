#!/usr/bin/env bash
# Exposes llm-gateway on localhost:8888.
set -euo pipefail
ENVOY_SERVICE=$(kubectl get svc -n envoy-gateway-system \
  --selector=gateway.envoyproxy.io/owning-gateway-namespace=default,gateway.envoyproxy.io/owning-gateway-name=llm-gateway \
  -o jsonpath='{.items[0].metadata.name}')
exec kubectl -n envoy-gateway-system port-forward "service/${ENVOY_SERVICE}" 8888:80
