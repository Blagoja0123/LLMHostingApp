#!/usr/bin/env bash
# Creates a separate kind cluster "llm-gpu" with the host's NVIDIA GPU passed through, the NVIDIA device
# plugin installed, and the gateway set up by setup-local.sh. The existing llm-control-plane is not touched.
#
# Host prerequisites (Fedora, one-time, needs sudo):
#   curl -fsSL https://nvidia.github.io/libnvidia-container/stable/rpm/nvidia-container-toolkit.repo \
#     | sudo tee /etc/yum.repos.d/nvidia-container-toolkit.repo
#   sudo dnf install -y nvidia-container-toolkit
#   sudo nvidia-ctk runtime configure --runtime=docker --set-as-default
#   sudo nvidia-ctk config --set accept-nvidia-visible-devices-as-volume-mounts=true --in-place
#   sudo systemctl restart docker
#   # kind nodes exhaust the default 128 inotify instances (device plugin fails with "too many open files"):
#   sudo sysctl -w fs.inotify.max_user_instances=512
#   echo fs.inotify.max_user_instances=512 | sudo tee /etc/sysctl.d/99-kind-inotify.conf
set -euo pipefail
CLUSTER=llm-gpu
NODE=$CLUSTER-control-plane
PREPULL_IMAGE=${PREPULL_IMAGE:-nvcr.io/nvidia/tensorrt-llm/release:1.3.0}

command -v nvidia-ctk >/dev/null || { echo "nvidia-container-toolkit missing: see the host prerequisites at the top of $0"; exit 1; }
docker info 2>/dev/null | grep -q 'Default Runtime: nvidia' || { echo "Docker's default runtime is not nvidia: see the host prerequisites at the top of $0"; exit 1; }
[ "$(sysctl -n fs.inotify.max_user_instances)" -ge 512 ] || { echo "fs.inotify.max_user_instances is too low: see the host prerequisites at the top of $0"; exit 1; }

if ! kind get clusters | grep -qx "$CLUSTER"; then
  # The /dev/null mount tells the nvidia runtime (accept-nvidia-visible-devices-as-volume-mounts) to inject all GPUs.
  kind create cluster --name "$CLUSTER" --config - <<'EOF'
kind: Cluster
apiVersion: kind.x-k8s.io/v1alpha4
nodes:
  - role: control-plane
    extraMounts:
      - hostPath: /dev/null
        containerPath: /var/run/nvidia-container-devices/all
EOF
fi

# Make the node's containerd run pods with the nvidia runtime.
docker exec "$NODE" bash -euc '
  if ! command -v nvidia-ctk >/dev/null; then
    apt-get update -qq && apt-get install -y -qq curl gpg >/dev/null
    curl -fsSL https://nvidia.github.io/libnvidia-container/gpgkey \
      | gpg --dearmor -o /usr/share/keyrings/nvidia-container-toolkit-keyring.gpg
    curl -fsSL https://nvidia.github.io/libnvidia-container/stable/deb/nvidia-container-toolkit.list \
      | sed "s#deb https://#deb [signed-by=/usr/share/keyrings/nvidia-container-toolkit-keyring.gpg] https://#g" \
      > /etc/apt/sources.list.d/nvidia-container-toolkit.list
    apt-get update -qq && apt-get install -y -qq nvidia-container-toolkit >/dev/null
  fi
  nvidia-ctk runtime configure --runtime=containerd --set-as-default
  systemctl restart containerd
  # Known kind workaround: the injected /proc/driver/nvidia mount hides the GPUs from the device plugin.
  umount -R /proc/driver/nvidia 2>/dev/null || true
'

kubectl config use-context "kind-$CLUSTER"
# The chart only schedules onto nodes labelled by NFD / GPU Feature Discovery; label the kind node by hand instead.
kubectl label node "$NODE" nvidia.com/gpu.present=true --overwrite
helm repo add nvdp https://nvidia.github.io/k8s-device-plugin >/dev/null 2>&1 || true
helm repo update nvdp >/dev/null
helm upgrade --install nvdp nvdp/nvidia-device-plugin -n nvidia-device-plugin --create-namespace --wait
echo "Waiting for the node to advertise nvidia.com/gpu..."
for i in $(seq 60); do
  [ -n "$(kubectl get node "$NODE" -o jsonpath='{.status.allocatable.nvidia\.com/gpu}')" ] && break
  [ "$i" = 60 ] && { echo "No GPU after 3 min; check: kubectl logs -n nvidia-device-plugin ds/nvdp-nvidia-device-plugin"; exit 1; }
  sleep 3
done
kubectl get node "$NODE" -o jsonpath='{"nvidia.com/gpu: "}{.status.allocatable.nvidia\.com/gpu}{"\n"}'

"$(dirname "$0")/setup-local.sh"

# The TRT-LLM image is ~18 GB compressed; load it up front so a deployment doesn't sit in ContainerCreating.
# Pulled on the host rather than with crictl on the node: a single timed-out connection makes crictl discard
# every partial layer, while docker pull retries failed layers (and the loop retries the whole pull).
if [ -n "$PREPULL_IMAGE" ]; then
  echo "Pre-loading $PREPULL_IMAGE into the node (skip with PREPULL_IMAGE=)..."
  for i in 1 2 3 4 5; do
    docker pull "$PREPULL_IMAGE" && break
    [ "$i" = 5 ] && { echo "docker pull failed 5 times"; exit 1; }
    sleep 10
  done
  # Streamed into the node's containerd (the same import `kind load` runs): `kind load docker-image` first writes
  # the whole image as a tar to $TMPDIR, which is RAM-backed tmpfs on Fedora, and a 35 GB image exhausts memory.
  docker save "$PREPULL_IMAGE" | docker exec -i "$NODE" \
    ctr --namespace=k8s.io images import --digests --snapshotter=overlayfs -
fi

echo "Done. kubectl context is now kind-$CLUSTER. Run the app with Kubernetes__ShmSize=2Gi on this laptop."
