# syntax=docker/dockerfile:1
# E2E UI: published Blazor WASM files behind nginx, which also proxies the API (see nginx.conf).
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src/CryptoManager.Net
COPY . .
RUN --mount=type=cache,id=cm-e2e-nuget,target=/root/.nuget/packages \
    dotnet publish CryptoManager.Net.UI/CryptoManager.Net.UI.csproj -c Release -o /out --nologo

FROM nginx:1.27-alpine
COPY tools/e2e/docker/nginx.conf /etc/nginx/conf.d/default.conf
COPY --from=build /out/wwwroot /usr/share/nginx/html
# The UI loads appsettings.Local.json when the page host contains "localhost" (wwwroot/index.html), else
# appsettings.json - inside the Docker network the browser uses "web", from the host "localhost".
COPY tools/e2e/docker/ui-appsettings.json /usr/share/nginx/html/appsettings.json
COPY tools/e2e/docker/ui-appsettings.Local.json /usr/share/nginx/html/appsettings.Local.json
RUN rm -f /usr/share/nginx/html/appsettings*.json.br /usr/share/nginx/html/appsettings*.json.gz
