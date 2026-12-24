# ---- build ----
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
# global.json is left out: it pins the SDK of the development machine,
# and the official SDK image may ship a different 10.0.x version
COPY src/ClinicApi/ClinicApi.csproj src/ClinicApi/
RUN dotnet restore src/ClinicApi/ClinicApi.csproj
COPY src/ src/
RUN dotnet publish src/ClinicApi -c Release -o /app --no-restore

# ---- runtime ----
FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
RUN mkdir -p /data && chown app:app /data
USER app
ENV ASPNETCORE_HTTP_PORTS=8080 \
    ConnectionStrings__Clinic="Data Source=/data/clinic.db"
EXPOSE 8080
ENTRYPOINT ["dotnet", "ClinicApi.dll"]
