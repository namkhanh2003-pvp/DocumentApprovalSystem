using System.Text.Json;
using System.Text.Json.Serialization;
using Document.Api.Data;
using Document.Api.Models;
using Document.Api.Services;
using Microsoft.EntityFrameworkCore;
using Shared.Contracts;

var builder = WebApplication.CreateBuilder(args);

var jsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web);
jsonOptions.Converters.Add(new JsonStringEnumConverter());

builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
});

builder.Services.Configure<RabbitMqOptions>(
    builder.Configuration.GetSection(RabbitMqOptions.SectionName));

builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("DefaultConnection")));

builder.Services.AddSingleton<OutboxPublisherService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<OutboxPublisherService>());

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

var app = builder.Build();

await EnsureDatabaseReadyAsync(app.Services, app.Logger);

app.Use(async (context, next) =>
{
    const string headerName = "X-Correlation-Id";
    var correlationId = context.Request.Headers[headerName].FirstOrDefault();
    if (string.IsNullOrWhiteSpace(correlationId))
        correlationId = Guid.NewGuid().ToString("N");

    context.Items["CorrelationId"] = correlationId;
    context.Response.Headers[headerName] = correlationId;

    using (app.Logger.BeginScope(new Dictionary<string, object> { ["CorrelationId"] = correlationId }))
    {
        await next();
    }
});

app.UseSwagger();
app.UseSwaggerUI();

// Health Check
app.MapGet("/health", async (AppDbContext db, OutboxPublisherService outbox) =>
{
    var dbHealthy = await db.Database.CanConnectAsync();
    var status = dbHealthy ? "Healthy" : "Unhealthy";

    var payload = new
    {
        status,
        service = "Document.Api",
        database = dbHealthy ? "Connected" : "Disconnected",
        rabbitmq = outbox.IsConnected ? "Connected" : "Standby/Disconnected",
        timestampUtc = DateTime.UtcNow
    };

    return dbHealthy
        ? Results.Ok(payload)
        : Results.Json(payload, statusCode: StatusCodes.Status503ServiceUnavailable);
});

// Chức năng 1: Tạo tài liệu mới (Draft) + lưu lịch sử
app.MapPost("/documents", async (
    CreateDocumentRequest req,
    HttpContext httpContext,
    AppDbContext db,
    ILogger<Program> logger) =>
{
    if (string.IsNullOrWhiteSpace(req.Title) ||
        string.IsNullOrWhiteSpace(req.Content) ||
        string.IsNullOrWhiteSpace(req.Creator) ||
        string.IsNullOrWhiteSpace(req.Approver))
    {
        return Results.BadRequest("Title, Content, Creator và Approver không được để trống.");
    }

    var correlationId = GetCorrelationId(httpContext);
    var now = DateTime.UtcNow;

    var doc = new Document.Api.Models.Document
    {
        Title = req.Title.Trim(),
        Content = req.Content.Trim(),
        Creator = req.Creator.Trim(),
        Approver = req.Approver.Trim(),
        Status = DocumentStatus.Draft,
        CreatedAt = now,
        UpdatedAt = now
    };

    var history = new DocumentHistory
    {
        DocumentId = doc.Id,
        Action = "Created",
        FromStatus = null,
        ToStatus = DocumentStatus.Draft,
        Actor = doc.Creator,
        Note = "Tạo tài liệu nháp",
        CorrelationId = correlationId,
        CreatedAtUtc = now
    };

    db.Documents.Add(doc);
    db.DocumentHistories.Add(history);
    await db.SaveChangesAsync();

    logger.LogInformation("Created document {DocumentId} ({Title}) by {Creator}", doc.Id, doc.Title, doc.Creator);
    return Results.Created($"/documents/{doc.Id}", ToResponse(doc));
});

// Chức năng 7: Tra cứu danh sách tài liệu (lọc theo status, approver, creator)
app.MapGet("/documents", async (
    DocumentStatus? status,
    string? approver,
    string? creator,
    AppDbContext db) =>
{
    var query = db.Documents.AsQueryable();

    if (status.HasValue)
        query = query.Where(d => d.Status == status.Value);

    if (!string.IsNullOrWhiteSpace(approver))
    {
        var approverFilter = approver.Trim().ToLower();
        query = query.Where(d => d.Approver.ToLower().Contains(approverFilter));
    }

    if (!string.IsNullOrWhiteSpace(creator))
    {
        var creatorFilter = creator.Trim().ToLower();
        query = query.Where(d => d.Creator.ToLower().Contains(creatorFilter));
    }

    var docs = await query
        .OrderByDescending(d => d.UpdatedAt)
        .Select(d => new DocumentResponse(
            d.Id,
            d.Title,
            d.Content,
            d.Creator,
            d.Approver,
            d.Status,
            d.RejectionReason,
            d.CreatedAt,
            d.UpdatedAt))
        .ToListAsync();

    return Results.Ok(docs);
});

// Xem chi tiết 1 tài liệu kèm lịch sử xử lý
app.MapGet("/documents/{id:guid}", async (Guid id, AppDbContext db) =>
{
    var doc = await db.Documents
        .Include(d => d.Histories)
        .FirstOrDefaultAsync(d => d.Id == id);

    if (doc is null)
        return Results.NotFound($"Không tìm thấy tài liệu với Id: {id}");

    var histories = doc.Histories
        .OrderBy(h => h.CreatedAtUtc)
        .Select(h => new DocumentHistoryResponse(
            h.Id,
            h.Action,
            h.FromStatus,
            h.ToStatus,
            h.Actor,
            h.Note,
            h.CorrelationId,
            h.CreatedAtUtc))
        .ToList();

    var detail = new DocumentDetailResponse(
        doc.Id,
        doc.Title,
        doc.Content,
        doc.Creator,
        doc.Approver,
        doc.Status,
        doc.RejectionReason,
        doc.CreatedAt,
        doc.UpdatedAt,
        histories);

    return Results.Ok(detail);
});

// Chức năng 2: Gửi tài liệu vào quy trình phê duyệt (Draft -> Submitted)
app.MapPost("/documents/{id:guid}/submit", async (
    Guid id,
    HttpContext httpContext,
    AppDbContext db,
    ILogger<Program> logger) =>
{
    var doc = await db.Documents.FindAsync(id);
    if (doc is null)
        return Results.NotFound($"Không tìm thấy tài liệu với Id: {id}");

    if (doc.Status != DocumentStatus.Draft)
        return Results.BadRequest($"Chỉ có thể gửi tài liệu ở trạng thái Draft (trạng thái hiện tại: {doc.Status}).");

    var correlationId = GetCorrelationId(httpContext);
    var now = DateTime.UtcNow;
    var previousStatus = doc.Status;

    doc.Status = DocumentStatus.Submitted;
    doc.UpdatedAt = now;

    db.DocumentHistories.Add(new DocumentHistory
    {
        DocumentId = doc.Id,
        Action = "Submitted",
        FromStatus = previousStatus,
        ToStatus = DocumentStatus.Submitted,
        Actor = doc.Creator,
        Note = $"Gửi tới {doc.Approver}",
        CorrelationId = correlationId,
        CreatedAtUtc = now
    });

    db.OutboxMessages.Add(CreateOutboxMessage(
        doc, previousStatus, DocumentStatus.Submitted, doc.Creator, null,
        "document.submitted", correlationId, now, jsonOptions));

    await db.SaveChangesAsync();

    logger.LogInformation("Submitted document {DocumentId} to {Approver}", doc.Id, doc.Approver);
    return Results.Ok(ToResponse(doc));
});

// Chức năng 3a: Phê duyệt tài liệu (Submitted -> Approved)
app.MapPost("/documents/{id:guid}/approve", async (
    Guid id,
    HttpContext httpContext,
    AppDbContext db,
    ILogger<Program> logger) =>
{
    var doc = await db.Documents.FindAsync(id);
    if (doc is null)
        return Results.NotFound($"Không tìm thấy tài liệu với Id: {id}");

    if (doc.Status != DocumentStatus.Submitted)
        return Results.BadRequest($"Chỉ có thể phê duyệt tài liệu đang ở trạng thái Submitted (trạng thái hiện tại: {doc.Status}).");

    var correlationId = GetCorrelationId(httpContext);
    var now = DateTime.UtcNow;
    var previousStatus = doc.Status;

    doc.Status = DocumentStatus.Approved;
    doc.UpdatedAt = now;

    db.DocumentHistories.Add(new DocumentHistory
    {
        DocumentId = doc.Id,
        Action = "Approved",
        FromStatus = previousStatus,
        ToStatus = DocumentStatus.Approved,
        Actor = doc.Approver,
        Note = "Đã phê duyệt",
        CorrelationId = correlationId,
        CreatedAtUtc = now
    });

    db.OutboxMessages.Add(CreateOutboxMessage(
        doc, previousStatus, DocumentStatus.Approved, doc.Approver, null,
        "document.approved", correlationId, now, jsonOptions));

    await db.SaveChangesAsync();

    logger.LogInformation("Approved document {DocumentId} by {Approver}", doc.Id, doc.Approver);
    return Results.Ok(ToResponse(doc));
});

// Chức năng 3b: Từ chối tài liệu (Submitted -> Rejected)
app.MapPost("/documents/{id:guid}/reject", async (
    Guid id,
    RejectDocumentRequest? req,
    HttpContext httpContext,
    AppDbContext db,
    ILogger<Program> logger) =>
{
    var doc = await db.Documents.FindAsync(id);
    if (doc is null)
        return Results.NotFound($"Không tìm thấy tài liệu với Id: {id}");

    if (doc.Status != DocumentStatus.Submitted)
        return Results.BadRequest($"Chỉ có thể từ chối tài liệu đang ở trạng thái Submitted (trạng thái hiện tại: {doc.Status}).");

    var correlationId = GetCorrelationId(httpContext);
    var now = DateTime.UtcNow;
    var previousStatus = doc.Status;
    var reason = string.IsNullOrWhiteSpace(req?.Reason) ? null : req.Reason.Trim();

    doc.Status = DocumentStatus.Rejected;
    doc.RejectionReason = reason;
    doc.UpdatedAt = now;

    db.DocumentHistories.Add(new DocumentHistory
    {
        DocumentId = doc.Id,
        Action = "Rejected",
        FromStatus = previousStatus,
        ToStatus = DocumentStatus.Rejected,
        Actor = doc.Approver,
        Note = reason ?? "Từ chối không kèm lý do",
        CorrelationId = correlationId,
        CreatedAtUtc = now
    });

    db.OutboxMessages.Add(CreateOutboxMessage(
        doc, previousStatus, DocumentStatus.Rejected, doc.Approver, reason,
        "document.rejected", correlationId, now, jsonOptions));

    await db.SaveChangesAsync();

    logger.LogInformation("Rejected document {DocumentId} by {Approver}. Reason: {Reason}", doc.Id, doc.Approver, doc.RejectionReason);
    return Results.Ok(ToResponse(doc));
});

app.Run();

static string GetCorrelationId(HttpContext context) =>
    context.Items["CorrelationId"]?.ToString() ?? Guid.NewGuid().ToString("N");

static OutboxMessage CreateOutboxMessage(
    Document.Api.Models.Document doc,
    DocumentStatus previousStatus,
    DocumentStatus newStatus,
    string actor,
    string? note,
    string routingKey,
    string correlationId,
    DateTime occurredAtUtc,
    JsonSerializerOptions jsonOptions)
{
    var evt = new DocumentStatusChangedEvent(
        EventId: Guid.NewGuid(),
        DocumentId: doc.Id,
        Title: doc.Title,
        Creator: doc.Creator,
        Approver: doc.Approver,
        PreviousStatus: previousStatus,
        NewStatus: newStatus,
        Actor: actor,
        Note: note,
        CorrelationId: correlationId,
        OccurredAtUtc: occurredAtUtc);

    return new OutboxMessage
    {
        EventType = nameof(DocumentStatusChangedEvent),
        RoutingKey = routingKey,
        Payload = JsonSerializer.Serialize(evt, jsonOptions),
        CorrelationId = correlationId,
        CreatedAtUtc = occurredAtUtc
    };
}

static DocumentResponse ToResponse(Document.Api.Models.Document doc) => new(
    doc.Id,
    doc.Title,
    doc.Content,
    doc.Creator,
    doc.Approver,
    doc.Status,
    doc.RejectionReason,
    doc.CreatedAt,
    doc.UpdatedAt);

static async Task EnsureDatabaseReadyAsync(IServiceProvider services, ILogger logger)
{
    for (var attempt = 1; attempt <= 10; attempt++)
    {
        try
        {
            using var scope = services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.Database.EnsureCreatedAsync();
            logger.LogInformation("PostgreSQL database is ready.");
            return;
        }
        catch (Exception ex) when (attempt < 10)
        {
            logger.LogWarning(ex, "Waiting for PostgreSQL (attempt {Attempt}/10)...", attempt);
            await Task.Delay(TimeSpan.FromSeconds(2));
        }
    }
}
