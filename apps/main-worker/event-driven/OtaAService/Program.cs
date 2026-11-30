using IntegrationsCore.Contracts;
using IntegrationsCore.OtaA;
using Events;

await Consumer.RunAsync(args, "ota-a", (settings, http) =>
{
    var scenario = settings.GetRequiredSection("Scenario").Get<ScenarioProfile>()
        ?? throw new ArgumentException("Configurá Destination:Scenario.");
    var profile = settings.GetRequiredSection("OtaAProfile").Get<OtaAProfile>()
        ?? throw new ArgumentException("Configurá Destination:OtaAProfile.");
    var adapter = new OtaAAdapter("ota-a");
    return new("ota-a", http,
        (source, mappings, intent, status) => adapter.PrepareContent(source, scenario, profile, mappings, intent, status),
        (source, mappings) => adapter.PrepareCalendar(source, profile, mappings), adapter.PrepareLifecycle);
});
