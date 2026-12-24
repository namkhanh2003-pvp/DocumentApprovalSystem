using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Notification.Service.Data;
using Notification.Service.Hubs;
using Notification.Service.Models;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using Shared.Contracts;

namespace Notification.Service.Services;

public class RabbitMqNotificationConsumer(
    IServiceScopeFactory scopeFactory,
    IHubContext<NotificationHub> hubContext,
    IOptions<RabbitMqOptions> rabbitOptions,
    ILogger<RabbitMqNotificationConsumer> logger) : BackgroundService
{
    private readonly JsonSerializerOptions _jsonOptions = CreateJsonOptions();
    private IConnection? _connection;
    private IChannel? _channel;

    public bool IsConnected => _connection is { IsOpen: true } && _channel is { IsOpen: true };

    private static JsonSerializerOptions CreateJsonOptions()
    {
        var opts = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        opts.Converters.Add(new JsonStringEnumConverter());
        return opts;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("RabbitMqNotificationConsumer started.");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await EnsureConnectedAndConsumingAsync(stoppingToken);
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "RabbitMQ consumer connection lost or unavailable. Retrying in 3 seconds...");
                await ResetConnectionAsync();
                await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);
            }
        }

        await ResetConnectionAsync();
    }

    private async Task EnsureConnectedAndConsumingAsync(CancellationToken ct)
    {
        if (IsConnected)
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

        await _channel.BasicQosAsync(prefetchSize: 0, prefetchCount: 10, global: false, cancellationToken: ct);

        await _channel.ExchangeDeclareAsync(
            exchange: RabbitMqTopology.DeadLetterExchange,
            type: ExchangeType.Topic,
            durable: true,
            autoDelete: false,
            cancellationToken: ct);

        await _channel.QueueDeclareAsync(
            queue: RabbitMqTopology.NotificationDeadLetterQueue,
            durable: true,
            exclusive: false,
            autoDelete: false,
            cancellationToken: ct);

        await _channel.QueueBindAsync(
            queue: RabbitMqTopology.NotificationDeadLetterQueue,
            exchange: RabbitMqTopology.DeadLetterExchange,
            routingKey: "#",
            cancellationToken: ct);

        await _channel.ExchangeDeclareAsync(
            exchange: RabbitMqTopology.EventsExchange,
            type: ExchangeType.Topic,
            durable: true,
            autoDelete: false,
            cancellationToken: ct);

        var queueArgs = new Dictionary<string, object?>
        {
            ["x-dead-letter-exchange"] = RabbitMqTopology.DeadLetterExchange
        };

        await _channel.QueueDeclareAsync(
            queue: RabbitMqTopology.NotificationQueue,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: queueArgs,
            cancellationToken: ct);

        await _channel.QueueBindAsync(
            queue: RabbitMqTopology.NotificationQueue,
            exchange: RabbitMqTopology.EventsExchange,
            routingKey: "document.*",
            cancellationToken: ct);

        var consumer = new AsyncEventingBasicConsumer(_channel);
        consumer.ReceivedAsync += async (_, ea) => await HandleMessageAsync(ea, ct);

        await _channel.BasicConsumeAsync(
            queue: RabbitMqTopology.NotificationQueue,
            autoAck: false,
            consumer: consumer,
            cancellationToken: ct);

        logger.LogInformation(
            "Connected to RabbitMQ at {Host}:{Port} and consuming queue {Queue}",
            opts.Host, opts.Port, RabbitMqTopology.NotificationQueue);
    }

    private async Task HandleMessageAsync(BasicDeliverEventArgs ea, CancellationToken ct)
    {
        if (_channel is null) return;

        var rawBody = Encoding.UTF8.GetString(ea.Body.ToArray());
        DocumentStatusChangedEvent? evt;

        try
        {
            evt = JsonSerializer.Deserialize<DocumentStatusChangedEvent>(rawBody, _jsonOptions);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Invalid event payload. Sending message to DLQ. RoutingKey={RoutingKey}", ea.RoutingKey);
            await _channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: false, cancellationToken: ct);
            return;
        }

        if (evt is null)
        {
            logger.LogError("Deserialized event is null. Sending message to DLQ.");
            await _channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: false, cancellationToken: ct);
            return;
        }

        using var scopeLog = logger.BeginScope(new Dictionary<string, object>
        {
            ["CorrelationId"] = evt.CorrelationId,
            ["EventId"] = evt.EventId
        });

        const int maxAttempts = 3;
        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            try
            {
                await ProcessEventAsync(evt, ct);
                await _channel.BasicAckAsync(ea.DeliveryTag, multiple: false, cancellationToken: ct);
                return;
            }
            catch (Exception ex) when (attempt < maxAttempts)
            {
                logger.LogWarning(ex,
                    "Error processing EventId={EventId} (attempt {Attempt}/{MaxAttempts}). Retrying...",
                    evt.EventId, attempt, maxAttempts);
                await Task.Delay(TimeSpan.FromMilliseconds(500 * attempt), ct);
            }
            catch (Exception ex)
            {
                logger.LogError(ex,
                    "Failed to process EventId={EventId} after {MaxAttempts} attempts. Routing to DLQ.",
                    evt.EventId, maxAttempts);
                await _channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: false, cancellationToken: ct);
                return;
            }
        }
    }

    private async Task ProcessEventAsync(DocumentStatusChangedEvent evt, CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NotificationDbContext>();

        var alreadyProcessed = await db.ProcessedEvents
            .AnyAsync(p => p.EventId == evt.EventId, ct);

        if (alreadyProcessed)
        {
            logger.LogInformation("Duplicate EventId={EventId} ignored (Idempotent Consumer).", evt.EventId);
            return;
        }

        var notifications = BuildNotifications(evt);

        db.Notifications.AddRange(notifications);
        db.ProcessedEvents.Add(new ProcessedEvent
        {
            EventId = evt.EventId,
            EventType = nameof(DocumentStatusChangedEvent),
            CorrelationId = evt.CorrelationId,
            ProcessedAtUtc = DateTime.UtcNow
        });

        await db.SaveChangesAsync(ct);

        foreach (var record in notifications)
        {
            var dto = new NotificationMessage(
                record.Id,
                record.EventId,
                record.DocumentId,
                record.Recipient,
                record.Title,
                record.Message,
                record.Status,
                record.CorrelationId,
                record.CreatedAtUtc);

            await hubContext.Clients
                .Group(NotificationHub.GetUserGroup(record.Recipient))
                .SendAsync("ReceiveNotification", dto, ct);

            logger.LogInformation(
                "Sent notification {NotificationId} to {Recipient} for Document {DocumentId} ({Status})",
                record.Id, record.Recipient, record.DocumentId, record.Status);
        }
    }

    private static List<NotificationRecord> BuildNotifications(DocumentStatusChangedEvent evt)
    {
        var now = DateTime.UtcNow;
        var list = new List<NotificationRecord>();

        switch (evt.NewStatus)
        {
            case DocumentStatus.Submitted:
                list.Add(CreateRecord(evt, evt.Approver,
                    $"Tài liệu '{evt.Title}' từ {evt.Creator} đang chờ bạn phê duyệt.", now));
                if (!string.Equals(evt.Creator, evt.Approver, StringComparison.OrdinalIgnoreCase))
                {
                    list.Add(CreateRecord(evt, evt.Creator,
                        $"Tài liệu '{evt.Title}' đã được gửi tới {evt.Approver}.", now));
                }
                break;

            case DocumentStatus.Approved:
                list.Add(CreateRecord(evt, evt.Creator,
                    $"Tài liệu '{evt.Title}' đã được {evt.Approver} phê duyệt.", now));
                if (!string.Equals(evt.Creator, evt.Approver, StringComparison.OrdinalIgnoreCase))
                {
                    list.Add(CreateRecord(evt, evt.Approver,
                        $"Bạn đã phê duyệt tài liệu '{evt.Title}'.", now));
                }
                break;

            case DocumentStatus.Rejected:
                var reasonText = string.IsNullOrWhiteSpace(evt.Note) ? "Không có lý do" : evt.Note;
                list.Add(CreateRecord(evt, evt.Creator,
                    $"Tài liệu '{evt.Title}' đã bị {evt.Approver} từ chối. Lý do: {reasonText}", now));
                if (!string.Equals(evt.Creator, evt.Approver, StringComparison.OrdinalIgnoreCase))
                {
                    list.Add(CreateRecord(evt, evt.Approver,
                        $"Bạn đã từ chối tài liệu '{evt.Title}'. Lý do: {reasonText}", now));
                }
                break;
        }

        return list;
    }

    private static NotificationRecord CreateRecord(
        DocumentStatusChangedEvent evt,
        string recipient,
        string message,
        DateTime createdAtUtc) => new()
        {
            EventId = evt.EventId,
            DocumentId = evt.DocumentId,
            Recipient = recipient,
            Title = evt.Title,
            Message = message,
            Status = evt.NewStatus,
            CorrelationId = evt.CorrelationId,
            CreatedAtUtc = createdAtUtc
        };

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
