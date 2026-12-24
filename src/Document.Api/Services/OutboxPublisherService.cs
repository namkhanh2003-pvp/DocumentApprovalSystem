using System.Text;
using Document.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using Shared.Contracts;

namespace Document.Api.Services;

public class OutboxPublisherService(
    IServiceScopeFactory scopeFactory,
    IOptions<RabbitMqOptions> rabbitOptions,
    ILogger<OutboxPublisherService> logger) : BackgroundService
{
    private IConnection? _connection;
    private IChannel? _channel;

    public bool IsConnected => _connection is { IsOpen: true } && _channel is { IsOpen: true };

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("OutboxPublisherService started.");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ProcessPendingOutboxMessagesAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Error in OutboxPublisherService loop. Will retry shortly.");
                await ResetConnectionAsync();
            }

            await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
        }

        await ResetConnectionAsync();
    }

    private async Task ProcessPendingOutboxMessagesAsync(CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var pending = await db.OutboxMessages
            .Where(m => m.ProcessedAtUtc == null)
            .OrderBy(m => m.CreatedAtUtc)
            .Take(20)
            .ToListAsync(ct);

        if (pending.Count == 0)
            return;

        await EnsureChannelAsync(ct);

        foreach (var msg in pending)
        {
            try
            {
                var body = Encoding.UTF8.GetBytes(msg.Payload);
                var props = new BasicProperties
                {
                    Persistent = true,
                    MessageId = msg.Id.ToString(),
                    CorrelationId = msg.CorrelationId,
                    Type = msg.EventType,
                    ContentType = "application/json"
                };

                await _channel!.BasicPublishAsync(
                    exchange: RabbitMqTopology.EventsExchange,
                    routingKey: msg.RoutingKey,
                    mandatory: false,
                    basicProperties: props,
                    body: body,
                    cancellationToken: ct);

                msg.ProcessedAtUtc = DateTime.UtcNow;
                msg.LastError = null;

                logger.LogInformation(
                    "Published OutboxMessage {OutboxId} ({RoutingKey}) CorrelationId={CorrelationId}",
                    msg.Id, msg.RoutingKey, msg.CorrelationId);
            }
            catch (Exception ex)
            {
                msg.RetryCount++;
                msg.LastError = ex.Message.Length > 500 ? ex.Message[..500] : ex.Message;
                logger.LogWarning(ex,
                    "Failed to publish OutboxMessage {OutboxId} (Retry {RetryCount})",
                    msg.Id, msg.RetryCount);
                await ResetConnectionAsync();
                break;
            }
        }

        await db.SaveChangesAsync(ct);
    }

    private async Task EnsureChannelAsync(CancellationToken ct)
    {
        if (_connection is { IsOpen: true } && _channel is { IsOpen: true })
            return;

        await ResetConnectionAsync();

        var opts = rabbitOptions.Value;
        var factory = new ConnectionFactory
        {
            HostName = opts.Host,
            Port = opts.Port,
            UserName = opts.Username,
            Password = opts.Password,
            VirtualHost = opts.VirtualHost
        };

        _connection = await factory.CreateConnectionAsync(ct);
        _channel = await _connection.CreateChannelAsync(cancellationToken: ct);

        await _channel.ExchangeDeclareAsync(
            exchange: RabbitMqTopology.EventsExchange,
            type: ExchangeType.Topic,
            durable: true,
            autoDelete: false,
            cancellationToken: ct);

        logger.LogInformation("Connected to RabbitMQ at {Host}:{Port}", opts.Host, opts.Port);
    }

    private async Task ResetConnectionAsync()
    {
        if (_channel is not null)
        {
            try { await _channel.DisposeAsync(); } catch { /* ignore */ }
            _channel = null;
        }

        if (_connection is not null)
        {
            try { await _connection.DisposeAsync(); } catch { /* ignore */ }
            _connection = null;
        }
    }
}
