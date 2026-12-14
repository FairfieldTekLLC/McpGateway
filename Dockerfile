FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src
COPY HQ.MCPGateway.csproj ./
RUN dotnet restore HQ.MCPGateway.csproj
COPY . .
RUN dotnet publish HQ.MCPGateway.csproj -c Release -o /app/publish /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app
COPY --from=build /app/publish .
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "HQ.MCPGateway.dll"]
