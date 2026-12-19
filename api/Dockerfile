# The Doorway API. Build from the repository root, because it compiles the app's routing code:
#   docker build -f api/Dockerfile -t doorway-api .
# (docker compose up in api/ does this for you.)
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Assets/Navigation/Scripts/FloorPlan.cs Assets/Navigation/Scripts/Walkable.cs Assets/Navigation/Scripts/Router.cs Assets/Navigation/Scripts/
COPY api/Doorway.Api/Doorway.Api.csproj api/Doorway.Api/
RUN dotnet restore api/Doorway.Api/Doorway.Api.csproj
COPY api/Doorway.Api/ api/Doorway.Api/
COPY Assets/Navigation/Data/*-floor*.json Assets/Navigation/Data/*-floor*-map-campus.png Assets/Navigation/Data/
RUN dotnet publish api/Doorway.Api/Doorway.Api.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
USER $APP_UID
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "Doorway.Api.dll"]
