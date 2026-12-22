// Copyright (c) Redis, Inc.

using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.AI;
using OpenAI;
using Redis.Iris.IntentRouter;
using Redis.Iris.AgentFramework;
using RedisIrisIntentRoutingHooks;

if (args.Length == 0 || args[0] is "--help" or "-h")
{
    Console.WriteLine("""
        Intent Router integration hooks (offline by default)
          all|workflow|middleware|models [--live] ["query"]
          seed <prefix> --live     Create two topic intents in a dedicated router.
          delete <prefix> --live   Delete exactly those two intent names.

        Offline runs use fixed classifications and model responses, with real
        Agent Framework executors, middleware, sessions, streaming and tool loops.
        Use scripts/run-intent-routing-hooks.sh to load .env.local for --live.
        """);
    return;
}

var live = args.Contains("--live", StringComparer.Ordinal);
var positional = args.Where(a => a != "--live").ToArray();
var mode = positional[0];
if (mode is not ("all" or "workflow" or "middleware" or "models" or "seed" or "delete") || positional.Length > 2 ||
    mode is "seed" or "delete" && (!live || positional.Length != 2))
    throw new ArgumentException("Use --help for usage. Quote the query as a single argument.");

using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
IRedisIntentRouterClient? iris = live ? new RedisIntentRouterClient(http, new()
{
    Endpoint = new Uri(Required("IRIS_INTENT_ROUTER_URL")),
    RouterId = Required("IRIS_INTENT_ROUTER_ID"),
}, new FixedIntentRouterCredentialProvider(Required(mode is "seed" or "delete"
    ? "IRIS_INTENT_ROUTER_WRITE_API_KEY" : "IRIS_INTENT_ROUTER_API_KEY"))) : null;

if (mode is "seed" or "delete")
{
    foreach (var intent in HookIntents.Definitions(positional[1]))
    {
        if (mode == "seed")
            await iris!.UpsertIntentAsync(intent.Name, new(intent.Examples, intent.Description, intent.Target, intent.MinScore), createOnly: true);
        else await iris!.DeleteIntentAsync(intent.Name);
        Console.WriteLine($"{mode}: {intent.Name}");
    }
    return;
}

Console.WriteLine(live ? "LIVE: Iris matching and OpenAI calls enabled." : "OFFLINE: fixed fixtures; no Iris or OpenAI calls.");
var matcher = iris ?? (IIntentMatcher)new FixtureMatcher();
var defaultModel = Optional("OPENAI_MODEL", "gpt-4.1-mini");
var fastModel = Optional("OPENAI_MODEL_FAST", defaultModel);
var plannerModel = Optional("OPENAI_MODEL_PLANNER", defaultModel);
using IChatClient fastClient = live ? new OpenAIClient(Required("OPENAI_API_KEY")).GetChatClient(fastModel).AsIChatClient() : new FixtureModelClient("fast");
using IChatClient plannerClient = live ? new OpenAIClient(Required("OPENAI_API_KEY")).GetChatClient(plannerModel).AsIChatClient() : new FixtureModelClient("planner");
var queries = positional.Length == 2 ? new[] { positional[1] }
    : new[] { "Find my hotel reservation", "Plan a multi-city trip", "Can you help me?" };

if (mode is "all" or "workflow")
{
    Console.WriteLine("\nWORKFLOW: Iris executor → conditional edge → code or agent");
    var workflow = IntentWorkflow.Build(HookConfiguration.Selector(matcher), MakeAgent(plannerClient, "workflow-planner"));
    foreach (var query in queries)
    {
        await using var run = await InProcessExecution.RunAsync(workflow, new TravelRequest(query));
        var answers = run.OutgoingEvents.OfType<WorkflowOutputEvent>().Select(e => e.Data).OfType<TravelAnswer>().ToArray();
        if (answers.Length != 1) throw new InvalidOperationException("The workflow did not produce exactly one answer. Inspect workflow failure events.");
        Console.WriteLine($"{query}\n  {answers[0].Handler}: {answers[0].Text}");
        PrintDecision(answers[0].Decision);
    }
}

if (mode is "all" or "middleware")
{
    Console.WriteLine("\nMIDDLEWARE: direct reservation response, otherwise modify per-run options");
    var agent = MakeAgent(fastClient, "middleware-assistant").AsBuilder()
        .UseRedisIntentRouting(matcher, HookConfiguration.Middleware(PrintDecision)).Build();
    await ConversationAsync(agent);
}

if (mode is "all" or "models")
{
    Console.WriteLine("\nMODELS: one agent/transcript; select a client once for each complete tool loop");
    using var client = new RedisIntentRoutingChatClient(matcher,
        HookConfiguration.Models(new(fastModel, fastClient), new(plannerModel, plannerClient), PrintDecision));
    await ConversationAsync(MakeAgent(client, "model-routed-assistant", withTool: true));
}

async Task ConversationAsync(AIAgent agent)
{
    var session = await agent.CreateSessionAsync();
    for (var i = 0; i < queries.Length; i++)
    {
        Console.WriteLine($"You: {queries[i]}");
        // Exercise both native run surfaces, preserving the same session.
        if (i % 2 == 0) Console.WriteLine((await agent.RunAsync(queries[i], session)).Text);
        else
        {
            await foreach (var update in agent.RunStreamingAsync(queries[i], session)) Console.Write(update.Text);
            Console.WriteLine();
        }
    }
}

static AIAgent MakeAgent(IChatClient client, string id, bool withTool = false) => client.AsAIAgent(new ChatClientAgentOptions
{
    Id = id,
    Name = id,
    ChatOptions = new()
    {
        Instructions = "You are a concise travel assistant. Use only synthetic demonstration data. Never claim to change real bookings.",
        Tools = withTool ? [AIFunctionFactory.Create(DemoBooking.Lookup, "get_demo_booking", "Return a fixed synthetic reservation; no external data access.")] : null,
    },
});

static void PrintDecision(RedisIntentRoutingDecision decision) => Console.WriteLine($"  Intent: {decision.Target}; reason={decision.Reason}; score={decision.Score:F3}");
static string Required(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } value
    ? value : throw new InvalidOperationException($"Set {name} in the environment or selected .env.local profile.");
static string Optional(string name, string fallback) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } value ? value : fallback;
