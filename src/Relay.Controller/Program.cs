using Relay.Controller.Leases;
using Relay.Controller.Persistence;
using Relay.Controller.Security;
using Relay.Controller.Tasks;
using Relay.Controller.Workers;
using Relay.Controller.Events;
using Relay.Controller.Messages;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls("http://127.0.0.1:5080");
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<RelayDatabase>();
builder.Services.AddSingleton<DatabaseReadiness>();
builder.Services.AddSingleton<OperatorCredentials>();
builder.Services.AddSingleton<TaskStore>();
builder.Services.AddSingleton<WorkerEnrollments>();
builder.Services.AddSingleton<WorkerStore>();
builder.Services.AddSingleton<LeaseTiming>();
builder.Services.AddSingleton<LeaseStore>();
builder.Services.AddSingleton<EventReader>();
builder.Services.AddSingleton<MessageStore>();

var app = builder.Build();

var initialize = args.Contains("--initialize-db", StringComparer.Ordinal);
var migrate = args.Contains("--migrate-db", StringComparer.Ordinal);
if (initialize && migrate)
{
    throw new ArgumentException("Choose one database operation.");
}

if (initialize || migrate)
{
    var connectionString = builder.Configuration.GetConnectionString("Relay")
        ?? RelayDatabase.DefaultConnectionString;

    if (initialize)
    {
        DatabaseReadiness.Initialize(connectionString);
    }
    else
    {
        RelayDatabase.Upgrade(connectionString);
    }

    return;
}

app.MapGet("/health", () => Results.Ok(new { status = "live" }));
app.MapGet("/ready", (DatabaseReadiness database) =>
    database.IsReady()
        ? Results.Ok(new { status = "ready" })
        : Results.Json(new { code = "not-ready", message = "Database is unavailable or migrations are pending." }, statusCode: 503));

app.MapTaskEndpoints();
app.MapWorkerEndpoints();
app.MapLeaseEndpoints();
app.MapEventEndpoints();
app.MapMessageEndpoints();
app.Run();

public partial class Program { }
