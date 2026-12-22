# One image: the dashboard host, with the built page in wwwroot so a single address serves both.

FROM node:24-alpine AS ui
WORKDIR /ui
COPY ui/package.json ui/package-lock.json ./
RUN npm ci
COPY ui/ ./
RUN npm run build

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /repo
COPY src/ src/
RUN dotnet publish src/PumpTelemetry.Dashboard -c Release -o /out/app

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS app
WORKDIR /app
COPY --from=build /out/app ./
COPY --from=ui /ui/dist ./wwwroot
# The host listens where PORT says, so the base image's own port setting is cleared to avoid a warning.
ENV PORT=8080 ASPNETCORE_HTTP_PORTS=
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "PumpTelemetry.Dashboard.dll"]
