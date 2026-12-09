# 15. Deployment

A GridSim host is an ordinary ASP.NET Core application with one CPU-heavy dependency and no native one. It runs on
Kestrel on Windows, Linux and macOS, behind IIS or a reverse proxy, and in a container. This chapter covers each, with the
sample's Dockerfile, health checks and logging.

## Kestrel

The default. Bind it to the address your proxy forwards to, and set the request body limit to match the upload limit:

```text
dotnet GridSimSample.dll --urls http://127.0.0.1:5581
```

The sample's `appsettings.json` restricts `AllowedHosts` to the loopback names; list the real host names for a server.

## IIS

Publish framework-dependent (`dotnet publish -c Release`) and host with the ASP.NET Core Module, in process. Give the
application pool no rights beyond its own folder: GridSim.Core needs no file access for built-in cases and the sample
parses uploads in memory. IIS's `maxAllowedContentLength` is the outer upload bound there.

## Linux and systemd

Publish for `linux-x64` or `linux-arm64` and run under systemd behind nginx, the pattern of GridSim's own web host
([technical ch. 35](<../technical/0035 Deployment and security.md>), "The systemd unit" and "The nginx example"). The
results are the same bits as on Windows (chapter 10).

## Docker

The sample's Dockerfile builds from the repository root, because the sample references `src/GridSim.Core` by project
reference. It pins the SDK and runtime images to the exact SDK of `global.json` and the runtime it bundles, by digest,
as the repository's own Dockerfile does:

```dockerfile
FROM mcr.microsoft.com/dotnet/sdk:10.0.405@sha256:aff8e56307cc2389d1b07d60a2d9512402361d445be6e24630e1edf89ae50bcd AS build
WORKDIR /src
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    DOTNET_NOLOGO=1

# The build rules (warnings are errors, analyser severities, lock files) and the SDK pin.
COPY Directory.Build.props Directory.Build.targets global.json .editorconfig ./
# GridSim.Core embeds the bundled MATPOWER cases and the JSON schemas, and packs the licence and notices.
COPY LICENSE.md THIRD-PARTY-NOTICES.md ./
COPY data/matpower/ data/matpower/
COPY data/bundled.sha256 data/
COPY schemas/ schemas/
COPY src/GridSim.Core/ src/GridSim.Core/
COPY samples/AspNetCore/src/GridSimSample/ samples/AspNetCore/src/GridSimSample/

RUN dotnet restore samples/AspNetCore/src/GridSimSample/GridSimSample.csproj --locked-mode
ARG SOURCE_REVISION=
RUN dotnet publish samples/AspNetCore/src/GridSimSample/GridSimSample.csproj -c Release -o /app \
        -p:SourceRevisionId="${SOURCE_REVISION}" --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0.16@sha256:e4f02c02f087efd118ac2d279306df7ef2c686945dd9e42e53a5666564830cd7 AS runtime
WORKDIR /app
COPY --from=build /app ./
ENV ASPNETCORE_URLS=http://+:8080 \
    DOTNET_gcServer=1
EXPOSE 8080
USER app
# The runtime image carries no HTTP client; the orchestrator probes GET /health (Kubernetes httpGet, a load balancer).
ENTRYPOINT ["dotnet", "GridSimSample.dll"]
```

```text
docker build -f samples/AspNetCore/Dockerfile -t gridsim-sample .
docker run --rm -p 127.0.0.1:8080:8080 gridsim-sample
```

The image runs as the unprivileged `app` user. In a container, `Environment.ProcessorCount` is the CPU limit of the
container, which is what `MaxConcurrentSolves` defaults to; the CPU tier is the host's (chapter 10).

## Health checks

`GET /health` runs `GridSimHealthCheck`: a case9 solve must converge and give the result hash measured at start-up.
It answers `Healthy`, `Degraded` (every solve slot busy) or `Unhealthy` (the hash moved):

```csharp
public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
{
    if (gate.FreeSlots == 0) return Task.FromResult(HealthCheckResult.Degraded("every solve slot is busy"));
    string now = Run(cases, solver);
    return Task.FromResult(now == _expected.Value
        ? HealthCheckResult.Healthy($"case9 {now[..12]} on {BuildEvidence.Current.SimdTier}")
        : HealthCheckResult.Unhealthy($"case9 hash moved: {_expected.Value} -> {now}"));
```

```text
Healthy
```

Probe it from the orchestrator (a Kubernetes `httpGet` probe, a load balancer health check). The probe costs one case9
solve, 0.2 ms.

## Logging and metrics

The sample logs through `ILogger` with source-generated messages (`Log.cs`), so a disabled level costs nothing:

```csharp
internal static partial class Log
{
    [LoggerMessage(1001, LogLevel.Information, "GridSim refused a request: {Type}")]
    public static partial void Refused(ILogger logger, Exception exception, string type);

    [LoggerMessage(1002, LogLevel.Information, "gridsim rpc host listening on {Endpoint}: {Tool} ({Status})")]
    public static partial void RpcHostStarted(ILogger logger, string endpoint, string tool, string status);

    [LoggerMessage(1003, LogLevel.Warning, "Study {Job} failed")]
    public static partial void StudyFailed(ILogger logger, Exception exception, string job);
```

Log the evidence block's result hash and case hash with each study: it lets an operator find every request that produced
a given answer. ASP.NET Core's own metrics (`Microsoft.AspNetCore.Hosting`, `Microsoft.AspNetCore.Server.Kestrel`,
`Microsoft.AspNetCore.RateLimiting`) and traces are available to any collector the host adds, OpenTelemetry included;
GridSim.Core itself emits none and sends nothing anywhere. GridSim's own apps go further and refuse to start with a
telemetry exporter configured (`TelemetryGuard`); your host decides its own policy.

## Limits

- The sample's Dockerfile was not built on the machine this guide was written on (it has no Docker). It mirrors the
  repository's Dockerfile, which the release workflow builds and probes.

## See also

- [Technical ch. 35, Deployment and security](<../technical/0035 Deployment and security.md>)
- [Deployment examples](../developer/deploy/README.md)
