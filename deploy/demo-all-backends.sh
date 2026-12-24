#!/usr/bin/env bash
# Scripted version of the UI flow, one GPU engine at a time (the GPU fits one): create a deployment,
# wait for Ready, chat with it through the app's proxy, delete it, wait for Deleted. Needs run-demo.sh running.
# Usage: deploy/demo-all-backends.sh [vllm] [sglang] [trtllm]   (default: all three)
set -uo pipefail
API=${API:-http://localhost:5234}
MODEL=${MODEL:-Qwen/Qwen2.5-0.5B-Instruct}
READY_TIMEOUT=${READY_TIMEOUT:-900}
[ $# -gt 0 ] || set -- vllm sglang trtllm
command -v jq >/dev/null || { echo "jq is required"; exit 1; }
curl -sf "$API/" >/dev/null || { echo "API not reachable at $API: start deploy/run-demo.sh first"; exit 1; }

# Deployments belong to a user: sign in (creating the account the first time) and keep the cookie.
EMAIL=${DEMO_EMAIL:-demo@example.com}
PASSWORD=${DEMO_PASSWORD:-demo-password}
JAR=$(mktemp); trap 'rm -f "$JAR"' EXIT
api() { curl -b "$JAR" -c "$JAR" "$@"; }
creds="{\"email\":\"$EMAIL\",\"password\":\"$PASSWORD\"}"
api -sf -X POST "$API/auth/login" -H 'Content-Type: application/json' -d "$creds" >/dev/null ||
  api -sf -X POST "$API/auth/register" -H 'Content-Type: application/json' -d "$creds" >/dev/null ||
  { echo "Could not sign in as $EMAIL"; exit 1; }

declare -a SUMMARY
wait_for() {  # id, target status, timeout seconds -> prints each status change
  local id=$1 target=$2 timeout=$3 start=$SECONDS last="" status reason
  while (( SECONDS - start < timeout )); do
    read -r status reason < <(api -sf "$API/deployments/$id" | jq -r '[.status, (.statusReason // "")] | join(" ")')
    if [ "$status $reason" != "$last" ]; then
      printf '  %4ss  %s %s\n' $((SECONDS - start)) "$status" "$reason"; last="$status $reason"
    fi
    [ "$status" = "$target" ] && return 0
    [ "$status" = "Failed" ] && return 1
    sleep 3
  done
  echo "  timed out after ${timeout}s"; return 1
}

for backend in "$@"; do
  echo "=== $backend: $MODEL"
  id=$(api -sf -X POST "$API/deployments" -H 'Content-Type: application/json' \
         -d "{\"model\":\"$MODEL\",\"backend\":\"$backend\",\"maxModelLen\":2048,\"maxConcurrency\":4,\"gpuCount\":1}" | jq -r .id)
  [ -n "$id" ] && [ "$id" != null ] || { echo "  create failed"; SUMMARY+=("$backend - - FAIL(create)"); continue; }
  echo "  id $id"

  t0=$SECONDS; result=OK; latency=-
  if wait_for "$id" Ready "$READY_TIMEOUT"; then
    ready=$((SECONDS - t0))s
    chat=$(api -s -X POST "$API/deployments/$id/chat" -H 'Content-Type: application/json' \
             -d '{"prompt":"In one sentence, what is Kubernetes?","maxTokens":64}')
    if reply=$(jq -er .reply <<<"$chat" 2>/dev/null); then
      latency=$(jq -r .latencyMs <<<"$chat")ms
      echo "  reply ($latency): $reply"
    else
      echo "  chat failed: $chat"; result="FAIL(chat)"
    fi
  else
    ready=-; result="FAIL(ready)"
    kubectl logs "deploy/dep-$id" --tail=20 2>/dev/null | sed 's/^/  | /'
  fi

  api -sf -X DELETE "$API/deployments/$id" >/dev/null
  wait_for "$id" Deleted 180 >/dev/null || result="$result,FAIL(delete)"
  SUMMARY+=("$backend $ready $latency $result")
done

echo
{ echo "BACKEND READY_IN CHAT_LATENCY RESULT"; printf '%s\n' "${SUMMARY[@]}"; } | column -t
printf '%s\n' "${SUMMARY[@]}" | grep -q FAIL && exit 1 || exit 0
