# syntax=docker/dockerfile:1

FROM mcr.microsoft.com/dotnet/sdk:11.0-resolute-aot AS build
WORKDIR /src
COPY Ghost.csproj packages.lock.json ./
RUN dotnet restore -r linux-x64
COPY . .
RUN dotnet publish -c Release -r linux-x64 --no-restore -o /app

# Chiseled: no shell, no package manager, runs as a non-root user by default.
FROM mcr.microsoft.com/dotnet/runtime-deps:11.0-resolute-chiseled
LABEL org.opencontainers.image.source="https://github.com/gustmrg/ghost" \
      org.opencontainers.image.title="ghost"
WORKDIR /app
COPY --from=build /app .
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
ENTRYPOINT ["/app/Ghost"]
