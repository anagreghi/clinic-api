# base images pinned by digest (Dependabot keeps them up to date)
# ---- build ----
FROM mcr.microsoft.com/dotnet/sdk:11.0@sha256:d50f6bd1a60bcc7a16eb0ea542e5663a7ddba5308a35f106c53e5c4465873831 AS build
WORKDIR /src
# global.json is left out: it pins the SDK of the development machine,
# and the official SDK image may ship a different 10.0.x version
COPY src/ClinicApi/ClinicApi.csproj src/ClinicApi/
RUN dotnet restore src/ClinicApi/ClinicApi.csproj
COPY src/ src/
RUN dotnet publish src/ClinicApi -c Release -o /app --no-restore

# ---- runtime ----
FROM mcr.microsoft.com/dotnet/aspnet:10.0@sha256:48d998547a4ababd526e52f9d11420393ca8671648025978813ec7f46feae8b4
WORKDIR /app
COPY --from=build /app .
RUN mkdir -p /data && chown app:app /data
USER app
ENV ASPNETCORE_HTTP_PORTS=8080 \
    ConnectionStrings__Clinic="Data Source=/data/clinic.db"
EXPOSE 8080
ENTRYPOINT ["dotnet", "ClinicApi.dll"]
