# syntax=docker/dockerfile:1

# ---------- Build ----------
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Restore first so the layer is cached until a project file changes.
COPY RealTimeChat.slnx ./
COPY src/RealTimeChat.Api/RealTimeChat.Api.csproj src/RealTimeChat.Api/
COPY tests/RealTimeChat.Tests/RealTimeChat.Tests.csproj tests/RealTimeChat.Tests/
RUN dotnet restore RealTimeChat.slnx

COPY . .
RUN dotnet test tests/RealTimeChat.Tests/RealTimeChat.Tests.csproj -c Release --no-restore \
 && dotnet publish src/RealTimeChat.Api/RealTimeChat.Api.csproj -c Release --no-restore -o /app/publish /p:UseAppHost=false

# ---------- Runtime ----------
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
ENV ASPNETCORE_URLS=http://+:8080 \
    DOTNET_RUNNING_IN_CONTAINER=true
EXPOSE 8080
COPY --from=build /app/publish .
# The aspnet image ships a non-root "app" user.
USER app
ENTRYPOINT ["dotnet", "RealTimeChat.Api.dll"]
