# syntax=docker/dockerfile:1
# E2E instance of the API server. Build context = repo root, additional context "bitunix" = ../Bitunix.Net
# (referenced as ..\..\..\Bitunix.Net from the server projects).
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
COPY --from=bitunix . /src/Bitunix.Net
RUN find /src/Bitunix.Net -type d \( -name bin -o -name obj -o -name .git \) -prune -exec rm -rf {} +
WORKDIR /src/CryptoManager.Net
COPY . .
RUN --mount=type=cache,id=cm-e2e-nuget,target=/root/.nuget/packages \
    dotnet publish CryptoManager.Net.Server/CryptoManager.Net/CryptoManager.Net.csproj -c Release -o /app --nologo

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
RUN mkdir -p /app/logs /app/App_Data && chown $APP_UID /app/logs /app/App_Data
USER $APP_UID
ENV ASPNETCORE_URLS=http://+:8080 \
    ASPNETCORE_ENVIRONMENT=E2E
EXPOSE 8080
ENTRYPOINT ["dotnet", "CryptoManager.Net.dll"]
