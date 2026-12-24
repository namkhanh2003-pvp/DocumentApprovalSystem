FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY ["src/Notification.Service/Notification.Service.csproj", "src/Notification.Service/"]
COPY ["src/Shared.Contracts/Shared.Contracts.csproj", "src/Shared.Contracts/"]
RUN dotnet restore "src/Notification.Service/Notification.Service.csproj"

COPY src/Notification.Service/ src/Notification.Service/
COPY src/Shared.Contracts/ src/Shared.Contracts/
RUN dotnet publish "src/Notification.Service/Notification.Service.csproj" -c Release -o /app/publish /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app
EXPOSE 8080
ENV ASPNETCORE_URLS=http://+:8080

COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "Notification.Service.dll"]
