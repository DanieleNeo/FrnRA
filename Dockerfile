FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY FrnRA.Server/ ./FrnRA.Server/
COPY FrnRA.Common/ ./FrnRA.Common/
COPY FrnRA.Comunication/ ./FrnRA.Comunication/
COPY FrnRA.Messages/ ./FrnRA.Messages/
COPY FrnRA.Utils/ ./FrnRA.Utils/
COPY Lzma/ ./Lzma/

RUN dotnet restore ./FrnRA.Server/FrnRA.Server.csproj
RUN dotnet publish ./FrnRA.Server/FrnRA.Server.csproj -c Release -o /out --no-restore

FROM mcr.microsoft.com/dotnet/runtime:10.0
LABEL io.hass.type="addon"
WORKDIR /app
COPY --from=build /out/ ./
CMD ["dotnet", "FrnRA.Server.dll"]
