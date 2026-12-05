FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src
COPY StockFlow.sln ./
COPY Directory.Build.props ./
COPY .editorconfig ./
COPY src/StockFlow.Domain/StockFlow.Domain.csproj src/StockFlow.Domain/
COPY src/StockFlow.Application/StockFlow.Application.csproj src/StockFlow.Application/
COPY src/StockFlow.Infrastructure/StockFlow.Infrastructure.csproj src/StockFlow.Infrastructure/
COPY src/StockFlow.Worker/StockFlow.Worker.csproj src/StockFlow.Worker/
RUN dotnet restore src/StockFlow.Worker/StockFlow.Worker.csproj
COPY . .
RUN dotnet publish src/StockFlow.Worker/StockFlow.Worker.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/runtime:8.0
WORKDIR /app
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "StockFlow.Worker.dll"]
