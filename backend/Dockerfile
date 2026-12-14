# Build from the repo root: docker build -f backend/Dockerfile -t screentrail-api .
# (The root holds Directory.Build.props and global.json; .dockerignore allow-lists what's copied.)
# deploy/compose.yaml builds it the same way (ST-007, docs/dev/deploy.md).
#
# Both images are pinned by version and digest, so a rebuild gets the bytes this file was tested with.
# To move to a newer patch, change the tag and the digest together.
# There is no `# syntax=` line, so the builder's own front end reads this file and nothing is fetched
# by tag before the build; scripts/ci/check_images.py holds both rules (H-9).

FROM mcr.microsoft.com/dotnet/sdk:10.0.405-noble@sha256:aff8e56307cc2389d1b07d60a2d9512402361d445be6e24630e1edf89ae50bcd AS build
WORKDIR /repo
COPY Directory.Build.props global.json .editorconfig ./
COPY backend/Directory.Build.props backend/Directory.Packages.props backend/
COPY backend/src/ScreenTrail.Api/ScreenTrail.Api.csproj backend/src/ScreenTrail.Api/
RUN dotnet restore backend/src/ScreenTrail.Api/ScreenTrail.Api.csproj
COPY research/prompts/note_v2.md research/prompts/schema.json research/prompts/unicode-tables.json research/prompts/
COPY backend/src/ backend/src/
RUN dotnet publish backend/src/ScreenTrail.Api/ScreenTrail.Api.csproj -c Release -o /app --no-restore -p:UseAppHost=false

# Ubuntu chiseled: the .NET runtime and nothing else. No shell, no package manager, and a non-root user
# by default. The app runs with InvariantGlobalization, so it needs no ICU. The container's health check
# is the app itself (`--health-probe`), since there is no curl to run.
FROM mcr.microsoft.com/dotnet/aspnet:10.0.16-noble-chiseled@sha256:2721816bf06e13da5a162a9e3ee759ae475697f75730e25cca647976034896e0
WORKDIR /app
COPY --from=build /app .
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "ScreenTrail.Api.dll"]
