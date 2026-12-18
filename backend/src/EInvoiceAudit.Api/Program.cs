using System.Text.Json.Serialization;
using EInvoiceAudit.Api.Extensions;
using EInvoiceAudit.Api.Filters;
using EInvoiceAudit.Api.Middlewares;
using EInvoiceAudit.Application;
using EInvoiceAudit.Infrastructure;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers()
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());
    })
    .ConfigureApiBehaviorOptions(options =>
    {
        options.SuppressMapClientErrors = true;
        options.InvalidModelStateResponseFactory = InvalidModelStateProblemFactory.Create;
    });
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddProductionSecretsGuard();
builder.Services.AddApplication();
builder.Services.AddInfrastructure(builder.Configuration);
builder.Services.AddApiServices(builder.Configuration);

var app = builder.Build();

app.UseTrustedForwardedHeaders();
app.UseMiddleware<GlobalExceptionMiddleware>();
app.UseStatusCodePages(StatusCodeProblemWriter.WriteAsync);

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseRouting();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

app.MapGet("/health", () => Results.Ok(new { status = "healthy" }))
    .WithName("HealthCheck");

app.MapControllers();

app.Run();

public partial class Program;
