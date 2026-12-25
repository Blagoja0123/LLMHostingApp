#!/usr/bin/env bash
# Runs the demo: gateway port-forward on :8888 plus the Web app (UI + API + reconciler) on http://localhost:5234,
# against the GPU kind cluster. Ctrl-C stops both.
set -euo pipefail
cd "$(dirname "$0")/.."
EXPECTED_CONTEXT=${EXPECTED_CONTEXT:-kind-llm-gpu}

context=$(kubectl config current-context)
[ "$context" = "$EXPECTED_CONTEXT" ] || {
  echo "kube context is '$context', expected '$EXPECTED_CONTEXT' (kubectl config use-context $EXPECTED_CONTEXT)"; exit 1; }
docker start pg >/dev/null

deploy/port-forward.sh >/dev/null 2>&1 &
PF=$!
trap 'kill $PF 2>/dev/null || true' EXIT

# Own database, so deployments recorded for another cluster aren't recreated on this one.
# 2Gi /dev/shm: the 16Gi default is too much for a 15 GB laptop.
export ConnectionStrings__Deployments="Host=localhost;Port=5433;Database=llmhosting_gpu;Username=postgres;Password=dev"
export Kubernetes__ShmSize=2Gi
# One 8 GiB GPU: queue a second GPU deployment, and reject models that won't fit before trying.
export Hosting__MaxGpus=1
export Hosting__GpuMemoryGiB=8
kubectl apply -f deploy/model-cache.yaml >/dev/null   # clusters set up before the cache existed
echo "UI: http://localhost:5234   gateway: http://localhost:8888"
dotnet run --project Web --launch-profile http --no-launch-browser
