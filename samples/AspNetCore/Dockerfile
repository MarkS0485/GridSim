# The GridSim Core + ASP.NET Core sample as a container image (docs/integration chapter 12).
#
# Build from the REPOSITORY ROOT (the sample references src/GridSim.Core by project reference):
#   docker build -f samples/AspNetCore/Dockerfile -t gridsim-sample .
# Run:
#   docker run --rm -p 127.0.0.1:8080:8080 gridsim-sample
#
# The SDK and runtime images are the ones the repository's own Dockerfile pins (the exact SDK of global.json and the
# runtime it bundles, by digest), so the sample builds with the toolchain GridSim is built and tested with.

FROM mcr.microsoft.com/dotnet/sdk:10.0.404@sha256:8c6edfb26c85153f236d26efebd9ad349aec403583f343f201ee67838b23658d AS build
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

FROM mcr.microsoft.com/dotnet/aspnet:10.0.15@sha256:aac50ceef10391e78a899e3d2ccd00bbafa2dcb56ccf4586cbccf00edb84fc21 AS runtime
WORKDIR /app
COPY --from=build /app ./
ENV ASPNETCORE_URLS=http://+:8080 \
    DOTNET_gcServer=1
EXPOSE 8080
USER app
# The runtime image carries no HTTP client; the orchestrator probes GET /health (Kubernetes httpGet, a load balancer).
ENTRYPOINT ["dotnet", "GridSimSample.dll"]
