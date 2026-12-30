FROM mcr.microsoft.com/dotnet/sdk:11.0-alpine AS build
WORKDIR /source

# Project files first, so packages are only downloaded again when they change.
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/BankApp.Domain/BankApp.Domain.csproj src/BankApp.Domain/
COPY src/BankApp.Api/BankApp.Api.csproj src/BankApp.Api/
RUN dotnet restore src/BankApp.Api/BankApp.Api.csproj

COPY .editorconfig ./
COPY src/ src/
RUN dotnet publish src/BankApp.Api/BankApp.Api.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:11.0-alpine
WORKDIR /app
COPY --from=build /app ./

# An ordinary user, not root. It cannot change the application's files.
USER $APP_UID
EXPOSE 8080
HEALTHCHECK --interval=10s --timeout=3s --start-period=30s \
    CMD wget -q -O /dev/null http://localhost:8080/health/ready || exit 1
ENTRYPOINT ["dotnet", "BankApp.Api.dll"]
