FROM mcr.microsoft.com/dotnet/sdk:10.0.404 AS build
WORKDIR /src

COPY global.json nuget.config ./
COPY WaldoGifted.HostedAgent/WaldoGifted.HostedAgent.csproj WaldoGifted.HostedAgent/
COPY WaldoGifted.Agents/WaldoGifted.Agents.csproj WaldoGifted.Agents/
COPY WaldoGifted.ServiceDefaults/WaldoGifted.ServiceDefaults.csproj WaldoGifted.ServiceDefaults/
RUN dotnet restore WaldoGifted.HostedAgent/WaldoGifted.HostedAgent.csproj

COPY WaldoGifted.HostedAgent/ WaldoGifted.HostedAgent/
COPY WaldoGifted.Agents/ WaldoGifted.Agents/
COPY WaldoGifted.ServiceDefaults/ WaldoGifted.ServiceDefaults/
RUN dotnet publish WaldoGifted.HostedAgent/WaldoGifted.HostedAgent.csproj \
    -c Release --no-restore -o /app/publish /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app
COPY --from=build /app/publish .
ENV ASPNETCORE_URLS=http://+:8088
EXPOSE 8088
USER $APP_UID
ENTRYPOINT ["dotnet", "WaldoGifted.HostedAgent.dll"]
