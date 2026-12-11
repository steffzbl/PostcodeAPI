# Eén Dockerfile, twee images: --target api (ASP.NET) en --target lader (console).
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY PostcodeAPI-Docker.slnx ./
COPY src/PostcodeKern/PostcodeKern.csproj src/PostcodeKern/
COPY src/PostcodeApi/PostcodeApi.csproj src/PostcodeApi/
COPY src/PostcodeLader/PostcodeLader.csproj src/PostcodeLader/
COPY tests/PostcodeApi.Tests/PostcodeApi.Tests.csproj tests/PostcodeApi.Tests/
RUN dotnet restore PostcodeAPI-Docker.slnx
COPY . .
# Tests draaien bij elke build: een image met falende kernlogica wordt niet gemaakt
RUN dotnet test tests/PostcodeApi.Tests/PostcodeApi.Tests.csproj -c Release --no-restore
RUN dotnet publish src/PostcodeApi/PostcodeApi.csproj -c Release --no-restore -o /out/api \
 && dotnet publish src/PostcodeLader/PostcodeLader.csproj -c Release --no-restore -o /out/lader

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS api
WORKDIR /app
COPY --from=build /out/api .
# Commit en bouwtijd, voor de updatecontrole op de beheerpagina (GitHub Actions vult ze in)
ARG VERSIE=onbekend
ARG GEBOUWD=
ENV POSTCODEAPI_VERSIE=$VERSIE POSTCODEAPI_GEBOUWD=$GEBOUWD
# Poort instelbaar met ASPNETCORE_HTTP_PORTS
ENV ASPNETCORE_HTTP_PORTS=8080
# Tijdzone voor de planning op de beheerpagina; te wijzigen met TZ in de compose
ENV TZ=Europe/Amsterdam
EXPOSE 8080
USER app
HEALTHCHECK --interval=30s --timeout=5s --start-period=10s CMD ["dotnet", "PostcodeApi.dll", "--healthcheck"]
ENTRYPOINT ["dotnet", "PostcodeApi.dll"]

FROM mcr.microsoft.com/dotnet/runtime:10.0 AS lader
WORKDIR /app
COPY --from=build /out/lader .
ARG VERSIE=onbekend
# Tijdzone voor de planning (wekelijks, maandelijks, … om een vast uur); te wijzigen met TZ in de compose
ENV BAG_MAP=/data TZ=Europe/Amsterdam POSTCODEAPI_VERSIE=$VERSIE
VOLUME /data
ENTRYPOINT ["dotnet", "PostcodeLader.dll"]
# Standaard de lader-dienst: voert de taken van de beheerpagina en de planning uit. Los: status, bijwerken, test, lees …
CMD ["dienst"]
