FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY ["src/Approval.Client/Approval.Client.csproj", "src/Approval.Client/"]
COPY ["src/Shared.Contracts/Shared.Contracts.csproj", "src/Shared.Contracts/"]
RUN dotnet restore "src/Approval.Client/Approval.Client.csproj"

COPY src/Approval.Client/ src/Approval.Client/
COPY src/Shared.Contracts/ src/Shared.Contracts/
RUN dotnet publish "src/Approval.Client/Approval.Client.csproj" -c Release -o /app/publish /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/runtime:10.0 AS final
WORKDIR /app
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "Approval.Client.dll"]
