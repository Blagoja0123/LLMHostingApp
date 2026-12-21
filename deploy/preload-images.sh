#!/usr/bin/env bash
# Pulls engine images on the host (with retries) and streams them into the kind node, so deployments don't
# sit in ContainerCreating for the many minutes a 10-20 GB pull takes. Image tags are read from the adapters.
# Usage: deploy/preload-images.sh [vllm] [sglang] [trtllm]   (default: all three)
set -euo pipefail
CLUSTER=${CLUSTER:-llm-gpu}
ADAPTERS="$(dirname "$0")/../Infrastructure.Kubernetes/Adapters"

image_for() {
  local file
  case "$1" in
    vllm)   file=VllmAdapter.cs ;;
    sglang) file=SglangAdapter.cs ;;
    trtllm) file=TrtllmAdapter.cs ;;
    *) echo "unknown backend: $1 (expected vllm, sglang or trtllm)" >&2; return 1 ;;
  esac
  grep -oP 'new\("\K[^"]+' "$ADAPTERS/$file" | head -1
}

[ $# -gt 0 ] || set -- vllm sglang trtllm
for backend in "$@"; do
  image=$(image_for "$backend")
  if docker exec "$CLUSTER-control-plane" crictl inspecti "$image" >/dev/null 2>&1; then
    echo "[$backend] $image already on the node"; continue
  fi
  echo "[$backend] pulling $image"
  # A timed-out connection fails the whole pull; docker keeps finished layers, so retrying resumes.
  for i in 1 2 3 4 5; do
    docker pull "$image" && break
    [ "$i" = 5 ] && { echo "[$backend] docker pull failed 5 times" >&2; exit 1; }
    echo "[$backend] pull attempt $i failed, retrying in 10s"; sleep 10
  done
  echo "[$backend] loading into kind cluster $CLUSTER"
  # Streamed straight into the node's containerd (the same import `kind load` runs). `kind load docker-image`
  # first writes the whole image as a tar to $TMPDIR, which is RAM-backed tmpfs on Fedora: a 35 GB image there
  # exhausts memory.
  docker save "$image" | docker exec -i "$CLUSTER-control-plane" \
    ctr --namespace=k8s.io images import --digests --snapshotter=overlayfs -
done
