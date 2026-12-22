# Iris Intent Router + native Agent Framework agents

Create two travel intents, inspect Iris matches, and chat with native flight and
hotel specialists through `RedisIntentRoutingAgent`. The console shows the target,
reason, intent, and score after each successful turn. `/restore` demonstrates the
framework's session serialization APIs by recreating the agent and restoring each
specialist's history. No RAM store or Context Retriever surface is needed.

The [DevUI sample](../RedisIrisDevUI/README.md#intent-routing) uses the same
[definitions and target registry](../Shared/TravelIntentDemo.cs), so the intents
created here also work with its routed assistant.

For examples of workflow dispatch, agent-run middleware, and model
selection, see [Intent Router integration hooks](../RedisIrisIntentRoutingHooks/README.md).
Those examples run offline by default and use a separate set of topic intents in live mode.

## Configure

Provision an otherwise empty, dedicated test router and its scoped keys through
the Redis console or CLI. Put these values in the repository root `.env.local`:

```dotenv
IRIS_INTENT_ROUTER_URL="https://your-router-service"
IRIS_INTENT_ROUTER_ID="rtr_..."
IRIS_INTENT_ROUTER_API_KEY="..."
IRIS_INTENT_ROUTER_WRITE_API_KEY="..."
OPENAI_API_KEY="..."
OPENAI_MODEL="gpt-4.1-mini"
```

The URL is the service base endpoint, without `/iris/data/v1/...`. Use a read key
for `match` and `chat`, and a write key for `seed` and `delete`. Only `chat` needs
OpenAI. The Bash runner sources `.env.local`, or the trusted shell file selected
by `REDIS_IRIS_ENV_FILE`, before starting the process. Like the other sample
runners, file assignments replace existing shell values. `dotnet run` directly
uses environment variables and does not load the file. Help needs no credentials.

## Create and inspect intents

Run from the repository root, choosing a prefix reserved for this demo:

```bash
./scripts/run-intent-routing-demo.sh seed my_travel_demo
./scripts/run-intent-routing-demo.sh match "Change my flight"
./scripts/run-intent-routing-demo.sh match "Find my hotel reservation"
```

`seed` creates `my_travel_demo_flight_change` and `my_travel_demo_hotel_help`, with
example phrases and `agent` targets referencing `flights` and `hotels`. It uses
create-only writes; an existing name causes an error instead of replacement.
Seeding is not transactional. If it stops partway through, inspect the router and
remove only this demo's names before retrying. Keep the prefix for cleanup.

Scores measure similarity, not probability. The sample threshold of `0.7` and
ambiguity margin of `0.05` are teaching settings to evaluate against your queries.
Other intents in the router participate in matching even if their names have a
different prefix. Do not seed duplicate examples under multiple prefixes in the
same router; tied matches will use the fallback.

## Route a conversation

```bash
./scripts/run-intent-routing-demo.sh chat
```

Try `Change my flight`, then `Find my hotel reservation`, then `/restore`, then
`I need to rebook my flight`. `/new` starts a fresh conversation and `/exit` quits.
The sample consumes `RunStreamingAsync` fully before reading `LastDecision` or
serializing the session. The snapshot stays in memory; restarting the console
process loses it. A real application can persist it with `AgentSessionStore`.

Each specialist has an independent transcript. Every ordinary turn is classified
again; include the topic in follow-ups. Unmatched or ambiguous input goes to the
`general` agent. Unknown targets, invalid dispatch arguments, and service failures
stop execution. The specialists have no external tools and cannot look up or
modify real bookings. The shared sample code uses stable agent IDs so restored
sessions resolve to the same specialists.

## Cleanup

```bash
./scripts/run-intent-routing-demo.sh delete my_travel_demo
```

This deletes exactly the two names derived from your supplied prefix. It does not
clear the router, delete other intents, or remove the router itself. Only supply
a prefix you reserved for this sample. The DevUI will fall back when its travel
intents are no longer present.
