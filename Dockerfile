# syntax=docker/dockerfile:1

# 1) Front-end assets: Tailwind CSS and the Monaco editor
FROM node:22-alpine AS assets
WORKDIR /src
COPY package.json package-lock.json ./
RUN npm ci
COPY tailwind.config.js ./
COPY Styles ./Styles
COPY Components ./Components
COPY scripts ./scripts
COPY wwwroot ./wwwroot
RUN npx tailwindcss -i ./Styles/input.css -o ./wwwroot/app.css --minify \
 && node scripts/copy-monaco.js

# 2) Build the .NET app
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src
COPY CollabWorkspace.csproj ./
RUN dotnet restore
COPY . .
COPY --from=assets /src/wwwroot ./wwwroot
RUN dotnet publish -c Release -o /out --no-restore

# 3) Runtime image
FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS runtime
WORKDIR /app
COPY --from=build /out ./
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
USER app
ENTRYPOINT ["dotnet", "CollabWorkspace.dll"]
