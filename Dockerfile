# base images pinned by digest (Dependabot keeps them up to date)
# ---- build ----
FROM mcr.microsoft.com/dotnet/sdk:10.0@sha256:75e4e163eab3277548a21815b44d3ac4aef3ecfd86150ab7543ba9074555dc2e AS build
WORKDIR /src
# global.json is left out: it pins the SDK of the development machine,
# and the official SDK image may ship a different 10.0.x version
COPY src/ClinicApi/ClinicApi.csproj src/ClinicApi/
RUN dotnet restore src/ClinicApi/ClinicApi.csproj
COPY src/ src/
RUN dotnet publish src/ClinicApi -c Release -o /app --no-restore

# ---- runtime ----
FROM mcr.microsoft.com/dotnet/aspnet:11.0@sha256:7307feb1b08419ff3d001b9f0280fbc090f5ec31f8de3caddac5b460e9e284a9
WORKDIR /app
COPY --from=build /app .
RUN mkdir -p /data && chown app:app /data
USER app
ENV ASPNETCORE_HTTP_PORTS=8080 \
    ConnectionStrings__Clinic="Data Source=/data/clinic.db"
EXPOSE 8080
ENTRYPOINT ["dotnet", "ClinicApi.dll"]
