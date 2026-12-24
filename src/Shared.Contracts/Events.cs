namespace Shared.Contracts;

public static class RabbitMqTopology
{
    public const string EventsExchange = "document.events";
    public const string DeadLetterExchange = "document.events.dlx";
    public const string NotificationQueue = "notification.document.events";
    public const string NotificationDeadLetterQueue = "notification.document.events.dlq";
}

public record DocumentStatusChangedEvent(
    Guid EventId,
    Guid DocumentId,
    string Title,
    string Creator,
    string Approver,
    DocumentStatus PreviousStatus,
    DocumentStatus NewStatus,
    string Actor,
    string? Note,
    string CorrelationId,
    DateTime OccurredAtUtc);

public record NotificationMessage(
    Guid Id,
    Guid EventId,
    Guid DocumentId,
    string Recipient,
    string Title,
    string Message,
    DocumentStatus Status,
    string CorrelationId,
    DateTime CreatedAtUtc);
