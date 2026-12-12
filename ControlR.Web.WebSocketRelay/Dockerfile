#See https://aka.ms/customizecontainer to learn how to customize your debug container and how Visual Studio uses this Dockerfile to build your images for faster debugging.

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS base
USER $APP_UID
WORKDIR /app
EXPOSE 8080

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG BUILD_CONFIGURATION=Release
WORKDIR /src
COPY ["Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props", "global.json", ".editorconfig", "./"]
COPY ["ControlR.Web.WebSocketRelay/ControlR.Web.WebSocketRelay.csproj", "ControlR.Web.WebSocketRelay/"]
COPY ["Libraries/ControlR.Libraries.WebSocketRelay.Common/ControlR.Libraries.WebSocketRelay.Common.csproj", "ControlR.Libraries.WebSocketRelay.Common/"]
RUN dotnet restore "./ControlR.Web.WebSocketRelay/ControlR.Web.WebSocketRelay.csproj"
COPY . .
WORKDIR "/src/ControlR.Web.WebSocketRelay"
RUN dotnet build "./ControlR.Web.WebSocketRelay.csproj" -c $BUILD_CONFIGURATION -p:GeneratePackageOnBuild=false -o /app/build

FROM build AS publish
ARG BUILD_CONFIGURATION=Release
RUN dotnet publish "./ControlR.Web.WebSocketRelay.csproj" -c $BUILD_CONFIGURATION -p:GeneratePackageOnBuild=false -o /app/publish

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
RUN apt-get update \
  && apt-get install -y --no-install-recommends curl \
  && rm -rf /var/lib/apt/lists/*
WORKDIR /app
EXPOSE 8080
COPY --from=publish /app/publish .
USER $APP_UID
ENTRYPOINT ["dotnet", "ControlR.Web.WebSocketRelay.dll"]

HEALTHCHECK \
  CMD curl -f http://localhost:8080/health || exit 1
