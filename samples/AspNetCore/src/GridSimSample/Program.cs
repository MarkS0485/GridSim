using System.Globalization;
using GridSimSample;

// Every number GridSim parses or writes is culture-independent already; pinning the invariant culture here also covers
// anything the host itself formats (log lines, CSV exports), so a comma-decimal server cannot change an answer.
CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.InvariantCulture;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Services.AddGridSim(builder.Configuration);
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<GridSimExceptionHandler>();
builder.Services.AddControllers().AddJsonOptions(o => GridSimJson.Configure(o.JsonSerializerOptions));
builder.Services.ConfigureHttpJsonOptions(o => GridSimJson.Configure(o.SerializerOptions));

WebApplication app = builder.Build();

app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseWhen(http => http.Request.Path.StartsWithSegments("/api"), api => api.UseMiddleware<TenantMiddleware>());
app.UseRateLimiter();

app.MapHealthChecks("/health");
app.MapGettingStarted();
app.MapGridSimApi();
app.MapControllers().RequireRateLimiting(GridSimServiceCollectionExtensions.RatePolicy);

app.Run();

/// <summary>The entry point, visible to WebApplicationFactory in the tests.</summary>
public partial class Program;
