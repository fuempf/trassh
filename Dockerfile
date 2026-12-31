# Build stage
FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src

# Restore with only project files for better layer caching
COPY DB/DB.csproj DB/
COPY GeoLocation/GeoLocation.csproj GeoLocation/
COPY Honeypots/Honeypots.csproj Honeypots/
COPY Web/Web.csproj Web/
RUN dotnet restore Web/Web.csproj

# Copy everything and publish
COPY . .
RUN dotnet publish Web/Web.csproj -c Release -o /app/publish /p:UseAppHost=false

# Runtime stage
FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS runtime
WORKDIR /app
COPY --from=build /app/publish .

# Dashboard + honeypot ports (defaults; override with -p / env)
EXPOSE 5004 2222 8080 2121 2323 1110 1025 1143

ENV Urls=http://+:5004 \
    ASPNETCORE_ENVIRONMENT=Production

# Non-root user; App_Data holds the SSH host key, /app/data the IP2Location CSV
# (mounted read-only from the host, see docker-compose.yml)
RUN useradd --create-home --shell /usr/sbin/nologin trassh \
    && mkdir -p /app/App_Data /app/data \
    && chown -R trassh:trassh /app
USER trassh

ENTRYPOINT ["dotnet", "Web.dll"]
