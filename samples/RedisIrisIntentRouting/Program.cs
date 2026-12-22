// Copyright (c) Redis, Inc.

using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using OpenAI;
using Redis.Iris.AgentFramework;
using Redis.Iris.IntentRouter;
using RedisIrisSamples;

if (args.Length == 0 || args[0] is "--help" or "-h")
{
    Console.WriteLine("""
        Iris Intent Router + Microsoft Agent Framework
          seed <prefix>    Create two travel intents, without replacing existing intents.
          match <query>    Inspect matches without invoking a model.
          chat             Chat with native specialists; /new, /restore, /exit.
          delete <prefix>  Delete only the two sample intent names for this prefix.
        Run scripts/run-intent-routing-demo.sh to load .env.local before starting.
        """);
    return;
}

var command = args[0];
if (command is not ("seed" or "match" or "chat" or "delete") ||
    (command == "chat" ? args.Length != 1 : args.Length != 2) ||
    (args.Length == 2 && string.IsNullOrWhiteSpace(args[1])))
    throw new ArgumentException("Use --help for commands. Quote the match query as one argument.");

// Validate the exact intent names before making any network call.
var definitions = command is "seed" or "delete" ? TravelIntentDemo.Definitions(args[1]) : [];
var authoring = command is "seed" or "delete";
using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
var client = new RedisIntentRouterClient(http, new()
{
    Endpoint = new Uri(Required("IRIS_INTENT_ROUTER_URL")),
    RouterId = Required("IRIS_INTENT_ROUTER_ID"),
}, new FixedIntentRouterCredentialProvider(Required(authoring ? "IRIS_INTENT_ROUTER_WRITE_API_KEY" : "IRIS_INTENT_ROUTER_API_KEY")));

if (command == "seed")
{
    foreach (var definition in definitions)
    {
        var created = await client.UpsertIntentAsync(definition.Name, new(
            Examples: definition.Examples, Description: definition.Description,
            Target: definition.Target, MinScore: definition.MinScore), createOnly: true);
        Console.WriteLine($"Created {created.Name} -> {definition.Target!.Ref} ({created.ExampleCount} examples)");
    }
    Console.WriteLine("The same intents can now drive the DevUI routed travel assistant.");
    return;
}

if (command == "delete")
{
    foreach (var definition in definitions)
    {
        await client.DeleteIntentAsync(definition.Name);
        Console.WriteLine($"Deleted {definition.Name}");
    }
    return;
}

if (command == "match")
{
    var result = await client.MatchAsync(new(args[1], Limit: 2));
    foreach (var match in result.Items)
        Console.WriteLine($"{match.Name}: score={match.Score:F3}, target={match.Target?.Type}/{match.Target?.Ref}, example={match.MatchedExample?.Text}");
    if (result.Items.Count == 0) Console.WriteLine("No match. The routing agent would use the general specialist.");
    return;
}

using IChatClient chatClient = new OpenAIClient(Required("OPENAI_API_KEY"))
    .GetChatClient(Environment.GetEnvironmentVariable("OPENAI_MODEL") ?? "gpt-4.1-mini").AsIChatClient();
AIAgent CreateAgent() => TravelIntentDemo.CreateRouter(client, (target, instructions) =>
    chatClient.AsAIAgent(new ChatClientAgentOptions
    {
        Id = TravelIntentDemo.AgentName + "-" + target,
        Name = target,
        ChatOptions = new() { Instructions = instructions + " Use only the synthetic details supplied by the user. You have no booking lookup tools. Be concise." },
    }));
AIAgent agent = CreateAgent();
AgentSession session = await agent.CreateSessionAsync();
Console.WriteLine("Try 'Change my flight' or 'Find my hotel reservation'. /new starts a conversation; /restore recreates the agent from its session snapshot; /exit quits.");
while (true)
{
    Console.Write("You: ");
    var input = Console.ReadLine();
    if (input is null or "/exit") break;
    if (string.IsNullOrWhiteSpace(input)) continue;
    if (input == "/new")
    {
        session = await agent.CreateSessionAsync();
        Console.WriteLine("Started a new conversation.");
        continue;
    }
    if (input == "/restore")
    {
        var snapshot = await agent.SerializeSessionAsync(session);
        agent = CreateAgent();
        session = await agent.DeserializeSessionAsync(snapshot);
        Console.WriteLine($"Restored specialists: {string.Join(", ", ((RedisIntentRoutingSession)session).InitializedTargets)}");
        continue;
    }

    await foreach (var update in agent.RunStreamingAsync(input, session)) Console.Write(update.Text);
    Console.WriteLine();
    var decision = ((RedisIntentRoutingSession)session).LastDecision!;
    Console.WriteLine($"Route: {decision.Target}; reason={decision.Reason}; intent={decision.IntentName ?? "none"}; score={decision.Score:F3}");
}

static string Required(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } value
    ? value : throw new InvalidOperationException($"Set {name} in the environment or use the runner to load .env.local.");
