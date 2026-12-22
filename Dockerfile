# Two images from one file. The default (last) stage is the dashboard host, with the built page in
# wwwroot so a single address serves both. The "devices" stage is the pumps as a separate process,
# for when readings travel over MQTT: docker build --target devices .

FROM node:24-alpine AS ui
WORKDIR /ui
COPY ui/package.json ui/package-lock.json ./
RUN npm ci
COPY ui/ ./
RUN npm run build

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /repo
COPY src/ src/
RUN dotnet publish src/PumpTelemetry.Dashboard -c Release -o /out/app \
 && dotnet publish src/PumpTelemetry.Devices -c Release -o /out/devices

FROM mcr.microsoft.com/dotnet/runtime:10.0 AS devices
WORKDIR /app
COPY --from=build /out/devices ./
USER $APP_UID
ENTRYPOINT ["dotnet", "PumpTelemetry.Devices.dll"]

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS app
WORKDIR /app
COPY --from=build /out/app ./
COPY --from=ui /ui/dist ./wwwroot
# The host listens where PORT says, so the base image's own port setting is cleared to avoid a warning.
ENV PORT=8080 ASPNETCORE_HTTP_PORTS=
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "PumpTelemetry.Dashboard.dll"]
