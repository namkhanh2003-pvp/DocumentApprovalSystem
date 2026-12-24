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

public record DocumentHistoryResponse(
    Guid Id,
    string Action,
    DocumentStatus? FromStatus,
    DocumentStatus ToStatus,
    string Actor,
    string? Note,
    string CorrelationId,
    DateTime CreatedAtUtc);

public record DocumentDetailResponse(
    Guid Id,
    string Title,
    string Content,
    string Creator,
    string Approver,
    DocumentStatus Status,
    string? RejectionReason,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    IReadOnlyList<DocumentHistoryResponse> Histories);
