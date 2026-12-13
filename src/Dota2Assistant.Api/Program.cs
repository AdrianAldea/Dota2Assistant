using Dota2Assistant.Core.Gsi;
using Dota2Assistant.Core.State;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSingleton<GameStateStore>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.PropertyNamingPolicy = GsiJson.Options.PropertyNamingPolicy;
    o.SerializerOptions.DefaultIgnoreCondition = GsiJson.Options.DefaultIgnoreCondition;
    o.SerializerOptions.WriteIndented = true;
});

var app = builder.Build();

var expectedToken = app.Configuration["Gsi:AuthToken"];
if (string.IsNullOrWhiteSpace(expectedToken))
    throw new InvalidOperationException("Gsi:AuthToken is missing from configuration. It must match the token in the Dota 2 cfg file.");

app.MapGet("/", () => Results.Ok(new { service = "Dota2Assistant", status = "running" }));

// Dota 2 posts the game state here (see gsi/gamestate_integration_dota2assistant.cfg).
app.MapPost("/gsi", async (HttpRequest request, GameStateStore store, TimeProvider clock, ILogger<Program> log) =>
{
    using var reader = new StreamReader(request.Body);
    var json = await reader.ReadToEndAsync();

    GameState? state;
    try
    {
        state = GsiJson.Parse(json);
    }
    catch (System.Text.Json.JsonException ex)
    {
        log.LogWarning("Received GSI payload that is not valid JSON: {Error}", ex.Message);
        return Results.BadRequest();
    }

    if (state is null)
        return Results.BadRequest();

    if (state.Auth?.Token != expectedToken)
    {
        log.LogWarning("Rejected GSI payload with a wrong or missing auth token");
        return Results.Unauthorized();
    }

    foreach (var e in store.Update(state, json, clock.GetUtcNow()))
        log.LogInformation("{Event}", e.Describe());

    return Results.Ok();
});

// Latest parsed state, for debugging and for the future overlay/UI.
app.MapGet("/state", (GameStateStore store) =>
    store.Current is null
        ? Results.NotFound(new { message = "No game state received yet. Is Dota 2 running with the cfg file installed?" })
        : Results.Ok(new { receivedAt = store.ReceivedAt, state = store.Current with { Auth = null } }));

// Exactly what Dota 2 sent last, useful to discover fields we don't model yet.
// Local debugging only: it includes the auth token.
app.MapGet("/state/raw", (GameStateStore store) =>
    store.RawJson is null ? Results.NotFound() : Results.Text(store.RawJson, "application/json"));

app.Run();
