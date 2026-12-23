using AcademicPms.Application;
using AcademicPms.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using AcademicPms.Application.Imports;
using AcademicPms.Infrastructure.Imports;
using AcademicPms.Infrastructure.Experiments;

var builder = WebApplication.CreateBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("PmsDb") ?? throw new InvalidOperationException("Falta configurar ConnectionStrings__PmsDb.");

builder.Services.AddDbContext<PmsDbContext>( options => options.UseNpgsql(connectionString));

builder.Services.AddScoped<PropertyService>();
builder.Services.AddScoped<ChannelService>();
builder.Services.AddScoped<PublicationService>();
builder.Services.AddScoped<PublicationOperationService>();
builder.Services.AddScoped<ExperimentalPmsScenarioService>();
builder.Services.AddScoped<InsideAirbnbCsvReader>();
builder.Services.AddScoped<InsideAirbnbImportService>();
builder.Services.AddScoped<InsideAirbnbCalendarCsvReader>();
builder.Services.AddScoped<InsideAirbnbCalendarImportService>();
builder.Services.AddControllers();
builder.Services.AddOptions<ExperimentResultsOptions>().Bind(builder.Configuration.GetSection("ExperimentResults"))
    .Validate(value => value.MaxRecordBytes >= 256 * 1024 && value.MaxTokenBytes > 0 && value.MaxTokenBytes <= value.MaxRecordBytes &&
        value.MaxResponseBytes >= 8192 && value.MaxCacheBytes > 0 && value.MaxDepth is >= 1 and <= 128 && value.MaxPendingBuilds > 0,
        "Los presupuestos de lectura de ExperimentResults no son válidos.").ValidateOnStart();
builder.Services.AddSingleton<ExperimentEvidenceStore>();
builder.Services.AddSingleton<ExperimentIndexService>();
builder.Services.AddHostedService(provider => provider.GetRequiredService<ExperimentIndexService>());
builder.Services.AddSingleton<ExperimentQueryService>();
builder.Services.AddSingleton<ExperimentResultsReader>();

var app = builder.Build();

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
app.MapControllers();

app.Run();
