namespace Shared.Contracts;

public record CreateDocumentRequest(
    string Title,
    string Content,
    string Creator,
    string Approver);

public record RejectDocumentRequest(string? Reason);

public record DocumentResponse(
    Guid Id,
    string Title,
    string Content,
    string Creator,
    string Approver,
    DocumentStatus Status,
    string? RejectionReason,
    DateTime CreatedAt,
    DateTime UpdatedAt);
