# Redis Iris Agent Memory DevUI

This sample adapts Microsoft Agent Framework's official ASP.NET Core DevUI pattern to the Redis Iris integration. It provides an interactive browser chat, owner-scoped RAM inspection and cleanup endpoints, and an annotated structured-context model for a travel agency.

The hosted agent defaults to Agent Framework's in-memory session store. Set `REDIS_SESSION_CONNECTION_STRING` to use the optional `Redis.AgentFramework.SessionStore` package and persist framework sessions as native Redis JSON documents (Redis 7+ with JSON support). The new `redis-iris-devui:sessions:json:` prefix starts fresh sessions; older String snapshots are not migrated. The RAM identity is stored with the session so restoration reuses its original conversation history. Sessions are partitioned by authenticated identity in multi-user mode. See [session persistence](../../docs/modules/ROOT/pages/redis-session-store.adoc) for retention and concurrency behavior. The custom memory-edit proposal queue remains process-local, and this setting does not persist other hosting resources or add an A2A endpoint.

The Responses integration automatically loads the session by the DevUI conversation ID and saves it after a successful run, before reporting completion. Only new input is passed to the agent; RAM supplies its history. Failed or cancelled runs do not intentionally save partial state. The sample requires a conversation ID (created automatically by DevUI) and does not support background runs or `previous_response_id` chains. Hosting conversation records and response/transcript caches remain process-local, so this setting alone does not restore the UI conversation list after restarting the host.

## Code layout

Start with [`Program.cs`](Program.cs): it handles command-line exports, composes the host, and maps routes. The implementation is grouped by responsibility:

| Location | Responsibility |
| --- | --- |
| `Configuration/SampleOptions.cs` | Environment settings, defaults, and startup validation |
| `Hosting/` | Responses request capture and automatic agent session load/run/save |
| `Agent/` | Travel assistant registration, RAM/session identity, and authorized Context Retriever access |
| `Authentication/` | Local user directory, cookie/OIDC setup, validated claims, and delegated tokens |
| `Endpoints/` | Sign-in/sign-out, owner-scoped RAM inspection and cleanup, and context inspection |
| `Pages/SamplePages.cs` | Dashboard and local sign-in HTML |
| `Context/TravelContext.cs` | Annotated travel entities, compiled DataModel, and synthetic records |
| `Context/ContextExports.cs` | Credential-free model, seed, and user-profile CLI exports |
| `Diagnostics/SampleTelemetry.cs` | OpenTelemetry registration and optional console diagnostics |

The agent APIs and sample inspection/cleanup routes share one authorization group in `Program.cs`. Sign-in routes are mapped separately, and DevUI uses its own endpoint authorization hook. To change the agent's prompt or providers, start in `Agent/TravelAgentRegistration.cs`; to change a travel entity or seed record, start in `Context/TravelContext.cs`.

## Run

Start with the repository root `.env.example` and fill the RAM endpoint/store/key, model key, and Context Retriever endpoint/key in `.env.local`. Provision the travel surface and seed its synthetic records as described below before running DevUI. Then run:

```bash
test -f artifacts/context-retriever/redis-iris-travel-users.json &&
DEVUI_USERS_FILE="$PWD/artifacts/context-retriever/redis-iris-travel-users.json" \
  ./scripts/run-agent-memory-devui.sh
```

The native runner needs this explicit bundle path to select the seeded travelers
and enable multi-user authentication. Open [login](http://localhost:5080/login)
and use a local sign-in token from the generated bundle; keep that file private.

Open [http://localhost:5080](http://localhost:5080) for the sample dashboard or [http://localhost:5080/devui](http://localhost:5080/devui) for the Agent Framework DevUI.

## Inspect the structured travel model

The sample defines ordinary application POCOs for `Traveler`, `FlightReservation`, `HotelReservation`, and `TravelReceipt`. Their annotations compile at startup into the same deterministic DataModel accepted by `ctxctl surface create --datamodel`. Every entity maps its tag-indexed `tenant_id` and `traveler_id` fields through `acl_field_mappings`; stable entity IDs remain the storage-key components.

| Surface | Purpose |
| --- | --- |
| `/api/context/model` | Inspect or download the generated Context Retriever DataModel |
| `/api/context/examples` | Inspect import-ready synthetic POCO records and their foreign-key relationships |

Starting the DevUI does not perform administrative or data-loading operations. Surface deployment and demo-data seeding are explicit one-shot jobs.

The model can also be generated without Redis or OpenAI credentials:

```bash
dotnet run --project samples/RedisIrisDevUI -- --print-context-model
```

## Provision the managed Context Retriever surface

The optional one-shot Compose provisioner generates this model inside Docker, checks for a surface with the configured stable name, creates it when absent, and updates its DataModel when present. Add these values to the ignored `.env.local` file:

```dotenv
CONTEXT_RETRIEVER_ADMIN_URL="https://cloud.redis.io/context-surfaces"
CONTEXT_RETRIEVER_ADMIN_KEY="cs_admin_..."
CONTEXT_RETRIEVER_REDIS_ADDRESS="your-redis-host:port"
CONTEXT_RETRIEVER_REDIS_USERNAME="default"
CONTEXT_RETRIEVER_REDIS_PASSWORD="..."
CONTEXT_RETRIEVER_REDIS_TLS="true"
CONTEXT_RETRIEVER_SURFACE_NAME="redis-iris-travel-assistant"
```

Then run only the provisioner:

```bash
docker compose --profile context-retriever run --rm --build context-provisioner
```

The generated artifact is written to `artifacts/context-retriever/redis-iris-travel-context-model.json`. If exactly one surface with that name exists, its DataModel is updated by default so security mappings cannot remain stale. Set `CONTEXT_RETRIEVER_UPDATE_EXISTING=false` only when intentionally generating artifacts without applying them; duplicate names fail safely instead of selecting an arbitrary surface.

`CONTEXT_RETRIEVER_CREDENTIAL_MODE` controls credential creation. Its default, `local-users`, creates one traveler-scoped key per local demo user. Use `none` to create or update only the surface. Use `tenant-jwt` for the delegated-JWT test: it creates one tenant-scoped key, writes it to the ignored `redis-iris-travel-tenant-agent.json` artifact with mode `0600`, and relies on the delegated JWT's `traveler_id` claim for the narrower user boundary.

The administrative URL/key above are control-plane credentials. Do not use the regional runtime URL ending in `/mcp` as `CONTEXT_RETRIEVER_ADMIN_URL`. The DevUI's runtime Context Retriever provider separately needs that MCP endpoint and a least-privilege agent key. The Redis connection identifies the data source from which the managed surface generates its tools.

## Seed the synthetic travel context

After the surface exists, run the one-shot seeder with the same admin URL, admin key, and stable surface name:

```bash
docker compose --profile context-retriever run --rm --build context-seeder
```

The seeder generates `artifacts/context-retriever/redis-iris-travel-context-seed.json` from the sample's POCO instances, resolves exactly one surface by name, and imports `Traveler`, `FlightReservation`, `HotelReservation`, and `TravelReceipt` separately. It includes two travelers so access isolation can be tested. Stable composite keys and `on_conflict=overwrite` make repeated runs safe. A missing surface, duplicate surface names, validation error, or partial import causes the job to fail.

Context Retriever access tags must use the same `tenant_id` and `traveler_id` names. The POCOs declare `AccessTag` on both fields, causing the generated surface model to mark them for server-side ACL filtering; an ordinary TAG index or a model-supplied filter alone is not an authorization boundary.

The surface keeps `tenant_id` and `traveler_id` available as ordinary model-visible query predicates. Context Retriever independently intersects those predicates with the agent key's server-side access tags, so a filter narrows retrieval but does not define authorization. The DevUI's trusted access resolver still binds `get_traveler_by_id.id` to the authenticated user's domain traveler ID; that argument is removed from the model-visible schema and injected immediately before execution. The local sample's traveler-scoped agent key provides the server authorization boundary. The separate composite RAM owner ID is never accepted as a Context Retriever entity identifier.

Identity values have deliberately separate jobs. `traveler_id` is the canonical domain and conversational actor ID used by Context Retriever, Cognito claims, bound tool arguments, and restored message authors. RAM's length-prefixed composite owner exists only as a tenant-safe storage partition. The history provider rewrites legacy RAM user-event actors to the canonical traveler ID before messages reach the model, so values such as `17-redis-travel-demo-12-traveler-001` cannot be mistaken for an entity ID.

The records are synthetic demonstration data. Production applications should ingest authoritative records through an appropriately authenticated system-of-record workflow rather than ship the admin key with the application.

Single-user mode can use the surface's runtime credential directly from `.env.local`:

```dotenv
REDIS_IRIS_CONTEXT_RETRIEVER_MCP_ENDPOINT="https://your-context-retriever-mcp-endpoint/mcp"
REDIS_IRIS_CONTEXT_RETRIEVER_AGENT_KEY="cs_agent_..."
REDIS_IRIS_CONTEXT_RETRIEVER_CREDENTIAL_VERSION="environment-v1"
```

The agent key must belong to the provisioned travel surface. The optional non-secret credential version lets a rotated key establish a fresh cached MCP session. The admin key is not passed to the DevUI connector.

## Demonstrate multi-user isolation

The one-shot `context-provisioner` creates one explicitly scoped agent key per demo traveler. This is the supported local path and does not depend on the managed service's preview IdP configuration. The application selects credentials only from its authenticated server-side user directory; neither the model nor the browser receives an agent key.

Run the provisioner before starting DevUI:

```bash
docker compose --profile context-retriever run --rm context-provisioner
docker compose up --build -d devui
```

The provisioner writes the scoped keys and independent high-entropy DevUI sign-in tokens to `artifacts/context-retriever/redis-iris-travel-users.json` with mode `0600`. The DevUI container mounts that bundle read-only and enables multi-user mode automatically. To retrieve a local sign-in token, inspect the ignored credential file directly; do not commit or share it. Because the control plane only returns a full agent key at creation time, deleting the bundle requires explicitly deleting or rotating the corresponding managed agents before generating replacements.

When this setting contains at least two users, the sample enables cookie authentication and Agent Framework session isolation. Open `/login`, enter one user’s local token, and then use DevUI normally. The authenticated server-side mapping supplies all of the following; none are accepted from model tool arguments:

- Agent Framework isolation key: `tenant_id:traveler_id`
- RAM tenant and actor identity, with a storage-safe length-prefixed owner derived from `tenant_id` and `traveler_id`
- Context Retriever access-profile ID and traveler-scoped agent key
- Filtering for the `/api/context/examples` inspection endpoint

Sign out before testing the second traveler. The provisioned keys are distinct and carry different `traveler_id` access tags. For a deployable delegated-JWT example backed by Cognito, see [`infra/aws-cognito-jwt`](../../infra/aws-cognito-jwt/README.md). Runtime application instances should never receive Context Retriever administrative credentials.

## Optional Cognito delegated-JWT mode

The development sign-in-token flow above remains the default. To exercise real delegated JWT authorization instead, deploy [`infra/aws-cognito-jwt`](../../infra/aws-cognito-jwt/README.md), configure the Context Retriever surface to trust the emitted issuer/JWKS/audience, and add the following non-secret Terraform outputs to `.env.local`:

```bash
terraform -chdir=infra/aws-cognito-jwt output -json devui_oidc_environment
```

The corresponding environment names are:

```dotenv
DEVUI_AUTH_MODE="oidc"
DEVUI_OIDC_AUTHORITY="https://cognito-idp.us-east-1.amazonaws.com/<user-pool-id>"
DEVUI_OIDC_CLIENT_ID="<public-application-client-id>"
DEVUI_OIDC_AUDIENCE="https://redis-iris-context-retriever"
DEVUI_OIDC_CONTEXT_SCOPE="https://redis-iris-context-retriever/context.read"
DEVUI_OIDC_LOGOUT_ENDPOINT="https://<domain-prefix>.auth.us-east-1.amazoncognito.com/logout"
DEVUI_OIDC_POST_LOGOUT_REDIRECT_URI="http://localhost:5080/"
DEVUI_ENABLE_ACCESS_TOKEN_INSPECTOR="false"
REDIS_IRIS_CONTEXT_RETRIEVER_AGENT_KEY="<tenant-scoped-agent-key>"
REDIS_IRIS_CONTEXT_RETRIEVER_CREDENTIAL_VERSION="<tenant-agent-id-or-rotation-version>"
```

Compose passes these values through its existing `.env.local` file; no Compose changes are required. Open <http://localhost:5080/login> and authenticate with a provisioned Cognito demo user. The application uses authorization code + PKCE, validates the access token independently of the ID token, and obtains the exact `tenant_id` and `traveler_id` from that validated access token. It sends the tenant agent key as `X-API-Key` and the access token as `Authorization: Bearer` when proxying MCP calls. Neither credential is exposed to the model.

For a side-by-side local configuration that does not change the default `.env.local` token mode, provision the JWT surface with `CONTEXT_RETRIEVER_CREDENTIAL_MODE=tenant-jwt`, deploy the Terraform, and generate the ignored environment overlay:

```bash
./scripts/configure-devui-jwt-env.sh
docker compose -f compose.yaml -f compose.jwt.yaml up --detach --build
```

The overlay reads non-secret OIDC values from Terraform state and the tenant agent key from `artifacts/context-retriever-jwt/redis-iris-travel-tenant-agent.json`; it writes `.env.jwt.local` with mode `0600`. Run ordinary `docker compose up --detach --build` to return to the default local-token configuration.

The generated JWT demo overlay enables the development-only `/debug/jwt` route. It requires the authenticated session cookie and returns the exact delegated bearer token together with its decoded header and claims. Responses are marked `no-store`. Disable `DEVUI_ENABLE_ACCESS_TOKEN_INSPECTOR` after inspection, and never enable this route in a production application.

To download a fresh token for local diagnostics, open `/debug/jwt/fresh` in each user's browser. This starts a new authorization-code flow and then downloads `delegated-jwt.json` from the updated authenticated session. Rename each download for its user; do not save an old inspector tab, which can still display an expired token. Keep these files private and delete them after testing. OIDC sign-in lands on the sample dashboard (`/`), with **Sign out** at the top and a link to the chat UI.

To enable delegated RAM authentication as well, set
`REDIS_IRIS_RAM_DELEGATED_AUTH=true`. The RAM deployment must trust the token's
issuer and audience and enable ownership enforcement. The sample forwards the
validated access token alongside the RAM agent key and uses Cognito `sub` as the
owner of new personal memories. See the [security model](../../SECURITY.md#delegated-ram-user-authentication).

OIDC authentication tickets are process-local in this sample. Agent Framework snapshots are also process-local unless `REDIS_SESSION_CONNECTION_STRING` is configured; hosting conversation records remain process-local either way. The raw OAuth tokens stay in the server-side ticket store; the browser receives only an opaque HTTP-only cookie. The cookie expires with the 15-minute Cognito token, after which the user signs in again. Remove `DEVUI_AUTH_MODE` (or set it back to `token`) to return to the normal local-token flow.

## Run the Docker observability demo

The repository-level Compose stack builds the DevUI and exports connector metrics and traces over OTLP to a local OpenTelemetry Collector:

```bash
docker compose up --build
```

The stack reads Redis Cloud and OpenAI credentials from the ignored `.env.local` file. It does not bake that file into the application image.
Docker bridge traffic requires DevUI's remote-access option, so Compose enables it while binding every published port to `127.0.0.1`. The non-container runner retains DevUI's loopback-only default.

| Surface | URL | Purpose |
| --- | --- | --- |
| DevUI | <http://localhost:5080/devui> | Exercise short- and long-term memory |
| Context status | <http://localhost:5080/api/context/status> | Confirm lazy MCP initialization and an active authorized session |
| Grafana | <http://localhost:3000/d/redis-iris-agent-memory> | View the provisioned Agent Memory metrics dashboard |
| Jaeger | <http://localhost:16686> | Inspect `redis-iris-devui` traces |
| Prometheus | <http://localhost:9090> | Query the raw exported metric series |

Generate some traffic in DevUI, allow one metrics export interval, then select the `redis-iris-devui` service in Jaeger. Grafana is configured for anonymous local viewing. Stop the stack with `docker compose down`; add `--volumes` only when you also want to discard the local Prometheus and Grafana data.

Jaeger stores and visualizes traces. Metrics travel over the same OTLP connection but are exposed by the Collector for Prometheus and visualized in Grafana.

The runner loads the existing Redis Cloud and OpenAI settings from `.env.local`. Optional settings are:

```dotenv
OPENAI_MODEL="gpt-4.1-mini"
SAMPLE_OWNER_ID="redis-iris-devui-shopper"
REDIS_IRIS_SHORT_TERM_WINDOW="4"
REDIS_IRIS_DEMO_TELEMETRY="false"
```

## Intent routing

Add a second DevUI agent that classifies turns with Iris and dispatches to native
flight and hotel specialists. Each specialist uses the same authorized RAM and
Context Retriever providers as the original assistant, with its own session and
RAM history. Long-term recall remains shared within the current caller's owner
scope. The router itself does not write RAM events.

First follow the [standalone Intent Router sample](../RedisIrisIntentRouting/README.md)
to configure a dedicated router and create the travel intents:

```bash
./scripts/run-intent-routing-demo.sh seed my_travel_demo
./scripts/run-intent-routing-demo.sh match "Change my flight"
```

Then add the following to the repository root `.env.local`, alongside the DevUI's
existing RAM, Context Retriever, and OpenAI configuration:

```dotenv
DEVUI_INTENT_ROUTING_ENABLED=true
IRIS_INTENT_ROUTER_URL="https://your-router-service"
IRIS_INTENT_ROUTER_ID="rtr_..."
IRIS_INTENT_ROUTER_API_KEY="..."
```

Restart the runner or recreate the Compose service after changing settings. Open
the dashboard for example queries, then choose **redis-iris-travel-router** in
DevUI. Try “Change my flight”, “Find my hotel reservation”, and a flight question
again in the same conversation. The original **redis-iris-travel-assistant** stays
available for comparison. Each turn is classified afresh; include the topic in
follow-ups. No match or an ambiguous match selects `general`; unknown targets and
service failures fail the request. Thresholds and matching depend on the intents
you configured, not just the example wording.

The routed agent uses the same caller-isolated session persistence as the original
assistant, including `REDIS_SESSION_CONNECTION_STRING` when configured. Its
specialist sessions are saved together after successful runs. In-memory snapshots
are lost on restart. Specialists share the current caller's tool permissions;
their instructions describe roles, not separate authorization boundaries.

In Jaeger, inspect `intent.route` spans and their `redis.iris.routing.reason` tag,
along with Iris matching and specialist spans. The console sample's `match`
command displays candidate targets and scores without a model call. DevUI uses
only the read key and never creates or deletes intents; `seed`/`delete` are
separate, explicit console commands. Remove the write key from the DevUI process
environment if you use a separate runtime profile. Routing is disabled by default.

## Demonstrate both memory tiers

1. Start a DevUI conversation and tell the agent your name and several travel preferences.
2. Continue that conversation. RAM durably retains the complete session while the model receives the configured recent-message window.
3. Open `/api/ram` to see the trusted owner, generated RAM session IDs, and promoted long-term memories.
4. Open `/api/ram/sessions/{sessionId}` to inspect a session's events and managed summary.
5. After RAM's asynchronous promotion runs, create a new DevUI conversation and ask what the agent remembers.
6. After running `context-seeder`, ask for flight `IRIS42`, hotel reservation `HTL-6379`, or Avery Morgan's receipts and inspect `/api/context/status` plus the Context Retriever spans in Jaeger.

The application also prints `RAM USER` and `RAM SESSION` when it assigns a new Agent Framework session to RAM.

For recall troubleshooting, `RedisIrisMemoryProvider` logs the number of long-term memory records returned by each search. Query text, identity, memory IDs, and memory content are not logged.

## Clear the demo owner

Cleanup requires an exact owner confirmation and deletes only that owner's sessions and long-term memories:

```bash
curl -X DELETE 'http://localhost:5080/api/ram?confirm=redis-iris-devui-shopper'
```

This is deliberately a local-development sample. It refuses to start outside the ASP.NET Core `Development` environment. A production application must authenticate callers and derive the owner and tenant from trusted claims rather than a shared environment variable.

## Safari on HTTP localhost

The local OIDC flow uses an authorization-code GET callback. In Development, nonce and correlation cookies use `SameSite=Lax` without `Secure` only for HTTP loopback hosts, because older Safari versions reject Secure cookies on HTTP localhost. HTTPS and non-loopback requests retain the framework's Secure cookie defaults. Correlation, nonce validation, and PKCE remain enabled.

Start each sign-in from `http://localhost:5080/login` in the browser that will complete it. Do not copy a Cognito login URL between browsers or reuse a completed callback. A missing or expired login cookie leads to a safe retry page. Restarting this sample clears the server-side ticket store and requires a fresh sign-in.

### Self-managed Agent Memory routes

Set `REDIS_IRIS_API_MODE=Iris` for deployments exposing `/iris/data/v1/agent-memory/stores/{storeId}`. Set `REDIS_IRIS_ENDPOINT` to the service base URL (for example, `http://localhost:9000` for a local port-forward), without the API route. HTTPS is required beyond loopback. The default, `Legacy`, preserves the original `/v1/stores` contract. Choose the mode based on the deployed API; current managed deployments may also expose the Iris contract.

## Create and edit long-term memories

Set `REDIS_IRIS_API_MODE=Iris` and open `/memories` from the dashboard. New memory
and Edit use the signed-in user's scope. The editor supports text, topics, and
registered custom-type attributes. A concurrent edit keeps your draft; choose
**Compare with latest**, review the current record, and then save the reconciled
change. Document-managed content is read-only. Creation and editing require a
current Iris server; safe edits additionally require revisions.

Set `REDIS_IRIS_MEMORY_TOOLS_ENABLED=true` to enable chat proposals. Ask the agent
to remember a fact or correct a preference, then open `/memories` and select
**Refresh proposals**. Review the exact text and select **Save proposal**. The
agent does not save a proposal itself. Ordinary session extraction remains
configured independently on the server.

Proposals are private to the authenticated identity, expire after 15 minutes, and
are lost on sample restart. Duplicate saves reuse the original request identity.
If a connection fails after dispatch, retry the same proposal. Custom attribute
edits use full replacement while retaining other reviewed fields. Credentials are
never sent to the browser, and mutation routes require an antiforgery token.
