# Orbit CRM — one definition for both hosts; compose passes the project and its dll.
#   docker build -f deploy/Dockerfile `
#     --build-arg PROJECT=src/Orbit.Api/Orbit.Api.csproj --build-arg APP_DLL=Orbit.Api.dll .
# Framework-dependent on purpose: the single-file self-contained bundles in builds/ exist for hosts with no
# .NET runtime, which an image based on aspnet:10.0 is not.

ARG PROJECT=src/Orbit.Api/Orbit.Api.csproj

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG PROJECT
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1
WORKDIR /src
COPY . .
RUN dotnet publish "$PROJECT" -c Release -o /app/publish

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
ARG APP_DLL=Orbit.Api.dll
ENV ORBIT_APP_DLL=$APP_DLL
# The base image trims cultures; the UI needs fa-IR and PersianCalendar for Jalali dates.
ENV DOTNET_SYSTEM_GLOBALIZATION_PREDEFINED_CULTURES_ONLY=false
ENV ASPNETCORE_ENVIRONMENT=Production
WORKDIR /app
COPY --from=build /app/publish .
# Both storage roots live here so the named volumes inherit app ownership on first mount, and the
# unprivileged user can still write through them.
RUN mkdir -p /var/lib/orbit/attachments /var/lib/orbit/telefonchy \
    && chown -R app:app /var/lib/orbit /app
USER app
# No EXPOSE: compose runs both containers with network_mode: host, so the listening address comes only from
# ASPNETCORE_URLS (127.0.0.1:1323 for the API, 127.0.0.1:1322 for the Blazor host).
ENTRYPOINT ["sh", "-c", "exec dotnet \"$ORBIT_APP_DLL\""]
