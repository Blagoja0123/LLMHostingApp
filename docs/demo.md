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
3. **Chat.** Pick the Ready deployment in the chat panel and send a prompt. The reply shows the backend, latency and
   token count.
4. **One GPU at a time.** Deploy a second GPU model while the first is running. It stays `Provisioning` with
   `Unschedulable: 0/1 nodes are available: 1 Insufficient nvidia.com/gpu`, and it starts by itself once you stop or
   delete the first. The GPU is shared by all users.
5. **Stop, start, retry.** *Stop* frees the GPU but keeps the deployment; *Start* brings it back. A Failed deployment
   shows *Retry*, which tears down the broken pod and starts again.
6. **API keys.** Create a key in the *API keys* card. It's shown once, with a ready-to-paste `curl` command. Your
   deployments' endpoints (`http://localhost:8888/d/{id}/v1`) accept only your keys, sent as
   `Authorization: Bearer <key>`, so any OpenAI client works with `base_url` set to the endpoint and `api_key` set to
   the key. Without a key, or with someone else's, the gateway answers 401. *Revoke* takes effect within a second or
   two.
7. **Validation.** Set GPUs to 3. The form shows the API's validation error (tensor parallelism needs 1, 2, 4 or 8).
8. **Delete.** Click Delete. The Deployment, Service, HTTPRoute and SecurityPolicy are removed, because the others are
   owned by the Deployment.

The same flow as a script, for all three backends in turn, ending with a summary table. It signs in as
`demo@example.com` (creating the account if needed; override with `DEMO_EMAIL` and `DEMO_PASSWORD`):

```
deploy/demo-all-backends.sh               # or: deploy/demo-all-backends.sh trtllm
```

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
