using DMS.API.Middleware;
using DMS.API.Messaging;
using DMS.BLL;
using DMS.BLL.Interfaces.Services;
using DMS.DAL;
using Microsoft.EntityFrameworkCore;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using DMS.BLL.Interfaces.Repositories;
using DMS.DAL.Search;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container
builder.Services.AddControllers().AddJsonOptions(options => options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));

// Learn more about configuring Swagger/OpenAPI at https://aka.ms/aspnetcore/swashbuckle
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

builder.Services.AddHealthChecks();

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.Authority = builder.Configuration["Authentication:Authority"];
        options.MetadataAddress =
            builder.Configuration["Authentication:MetadataAddress"] ?? string.Empty;
        options.Audience = builder.Configuration["Authentication:Audience"];
        options.RequireHttpsMetadata = false; // Local Keycloak uses HTTP.
    });

builder.Services.AddAuthorization();

builder.Services.AddOptions<RabbitMqOptions>()
    .Bind(builder.Configuration.GetSection(RabbitMqOptions.SectionName))
    .Validate(settings => !string.IsNullOrWhiteSpace(settings.HostName), "RabbitMQ host is required.")
    .Validate(settings => settings.Port is > 0 and <= 65535, "RabbitMQ port must be between 1 and 65535.")
    .Validate(settings => !string.IsNullOrWhiteSpace(settings.UserName), "RabbitMQ username is required.")
    .Validate(settings => !string.IsNullOrWhiteSpace(settings.Password), "RabbitMQ password is required.")
    .Validate(settings => !string.IsNullOrWhiteSpace(settings.QueueName), "RabbitMQ queue name is required.")
    .Validate(settings => !string.IsNullOrWhiteSpace(settings.SummaryQueueName) && settings.SummaryQueueName != settings.QueueName, "A distinct summary queue name is required.")
    .ValidateOnStart();
builder.Services.AddSingleton<RabbitMqConnection>();
builder.Services.AddHostedService(provider => provider.GetRequiredService<RabbitMqConnection>());
builder.Services.AddHostedService<SummaryQueueConsumer>();
builder.Services.AddSingleton<IOcrQueuePublisher>(provider => new OcrQueuePublisher(
    provider.GetRequiredService<RabbitMqConnection>().Connection,
    provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<RabbitMqOptions>>(),
    provider.GetRequiredService<ILogger<OcrQueuePublisher>>()));

// Application layers
builder.Services.AddBusinessLogic();
builder.Services.AddDataAccess(builder.Configuration);

builder.Services.AddHttpClient<IDocumentSearchIndex, ElasticsearchDocumentSearchIndex>(client =>
{
    var url = builder.Configuration["Elasticsearch:Url"] ?? "http://127.0.0.1:9200";
    var index = builder.Configuration["Elasticsearch:IndexName"] ?? "dms-documents";

    client.BaseAddress = new Uri($"{url.TrimEnd('/')}/{Uri.EscapeDataString(index)}/");
    client.Timeout = TimeSpan.FromSeconds(10);
});

var app = builder.Build();

// Apply pending EF Core migrations automatically on startup
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<DmsDbContext>();
    db.Database.Migrate();
}

// Configure the HTTP request pipeline
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseMiddleware<ExceptionHandlingMiddleware>();

//app.UseHttpsRedirection();

app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();
app.MapHealthChecks("/health");

app.Run();
