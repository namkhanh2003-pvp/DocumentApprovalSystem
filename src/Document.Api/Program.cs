using System.Text.Json.Serialization;
using Document.Api.Data;
using Microsoft.EntityFrameworkCore;
using Shared.Contracts;

var builder = WebApplication.CreateBuilder(args);

builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
});

builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("DefaultConnection")));

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    db.Database.EnsureCreated();
}

app.UseSwagger();
app.UseSwaggerUI();

// Chức năng 1: Tạo tài liệu mới (mặc định trạng thái Draft)
app.MapPost("/documents", async (CreateDocumentRequest req, AppDbContext db, ILogger<Program> logger) =>
{
    if (string.IsNullOrWhiteSpace(req.Title) ||
        string.IsNullOrWhiteSpace(req.Content) ||
        string.IsNullOrWhiteSpace(req.Creator) ||
        string.IsNullOrWhiteSpace(req.Approver))
    {
        return Results.BadRequest("Title, Content, Creator và Approver không được để trống.");
    }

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

    db.Documents.Add(doc);
    await db.SaveChangesAsync();

    logger.LogInformation("Created document {DocumentId} ({Title}) by {Creator}", doc.Id, doc.Title, doc.Creator);
    return Results.Created($"/documents/{doc.Id}", ToResponse(doc));
});

// Lấy danh sách tài liệu
app.MapGet("/documents", async (AppDbContext db) =>
{
    var docs = await db.Documents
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

// Xem chi tiết 1 tài liệu
app.MapGet("/documents/{id:guid}", async (Guid id, AppDbContext db) =>
{
    var doc = await db.Documents.FindAsync(id);
    return doc is null
        ? Results.NotFound($"Không tìm thấy tài liệu với Id: {id}")
        : Results.Ok(ToResponse(doc));
});

// Chức năng 2: Gửi tài liệu vào quy trình phê duyệt (Draft -> Submitted)
app.MapPost("/documents/{id:guid}/submit", async (Guid id, AppDbContext db, ILogger<Program> logger) =>
{
    var doc = await db.Documents.FindAsync(id);
    if (doc is null)
        return Results.NotFound($"Không tìm thấy tài liệu với Id: {id}");

    if (doc.Status != DocumentStatus.Draft)
        return Results.BadRequest($"Chỉ có thể gửi tài liệu ở trạng thái Draft (trạng thái hiện tại: {doc.Status}).");

    doc.Status = DocumentStatus.Submitted;
    doc.UpdatedAt = DateTime.UtcNow;
    await db.SaveChangesAsync();

    logger.LogInformation("Submitted document {DocumentId} to {Approver}", doc.Id, doc.Approver);
    return Results.Ok(ToResponse(doc));
});

// Chức năng 3a: Phê duyệt tài liệu (Submitted -> Approved)
app.MapPost("/documents/{id:guid}/approve", async (Guid id, AppDbContext db, ILogger<Program> logger) =>
{
    var doc = await db.Documents.FindAsync(id);
    if (doc is null)
        return Results.NotFound($"Không tìm thấy tài liệu với Id: {id}");

    if (doc.Status != DocumentStatus.Submitted)
        return Results.BadRequest($"Chỉ có thể phê duyệt tài liệu đang ở trạng thái Submitted (trạng thái hiện tại: {doc.Status}).");

    doc.Status = DocumentStatus.Approved;
    doc.UpdatedAt = DateTime.UtcNow;
    await db.SaveChangesAsync();

    logger.LogInformation("Approved document {DocumentId} by {Approver}", doc.Id, doc.Approver);
    return Results.Ok(ToResponse(doc));
});

// Chức năng 3b: Từ chối tài liệu (Submitted -> Rejected)
app.MapPost("/documents/{id:guid}/reject", async (Guid id, RejectDocumentRequest? req, AppDbContext db, ILogger<Program> logger) =>
{
    var doc = await db.Documents.FindAsync(id);
    if (doc is null)
        return Results.NotFound($"Không tìm thấy tài liệu với Id: {id}");

    if (doc.Status != DocumentStatus.Submitted)
        return Results.BadRequest($"Chỉ có thể từ chối tài liệu đang ở trạng thái Submitted (trạng thái hiện tại: {doc.Status}).");

    doc.Status = DocumentStatus.Rejected;
    doc.RejectionReason = string.IsNullOrWhiteSpace(req?.Reason) ? null : req.Reason.Trim();
    doc.UpdatedAt = DateTime.UtcNow;
    await db.SaveChangesAsync();

    logger.LogInformation("Rejected document {DocumentId} by {Approver}. Reason: {Reason}", doc.Id, doc.Approver, doc.RejectionReason);
    return Results.Ok(ToResponse(doc));
});

app.Run();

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
