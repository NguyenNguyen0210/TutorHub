# Build stage
FROM mcr.microsoft.com/dotnet/sdk:11.0.101 AS build
WORKDIR /src

COPY Directory.Build.props .
COPY Directory.Packages.props .
COPY src/TutorHub.Api/TutorHub.Api.csproj src/TutorHub.Api/
COPY src/TutorHub.Domain/TutorHub.Domain.csproj src/TutorHub.Domain/
COPY src/TutorHub.Application/TutorHub.Application.csproj src/TutorHub.Application/
COPY src/TutorHub.Infrastructure/TutorHub.Infrastructure.csproj src/TutorHub.Infrastructure/

# Restore the API project, NOT the solution. TutorHub.sln also references the test
# projects, which are excluded by .dockerignore or not needed for runtime publish.
RUN dotnet restore src/TutorHub.Api/TutorHub.Api.csproj

COPY src/ src/
RUN dotnet publish src/TutorHub.Api/TutorHub.Api.csproj -c Release -o /app/publish --no-restore

# Runtime stage
FROM mcr.microsoft.com/dotnet/aspnet:10.0.16 AS final
WORKDIR /app
EXPOSE 8080
ENV ASPNETCORE_URLS=http://+:8080

# docker-compose probes /health/ready with `curl -f`; the aspnet runtime image ships no
# curl/wget, so the probe always exited 127 and the container was permanently
# "unhealthy".
RUN apt-get update \
    && apt-get install -y --no-install-recommends curl \
    && rm -rf /var/lib/apt/lists/*

COPY --from=build /app/publish .
RUN mkdir -p /app/uploads && chown -R $APP_UID:$APP_UID /app/uploads
USER $APP_UID

ENTRYPOINT ["dotnet", "TutorHub.Api.dll"]
