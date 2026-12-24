using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Notification.Service.Data;
using Notification.Service.Hubs;
using Notification.Service.Services;
using Npgsql;
using Shared.Contracts;

var builder = WebApplication.CreateBuilder(args);

builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
});

builder.Services.Configure<RabbitMqOptions>(
    builder.Configuration.GetSection(RabbitMqOptions.SectionName));

var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException("Missing DefaultConnection.");

builder.Services.AddDbContext<NotificationDbContext>(options =>
    options.UseNpgsql(connectionString));

builder.Services.AddSignalR()
    .AddJsonProtocol(options =>
    {
        options.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter());
    });

builder.Services.AddSingleton<RabbitMqNotificationConsumer>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<RabbitMqNotificationConsumer>());

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

var app = builder.Build();

await EnsureNotificationDatabaseReadyAsync(connectionString, app.Services, app.Logger);

app.UseSwagger();
app.UseSwaggerUI();

app.MapGet("/health", async (NotificationDbContext db, RabbitMqNotificationConsumer consumer) =>
{
    var dbHealthy = await db.Database.CanConnectAsync();
    var status = dbHealthy ? "Healthy" : "Unhealthy";

    var payload = new
    {
        status,
        service = "Notification.Service",
        database = dbHealthy ? "Connected" : "Disconnected",
        rabbitmq = consumer.IsConnected ? "Connected" : "Reconnecting",
        timestampUtc = DateTime.UtcNow
    };

    return dbHealthy
        ? Results.Ok(payload)
        : Results.Json(payload, statusCode: StatusCodes.Status503ServiceUnavailable);
});

app.MapGet("/notifications", async (string? recipient, NotificationDbContext db) =>
{
    var query = db.Notifications.AsQueryable();

    if (!string.IsNullOrWhiteSpace(recipient))
    {
        var filter = recipient.Trim().ToLower();
        query = query.Where(n => n.Recipient.ToLower() == filter);
    }

    var items = await query
        .OrderByDescending(n => n.CreatedAtUtc)
        .Take(50)
        .Select(n => new NotificationMessage(
            n.Id,
            n.EventId,
            n.DocumentId,
            n.Recipient,
            n.Title,
            n.Message,
            n.Status,
            n.CorrelationId,
            n.CreatedAtUtc))
        .ToListAsync();

    return Results.Ok(items);
});

app.MapHub<NotificationHub>("/hubs/notifications");

app.Run();

static async Task EnsureNotificationDatabaseReadyAsync(
    string connectionString,
    IServiceProvider services,
    ILogger logger)
{
    var csb = new NpgsqlConnectionStringBuilder(connectionString);
    var targetDatabase = csb.Database;

    for (var attempt = 1; attempt <= 10; attempt++)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(targetDatabase))
            {
                var adminCsb = new NpgsqlConnectionStringBuilder(connectionString)
                {
                    Database = "postgres"
                };

                await using var conn = new NpgsqlConnection(adminCsb.ConnectionString);
                await conn.OpenAsync();

                await using var checkCmd = new NpgsqlCommand(
                    "SELECT 1 FROM pg_database WHERE datname = @dbName", conn);
                checkCmd.Parameters.AddWithValue("dbName", targetDatabase);
                var exists = await checkCmd.ExecuteScalarAsync();

                if (exists is null)
                {
                    await using var createCmd = new NpgsqlCommand(
                        $"CREATE DATABASE \"{targetDatabase.Replace("\"", "")}\"", conn);
                    await createCmd.ExecuteNonQueryAsync();
                    logger.LogInformation("Created PostgreSQL database {Database}.", targetDatabase);
                }
            }

            using var scope = services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<NotificationDbContext>();
            await db.Database.EnsureCreatedAsync();
            logger.LogInformation("Notification PostgreSQL database is ready.");
            return;
        }
        catch (Exception ex) when (attempt < 10)
        {
            logger.LogWarning(ex, "Waiting for Notification PostgreSQL (attempt {Attempt}/10)...", attempt);
            await Task.Delay(TimeSpan.FromSeconds(2));
        }
    }
}
