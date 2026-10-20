FROM mcr.microsoft.com/dotnet/sdk:10.0.402 AS build
WORKDIR /src
COPY global.json ./
COPY .config/dotnet-tools.json .config/dotnet-tools.json
COPY backend/ backend/
RUN dotnet restore backend/src/MiniChat.Api --locked-mode
RUN dotnet publish backend/src/MiniChat.Api -c Release --no-restore -o /out /p:UseAppHost=false

# One-shot operator job, never run by the API entrypoint.
FROM build AS migrations
RUN dotnet tool restore
ENTRYPOINT ["dotnet", "ef", "database", "update", "--project", "backend/src/MiniChat.Infrastructure", "--startup-project", "backend/src/MiniChat.Infrastructure", "--configuration", "Release", "--no-build"]

FROM mcr.microsoft.com/dotnet/aspnet:10.0.13 AS runtime
USER root
RUN apt-get update && apt-get install -y --no-install-recommends curl && rm -rf /var/lib/apt/lists/*
WORKDIR /app
COPY --from=build /out/ ./
ENV ASPNETCORE_HTTP_PORTS=8080
USER $APP_UID
EXPOSE 8080
HEALTHCHECK --interval=10s --timeout=3s --start-period=20s --retries=6 CMD curl --fail --silent http://localhost:8080/health/ready > /dev/null || exit 1
ENTRYPOINT ["dotnet", "MiniChat.Api.dll"]
