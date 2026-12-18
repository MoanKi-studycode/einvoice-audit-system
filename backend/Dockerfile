FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

COPY EInvoiceAudit.sln ./
COPY src/EInvoiceAudit.Domain/EInvoiceAudit.Domain.csproj src/EInvoiceAudit.Domain/
COPY src/EInvoiceAudit.Application/EInvoiceAudit.Application.csproj src/EInvoiceAudit.Application/
COPY src/EInvoiceAudit.Infrastructure/EInvoiceAudit.Infrastructure.csproj src/EInvoiceAudit.Infrastructure/
COPY src/EInvoiceAudit.Api/EInvoiceAudit.Api.csproj src/EInvoiceAudit.Api/

RUN dotnet restore src/EInvoiceAudit.Api/EInvoiceAudit.Api.csproj

COPY src/ src/
RUN dotnet publish src/EInvoiceAudit.Api/EInvoiceAudit.Api.csproj -c Release -o /app/publish /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS runtime
WORKDIR /app

RUN mkdir -p /app/certs/vn-ca /app/certs/cqt-ca /app/certs/crl /app/data/crl-archive \
    && chmod 0755 /app/certs /app/certs/vn-ca /app/certs/cqt-ca /app/certs/crl \
    && chown $APP_UID /app/data/crl-archive
COPY --from=build /app/publish .

USER $APP_UID

EXPOSE 8080
ENV ASPNETCORE_URLS=http://+:8080
ENTRYPOINT ["dotnet", "EInvoiceAudit.Api.dll"]
