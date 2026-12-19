FROM mcr.microsoft.com/dotnet/sdk:9.0 AS build
WORKDIR /src

COPY src/NetPulseOps/NetPulseOps.csproj src/NetPulseOps/
RUN dotnet restore src/NetPulseOps/NetPulseOps.csproj

COPY src/NetPulseOps/ src/NetPulseOps/
RUN dotnet publish src/NetPulseOps/NetPulseOps.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:9.0 AS runtime
WORKDIR /app

COPY --from=build /app/publish .
COPY config/ ./config/

RUN useradd --create-home --shell /bin/bash appuser && chown -R appuser:appuser /app
USER appuser

ENV ASPNETCORE_URLS=http://+:8080
ENV TARGETS_PATH=/app/config/targets.json

EXPOSE 8080
ENTRYPOINT ["dotnet", "NetPulseOps.dll"]
