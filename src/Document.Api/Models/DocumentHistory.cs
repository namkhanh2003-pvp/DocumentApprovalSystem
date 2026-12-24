using Shared.Contracts;

namespace Document.Api.Models;

public class DocumentHistory
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid DocumentId { get; set; }
    public string Action { get; set; } = string.Empty;
    public DocumentStatus? FromStatus { get; set; }
    public DocumentStatus ToStatus { get; set; }
    public string Actor { get; set; } = string.Empty;
    public string? Note { get; set; }
    public string CorrelationId { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    public Document? Document { get; set; }
}
