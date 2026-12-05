# BFF .NET 10 — Pizzaria Digital (Sprint S0)
# Build context: ./src/server (ver docker-compose.yml)
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Pizzaria.slnx ./
COPY src/Pizzaria.Bff/Pizzaria.Bff.csproj src/Pizzaria.Bff/
COPY tests/Pizzaria.Bff.Tests/Pizzaria.Bff.Tests.csproj tests/Pizzaria.Bff.Tests/
RUN dotnet restore Pizzaria.slnx
COPY . .
RUN dotnet publish src/Pizzaria.Bff/Pizzaria.Bff.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app/publish .
ENV ASPNETCORE_URLS=http://+:5000
EXPOSE 5000
ENTRYPOINT ["dotnet", "Pizzaria.Bff.dll"]
