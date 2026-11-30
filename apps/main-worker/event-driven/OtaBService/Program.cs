using IntegrationsCore.Contracts;
using IntegrationsCore.OtaB;
using Events;

await Consumer.RunAsync(args, "ota-b", (settings, http) =>
{
    var scenario = settings.GetRequiredSection("Scenario").Get<ScenarioProfile>()
        ?? throw new ArgumentException("Configurá Destination:Scenario.");
    var profile = settings.GetRequiredSection("OtaBProfile").Get<OtaBProfile>()
        ?? throw new ArgumentException("Configurá Destination:OtaBProfile.");
    var adapter = new OtaBAdapter("ota-b");
    return new("ota-b", http,
        (source, mappings, intent, status) => adapter.PrepareContent(source, scenario, profile, mappings, intent, status),
        (source, mappings) => adapter.PrepareCalendar(source, profile, mappings), adapter.PrepareLifecycle);
});
