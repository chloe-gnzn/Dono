# syntax=docker/dockerfile:1

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Download standalone Tailwind CSS CLI (v3.x) for Linux x64/arm64 build
ARG TARGETARCH=amd64
RUN apt-get update && apt-get install -y --no-install-recommends curl ca-certificates && rm -rf /var/lib/apt/lists/* && \
    TAILWIND_ARCH=$([ "$TARGETARCH" = "arm64" ] && echo "linux-arm64" || echo "linux-x64") && \
    mkdir -p src/BloodMatch.Web/tools && \
    curl -sSL "https://github.com/tailwindlabs/tailwindcss/releases/latest/download/tailwindcss-${TAILWIND_ARCH}" \
      -o src/BloodMatch.Web/tools/tailwindcss && \
    chmod +x src/BloodMatch.Web/tools/tailwindcss

COPY BloodMatch.sln ./
COPY src/BloodMatch.Web/BloodMatch.Web.csproj src/BloodMatch.Web/
COPY tests/BloodMatch.Tests/BloodMatch.Tests.csproj tests/BloodMatch.Tests/
RUN dotnet restore BloodMatch.sln

COPY . .
RUN dotnet publish src/BloodMatch.Web/BloodMatch.Web.csproj -c Release -o /app/publish /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app

# Run as non-root user
RUN adduser --disabled-password --gecos "" appuser && chown -R appuser /app
USER appuser

ENV ASPNETCORE_URLS=http://+:8080 \
    ASPNETCORE_ENVIRONMENT=Production

EXPOSE 8080

HEALTHCHECK --interval=30s --timeout=5s --start-period=15s --retries=3 \
  CMD curl -fsS http://localhost:8080/healthz || exit 1

COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "BloodMatch.Web.dll"]
