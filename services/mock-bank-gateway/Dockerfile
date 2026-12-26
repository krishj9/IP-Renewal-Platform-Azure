FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src
COPY . .
RUN dotnet restore src/MockBank.Host/MockBank.Host.csproj
RUN dotnet publish src/MockBank.Host/MockBank.Host.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS runtime
WORKDIR /app
EXPOSE 8090
ENV ASPNETCORE_URLS=http://+:8090
COPY --from=build /app/publish .
USER 1654
ENTRYPOINT ["dotnet", "MockBank.Host.dll"]
