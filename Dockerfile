# CadenceHub container image: build with the .NET 10 SDK, run on the ASP.NET Core 10 runtime.
#   docker build -t cadencehub .
# Configuration comes from environment variables (see deploy/README-azure.md).

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Restore first so package downloads are cached between builds.
COPY CadenceHub.slnx ./
COPY src/CadenceHub.Core/CadenceHub.Core.csproj src/CadenceHub.Core/
COPY src/CadenceHub.Infrastructure/CadenceHub.Infrastructure.csproj src/CadenceHub.Infrastructure/
COPY src/CadenceHub.Web/CadenceHub.Web.csproj src/CadenceHub.Web/
RUN dotnet restore src/CadenceHub.Web/CadenceHub.Web.csproj

COPY src/ src/
ARG VERSION=1.0.0
RUN dotnet publish src/CadenceHub.Web/CadenceHub.Web.csproj -c Release -o /app/publish \
    --no-restore -p:UseAppHost=false -p:InformationalVersion=$VERSION

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app
COPY --from=build /app/publish .

# Imports (uploaded spreadsheets) are kept here; mount an Azure Files share on /mnt/data in Azure.
RUN mkdir -p /mnt/data/imports && chown -R $APP_UID /mnt/data

ENV ASPNETCORE_ENVIRONMENT=Production \
    ASPNETCORE_HTTP_PORTS=8080 \
    ASPNETCORE_FORWARDEDHEADERS_ENABLED=true \
    Imports__Folder=/mnt/data/imports \
    DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=false

EXPOSE 8080
USER $APP_UID

# Azure Container Apps checks /health/live and /health/ready itself (see deploy/main.bicep).
ENTRYPOINT ["dotnet", "CadenceHub.Web.dll"]
