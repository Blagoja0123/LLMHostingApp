# Why Envoy Gateway (and the Gateway API) for model endpoints

Every model deployment gets a public endpoint, `/d/<id>/v1/...`. `KubernetesOrchestrator` creates it at runtime as an
`HTTPRoute` attached to one shared `Gateway` (`llm-gateway`, see `deploy/gateway.yaml`), served by
[Envoy Gateway](https://gateway.envoyproxy.io). This note explains that choice over the simpler-looking options:
plain Kubernetes Ingress, NGINX, or a container proxy such as Traefik.

## The real decision is Gateway API vs Ingress

Envoy Gateway is one *implementation* of the Kubernetes Gateway API. Traefik and NGINX (NGINX Gateway Fabric) also
implement it. The most important choice was the API the orchestrator writes to, and Envoy came second. The app only
depends on the standard `gateway.networking.k8s.io/v1` objects, so the proxy underneath can be swapped without code
changes.

The Gateway API wins over Ingress for this app because:

- **Prefix rewriting is part of the standard.** Each route strips `/d/<id>` before forwarding (`URLRewrite` with
  `ReplacePrefixMatch: /`), so the engine sees the plain `/v1/chat/completions` it expects. Ingress has no rewrite
  field. With ingress-nginx you need the controller-specific `nginx.ingress.kubernetes.io/rewrite-target` annotation plus
  a regex path, which is not portable and is easy to get subtly wrong.
- **The roles are split cleanly.** The platform owns one `Gateway` (listeners, TLS, which namespaces may attach). The app
  creates and deletes only small per-deployment `HTTPRoute`s, and each route is owned by its `Deployment`
  (`ownerReferences`), so deleting a model garbage-collects its route. With Ingress, every app-created object can also
  change host and TLS settings.
- **Status is per route.** An `HTTPRoute` reports whether its parent Gateway accepted it and whether its backend resolved.
  That is useful for surfacing "endpoint not routable" alongside the pod status.
- **Ingress is effectively frozen.** The Ingress API gets no new features, and the community **ingress-nginx** controller
  was retired by Kubernetes SIG Network (announced November 2025, with best-effort maintenance ending in March 2026). New
  work belongs on the Gateway API.

## Why Envoy specifically, for LLM traffic

LLM inference traffic is unlike typical web traffic. Responses stream token by token for tens of seconds, request cost
varies wildly, and the best backend depends on engine state (queue depth, KV cache). Envoy handles this well:

- **Streaming and long requests.** Envoy proxies server-sent events (`stream: true`) without buffering and lets you set
  per-route timeouts. A chat completion that streams for two minutes must not be cut off by a 60 s default proxy timeout.
- **Routes change without reloads.** Routes come and go every time a user deploys or deletes a model. Envoy receives
  config over xDS and applies it live without dropping open connections. NGINX-based controllers have historically needed
  config reloads for many kinds of change, which is a poor fit for routes that churn at runtime.
- **The inference ecosystem is built on Envoy.** The
  [Gateway API Inference Extension](https://gateway-api-inference-extension.sigs.k8s.io/) (`InferencePool`, plus an
  endpoint picker that routes by queue length and KV-cache or prefix affinity, as used by llm-d) is implemented first and
  most fully by Envoy-based gateways. Those include Envoy Gateway, kgateway and Istio, using Envoy's `ext_proc` hook.
  [Envoy AI Gateway](https://aigateway.envoyproxy.io/) builds on Envoy Gateway to add token-based rate limiting, usage
  accounting and model-name routing. These are the obvious next steps for this app once a model runs more than one
  replica or tenants need quotas, and on Envoy they need no proxy migration.
- **It is already in the dev setup.** The simulator backend (`llm-d-inference-sim`) comes from the same llm-d ecosystem,
  which assumes an Envoy-based gateway in front.

## The alternatives, fairly

| Option | Where it's good | Why not here |
|---|---|---|
| **Ingress + ingress-nginx** | Simplest and well known; fine for a few static services | Rewrites need controller-specific annotations; the controller is retired; reloads on route churn; no path to inference-aware routing |
| **NGINX Gateway Fabric** | Gateway API compliant, NGINX data plane | A reasonable second choice. Smaller inference-extension and AI-gateway ecosystem than Envoy |
| **Traefik** (as a Gateway API controller) | Lightweight, dynamic config, great developer experience, good fit for small clusters | Would work for today's routing. Fewer LLM-specific features (inference pools, token-based rate limits) |
| **A container proxy we configure ourselves** (Traefik, Caddy or NGINX fed by the app) | No CRDs, total control | The app would have to own proxy config generation, reloads, HA and health checks. The orchestrator already speaks Kubernetes, and the Gateway API gives all of this declaratively |

## Costs of this choice

- **More moving parts.** There is a control plane (`envoy-gateway`) plus a proxy Deployment per Gateway, and a set of
  CRDs. That is heavier than a single Traefik pod.
- **Learning curve.** Envoy config is verbose when you go beyond the Gateway API, through Envoy Gateway's own policies
  (`BackendTrafficPolicy`, `ClientTrafficPolicy`).
- **Local quirks.** On kind the Gateway never becomes `Programmed`, because there is no LoadBalancer, so traffic goes
  through `deploy/port-forward.sh`. Every LoadBalancer-backed gateway has the same problem on kind; it is not specific to
  Envoy.

If the app only ever served one replica per model with no quotas, Traefik behind the same Gateway API objects would be
perfectly adequate, and switching is a `GatewayClass` change. Envoy Gateway is chosen because it removes the need to
migrate later, when inference-aware load balancing and token-based limits become requirements.
