# End-to-end demo: UI → GPU engine

A browser page that deploys a model on vLLM, SGLang or TensorRT-LLM, shows the deployment's status as it comes up, and
then chats with the model through the Envoy gateway.

```
browser ──► Web app (:5234) ──► Postgres          (desired state)
              │  Reconciler ──► Kubernetes API ──► Deployment + Service + HTTPRoute
              │                                       │
              └─ /deployments/{id}/chat ──► Envoy Gateway (:8888) ──► /d/{id}/v1/chat/completions ──► engine pod (GPU)
```

## One-time setup

1. GPU kind cluster: `deploy/setup-gpu-kind.sh`. Run the host prerequisites listed at the top of the script first.
2. Engine images: `deploy/preload-images.sh`. This pulls and loads all three images, about 45 GB of downloads. To load
   only some of them, run e.g. `deploy/preload-images.sh vllm`. Without a preload, the first deployment of a backend sits
   in `ContainerCreating` while the node pulls the image, and a large pull can fail halfway.

## Run it

```
deploy/run-demo.sh            # port-forward + app; Ctrl-C stops both
```

Open http://localhost:5234 and do the following:

1. **Sign in.** Enter an email and a password of at least 8 characters, then click *Create account* the first time and
   *Sign in* after that. Each user sees and controls only their own deployments; someone else's deployment answers 404.
   Deployments created before accounts existed have no owner, so they show up for nobody (the reconciler still runs
   them; remove them from the database if they're in the way).
2. **Deploy.** Keep `Qwen/Qwen2.5-0.5B-Instruct`, pick a backend and click Deploy. The row goes
   `Pending → Provisioning → Loading → Ready`, and the reason column shows what Kubernetes is doing
   (`ContainerCreating`, then nothing while the model loads). Approximate time to Ready on an RTX 4060 with the image
   preloaded: vLLM about 1–2 min, SGLang about 1–2 min, TRT-LLM about 2–4 min. The first run of each backend also
   downloads the model from Hugging Face.
3. **Details.** Click *Details* on a row. The engine's logs (health-check lines hidden by default) and a few metrics
   refresh every 3 s:
   - running and waiting requests, KV cache used, tokens/s;
   - average time to first token and average request time;
   - totals since the engine started.

   Logs are there from the moment the container starts, so you can watch a model download or see why a deployment
   failed. A crash-looping engine shows its previous run, where the error is. TRT-LLM doesn't report running/waiting
   requests or KV cache use, so those show "—".
4. **Chat.** Pick the Ready deployment in the chat panel and send a prompt. The reply shows the backend, latency and
   token count.
5. **One GPU at a time.** Deploy a second GPU model while the first is running. It stays `Provisioning` with
   `Unschedulable: 0/1 nodes are available: 1 Insufficient nvidia.com/gpu`, and it starts by itself once you stop or
   delete the first. The GPU is shared by all users.
6. **Stop, start, retry.** *Stop* frees the GPU but keeps the deployment; *Start* brings it back. A Failed deployment
   shows *Retry*, which tears down the broken pod and starts again.
7. **API keys.** Create a key in the *API keys* card. It's shown once, with a ready-to-paste `curl` command. Your
   deployments' endpoints (`http://localhost:8888/d/{id}/v1`) accept only your keys, sent as
   `Authorization: Bearer <key>`, so any OpenAI client works with `base_url` set to the endpoint and `api_key` set to
   the key. Without a key, or with someone else's, the gateway answers 401. *Revoke* takes effect within a second or
   two.
8. **Validation.** Set GPUs to 3. The form shows the API's validation error (tensor parallelism needs 1, 2, 4 or 8).
   The model is looked up on Hugging Face before deploying:
   - **Typo:** a misspelled model is rejected straight away.
   - **Too big:** a model that can't fit is rejected with an estimate, e.g. `Qwen/Qwen2.5-7B-Instruct` needs about
     15 GiB.
   - **Gated:** for a model like Llama, you're asked for your Hugging Face token. Save it in the *Hugging Face token*
     card.
9. **Delete.** Click Delete. The Deployment, Service, HTTPRoute and SecurityPolicy are removed, because the others are
   owned by the Deployment.

The same flow as a script, for all three backends in turn, ending with a summary table. It signs in as
`demo@example.com` (creating the account if needed; override with `DEMO_EMAIL` and `DEMO_PASSWORD`):

```
deploy/demo-all-backends.sh               # or: deploy/demo-all-backends.sh trtllm
```

## Logs and metrics

- `GET /deployments/{id}/logs?tail=N` (10–2000 lines) reads the engine container's log from Kubernetes.
- `GET /deployments/{id}/metrics` fetches the engine's Prometheus metrics through the gateway with the app's own key,
  and reduces them to a few numbers. The metrics are at `/metrics` on vLLM and SGLang (started with
  `--enable-metrics`), and at `/prometheus/metrics` on TRT-LLM (started with `return_perf_metrics: true`).
- Both are owner-only, like every `/deployments` route. Deployment owners can also scrape the engine's raw metrics
  themselves at `http://localhost:8888/d/{id}/metrics` with an API key.

## Limits, model checks and the model cache

The `Hosting` settings (`appsettings.json`, or `Hosting__X` environment variables):

| Setting | Default | Effect |
|---|---|---|
| `MaxGpus` | none | GPUs all deployments may hold; extra ones queue as Pending (`run-demo.sh`: 1) |
| `MaxGpusPerUser` | none | GPUs one user's deployments may hold; Stopped ones don't count, and Start is refused over the limit |
| `MaxDeploymentsPerUser` | 10 | Deployments per user, stopped ones included |
| `GpuMemoryGiB` | none | Memory of one GPU; when set, models that won't fit are rejected (`run-demo.sh`: 8) |

- **Fit estimate:** weights (from the Hub's safetensors metadata, 16-bit, or half a byte per parameter for AWQ/GPTQ)
  + KV cache for one sequence of Max len tokens + about 1 GiB of runtime per GPU, compared with 90% of GPU memory.
  It's a guard against obvious misses, not a guarantee. If the Hub can't be reached, deploying isn't blocked.
- **Hugging Face token:** each user's token lives in the Secret `llm-hf-{userId}`. Their GPU engines get it as
  `HF_TOKEN` (optional, so models without one work).
- **Model cache:** GPU engines mount the PVC `llm-model-cache` (`deploy/model-cache.yaml`) at `/cache`, with
  `HF_HOME=/cache/huggingface`, so a model is downloaded once and Stop → Start doesn't fetch it again. On kind it's a
  local-path volume on the node; with several nodes, use a ReadWriteMany storage class. Set
  `Kubernetes__ModelCacheClaim=` (empty) to turn it off. Deployments created before the cache existed pick it up after
  a Stop → Start.
- **The cache is shared:** gated weights one user downloaded are on the volume, and another user's deployment of the
  same model would load them without a token.

## How the gateway checks keys

Envoy Gateway checks keys itself; requests without a valid key never reach an engine.

- **Per user:** each user's keys live in a Kubernetes Secret, `llm-keys-{userId}` (key id → key). The database stores
  only each key's name and first characters.
- **Per deployment:** each deployment gets a `SecurityPolicy` (`apiKeyAuth`) on its HTTPRoute. It accepts the owner's
  Secret plus `llm-keys-platform`, the app's own key used by the chat panel. The key is stripped before the request is
  forwarded, so engines never see it. The policy is created before the route, and it's removed along with the
  deployment.
- **Existing deployments:** on startup the app re-applies every running deployment once, so deployments created before
  this feature get their policy too.
- **Limitation:** if the cluster is recreated, the Secrets are gone. Users then need to create new keys.

## Without a GPU

`Orchestrator=Fake` runs the same UI and state machine with no cluster. Deployments become Ready after about 10 s, and
chat returns a "gateway unreachable" error because no engine exists:

```
Orchestrator=Fake ConnectionStrings__Deployments="Host=localhost;Port=5433;Database=llmhosting_fake;Username=postgres;Password=dev" \
  dotnet run --project Web --launch-profile http
```

## Known quirks (local kind)

- **Image pulls fail with `server misbehaving` after a reboot:** the node lost its DNS. Fix it with
  `docker restart llm-gpu-control-plane`.
- **The Gateway stays `Programmed=False`:** kind has no LoadBalancer. This is expected, and traffic goes through
  `deploy/port-forward.sh`.
- **The device plugin crashes with "too many open files":** raise `fs.inotify.max_user_instances` to 512 (see
  `setup-gpu-kind.sh`).
- **Separate database:** the demo uses its own database (`llmhosting_gpu`). Otherwise the reconciler would recreate
  deployments recorded for another cluster on this one.
