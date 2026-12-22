# Intent Router integration hooks

Three runnable alternatives to an agent that routes to specialist agents. They
use the repository's pinned Agent Framework **1.19.0**. Middleware and model routing
use public APIs in `Redis.Iris.AgentFramework`; the workflow remains a sample.

| Mode | Native extension point | What the example demonstrates |
| --- | --- | --- |
| `workflow` | `Executor<TInput,TOutput>` and `WorkflowBuilder.AddSwitch` | Classify once, then branch to ordinary C# reservation lookup, an agent for planning, or a clarification response. |
| `middleware` | `AIAgent.AsBuilder().UseRedisIntentRouting(...)` | Return a direct response without invoking the model, or add intent metadata and instructions to cloned per-run options. |
| `models` | `RedisIntentRoutingChatClient` | Select a registered model client per user turn while retaining one agent, one transcript, and the same model through its tool loop. |

These examples do not implement capability or Playbook discovery.

## Run offline

From the repository root:

```bash
./scripts/run-intent-routing-hooks.sh all
./scripts/run-intent-routing-hooks.sh workflow
./scripts/run-intent-routing-hooks.sh middleware
./scripts/run-intent-routing-hooks.sh models
# Optional single query:
./scripts/run-intent-routing-hooks.sh workflow "Find my hotel reservation"
```

Offline is the default, even if your shell has live credentials. The runner does
not read `.env.local` unless you specify `--live`. Fixed matcher/model fixtures
exercise the actual framework executors, middleware, sessions, streaming, and
function-calling loop without connecting to Iris or OpenAI. The fixtures are not
semantic matching or model-quality demonstrations.

With no query supplied, each mode runs reservation, planning, and unmatched
requests. Conversation examples alternate `RunAsync` and `RunStreamingAsync`.
The model fixture requests `get_demo_booking` on reservation turns, so the real
framework makes two model calls but only one classification call for that turn.

## Where to look

- [IntentWorkflow.cs](IntentWorkflow.cs): `ClassifyExecutor.HandleAsync` emits a
  typed `RoutedRequest`. `AddSwitch` dispatches it to exactly one branch. Only the
  planning branch calls a model. Reservation data is synthetic ordinary C# code.
- [HookConfiguration.cs](HookConfiguration.cs): travel-specific target registries,
  direct reservation response, per-run instructions, and fast/planner model mapping.
  `Program.cs` registers middleware with `UseRedisIntentRouting` and constructs
  `RedisIntentRoutingChatClient` directly from the library.
- [RedisIntentSelector](../../src/Redis.Iris.AgentFramework/RedisIntentSelector.cs):
  shared matching, ambiguity, fallback, target validation, and authorization.
  This sample uses `topic` targets with `reservation`, `planning`, and `general`
  references. A miss, missing text, or top-two score gap of at most `0.05` selects
  `general`. Unrecognized failures and invalid targets fail closed.
- [Public API guide](../../docs/modules/ROOT/pages/intent-router.adoc): standalone
  middleware and model-routing examples, policy hooks, and lifecycle behavior.

Middleware places a `RedisIntentRoutingDecision` under
`RedisIntentMiddlewareOptions.DecisionPropertyName` in forwarded run options.
Options are cloned before host callbacks and forwarding. Direct handlers bypass
inner-agent history; forwarded streams remain unbuffered.

Model selection uses the original invocation, not accumulated history or tool
output. One selection covers its complete tool loop, and the next turn gets a
fresh decision. Host-registered profiles supply explicit model IDs. Clients are
owned and disposed by the host.

## Run against Iris and OpenAI

Use a dedicated router for these examples. They use **`topic` targets**, not the
`agent` targets in the earlier notebook and specialist-routing sample. Iris
allows application-defined target types; the sample accepts only
`topic/reservation` and `topic/planning` and maps them to fixed local behavior.
See [Iris target semantics](https://redis.io/docs/latest/develop/ai/context-engine/intent-router/concepts/#targets).

Configure the repository root `.env.local`:

```dotenv
IRIS_INTENT_ROUTER_URL="https://your-router-service"
IRIS_INTENT_ROUTER_ID="rtr_..."
IRIS_INTENT_ROUTER_API_KEY="..."
IRIS_INTENT_ROUTER_WRITE_API_KEY="..."
OPENAI_API_KEY="..."
OPENAI_MODEL="gpt-4.1-mini"
# Optional: choose real model names available to your account.
# OPENAI_MODEL_FAST="..."
# OPENAI_MODEL_PLANNER="..."
```

Both model profiles default to `OPENAI_MODEL`, which itself defaults to
`gpt-4.1-mini`. Set different profile values to demonstrate live model switching.
The mapping is a business policy (reservation → fast, planning → planner), not a
claim that intent scores measure reasoning complexity or model quality. Both
clients must support the tools and options you configure. The live workflow and
middleware examples also use these clients; no model call occurs on their direct
reservation path, although the sample host requires OpenAI configuration at startup.

```bash
# Explicit authoring: two create-only writes, using the write key.
./scripts/run-intent-routing-hooks.sh seed my_hooks_demo --live

# Read-only Iris matching; model branches can incur OpenAI usage.
./scripts/run-intent-routing-hooks.sh all --live
./scripts/run-intent-routing-hooks.sh models --live "Plan a multi-city trip"

# Explicit cleanup: deletes only my_hooks_demo_reservation and my_hooks_demo_planning.
./scripts/run-intent-routing-hooks.sh delete my_hooks_demo --live
```

Seeding is not transactional and refuses to replace existing names. After a
partial seed, inspect the router and clean up only this demo's names before
retrying. Retain the prefix for cleanup. A prefix does not isolate matching:
every intent in the router can participate, and duplicate examples under multiple
prefixes can produce ambiguous results. Neither authoring command provisions or
deletes a router.

`REDIS_IRIS_ENV_FILE` can select another trusted shell configuration file. As with
the existing Bash sample runners, sourcing the file replaces matching environment
values. Direct `dotnet run --project samples/RedisIrisIntentRoutingHooks -- ...`
uses process environment variables and does not load a file.

## Behavior and boundaries

The workflow processes independent typed requests and creates a new planning
session for each. It does not demonstrate approvals, checkpoint persistence, or
DevUI hosting. Those would require explicit workflow state and a chat-message
input adapter.

A direct middleware response skips the inner agent entirely, including its
history and context-provider hooks. Consequently, that request/response is **not
added to the inner agent's history**. A host that needs a complete transcript must
record direct responses explicitly; blindly invoking the inner agent afterward
would defeat the short-circuit. These examples do not write RAM history.

Model selection retains ordinary local message history across profiles. It
rejects provider-owned conversation/continuation IDs rather than forwarding them
to another model. The default selector accepts text turns only; manually resumed tools,
approval responses, and multimodal requests need an explicit `QuerySelector` or
`SelectTargetAsync` policy. Use `AuthorizeTargetAsync` to authorize every selected
target, including fallback targets, before execution.
Automatic tool loops within a single model-routed run are supported and tested.

Topic matching is not authorization, and no service-supplied reference is executed
as arbitrary code, a URL, or a model ID. A production host must bind caller
identity, authorize actions/model access, and define persistence and failure
policies. Synthetic booking lookup here has no external side effects.

## Verify

```bash
dotnet test tests/RedisIrisIntentRoutingHooks.Tests -c Release
```

The tests run on .NET 8 and .NET 10. They cover workflow branch selection,
middleware streaming and history behavior, options isolation, model routing across
tool loops and successive/concurrent runs, cancellation, failures, ambiguous
matches, invalid targets, and unsupported continuations (including the library
tests in `tests/Redis.Iris.AgentFramework.Tests`). No live credentials are
needed.
