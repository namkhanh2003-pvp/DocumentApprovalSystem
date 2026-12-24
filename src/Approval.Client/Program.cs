using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Configuration;
using Shared.Contracts;

var config = new ConfigurationBuilder()
    .SetBasePath(AppContext.BaseDirectory)
    .AddJsonFile("appsettings.json", optional: true)
    .AddEnvironmentVariables()
    .Build();

var documentApiUrl = config["DocumentApi:BaseUrl"] ?? "http://localhost:5118";
var notificationUrl = config["NotificationService:BaseUrl"] ?? "http://localhost:5119";

var jsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web);
jsonOptions.Converters.Add(new JsonStringEnumConverter());

using var documentHttp = new HttpClient { BaseAddress = new Uri(documentApiUrl) };
using var notificationHttp = new HttpClient { BaseAddress = new Uri(notificationUrl) };

Console.OutputEncoding = System.Text.Encoding.UTF8;
Console.InputEncoding = System.Text.Encoding.UTF8;
Console.WriteLine($"=== Approval Client (.NET 10) ===");
Console.WriteLine($"Document API:         {documentApiUrl}");
Console.WriteLine($"Notification Service: {notificationUrl}");

Console.Write("Nhập tên tài khoản của bạn để nhận thông báo real-time (vd: khanh): ");
var currentUser = Console.ReadLine()?.Trim();
if (string.IsNullOrWhiteSpace(currentUser))
    currentUser = "guest";

var hubConnection = new HubConnectionBuilder()
    .WithUrl($"{notificationUrl.TrimEnd('/')}/hubs/notifications")
    .WithAutomaticReconnect()
    .Build();

hubConnection.On<NotificationMessage>("ReceiveNotification", msg =>
{
    Console.WriteLine();
    Console.WriteLine($"[REAL-TIME NOTIFICATION] ({msg.CreatedAtUtc:HH:mm:ss} UTC) [{msg.Status}]");
    Console.WriteLine($"  Tài liệu: {msg.Title} ({msg.DocumentId})");
    Console.WriteLine($"  Nội dung: {msg.Message}");
    Console.WriteLine($"  CorrelationId: {msg.CorrelationId}");
    Console.Write("Chọn chức năng: ");
});

hubConnection.Reconnected += async _ =>
{
    try
    {
        await hubConnection.InvokeAsync("Subscribe", currentUser);
    }
    catch
    {
        // ignore transient reconnect errors
    }
};

try
{
    await hubConnection.StartAsync();
    await hubConnection.InvokeAsync("Subscribe", currentUser);
    Console.WriteLine($"Đã kết nối SignalR cho người dùng '{currentUser}'.");
}
catch (Exception ex)
{
    Console.WriteLine($"Chưa kết nối được SignalR ({ex.Message}). Bạn vẫn có thể thao tác API bình thường.");
}

while (true)
{
    Console.WriteLine();
    Console.WriteLine($"--- Menu ({currentUser}) ---");
    Console.WriteLine("1. Tạo tài liệu mới (Draft)");
    Console.WriteLine("2. Tra cứu / Lọc danh sách tài liệu");
    Console.WriteLine("3. Xem chi tiết tài liệu & lịch sử xử lý");
    Console.WriteLine("4. Gửi duyệt tài liệu (Submit)");
    Console.WriteLine("5. Phê duyệt tài liệu (Approve)");
    Console.WriteLine("6. Từ chối tài liệu (Reject)");
    Console.WriteLine("7. Xem thông báo đã lưu của tôi");
    Console.WriteLine("0. Thoát");
    Console.Write("Chọn chức năng: ");

    var choice = Console.ReadLine()?.Trim();
    if (choice is null || choice == "0") break;

    try
    {
        switch (choice)
        {
            case "1":
                Console.Write("Tiêu đề: ");
                var title = Console.ReadLine() ?? "";
                Console.Write("Nội dung: ");
                var content = Console.ReadLine() ?? "";
                Console.Write($"Người tạo (mặc định '{currentUser}'): ");
                var creatorInput = Console.ReadLine()?.Trim();
                var creator = string.IsNullOrWhiteSpace(creatorInput) ? currentUser : creatorInput;
                Console.Write("Người phê duyệt (Approver): ");
                var approver = Console.ReadLine() ?? "";

                var createRes = await documentHttp.PostAsJsonAsync(
                    "/documents",
                    new CreateDocumentRequest(title, content, creator, approver),
                    jsonOptions);
                await PrintResponseAsync(createRes, jsonOptions);
                break;

            case "2":
                Console.Write("Lọc theo trạng thái (Draft/Submitted/Approved/Rejected, bỏ trống = tất cả): ");
                var statusFilter = Console.ReadLine()?.Trim();
                Console.Write("Lọc theo Approver (bỏ trống = tất cả): ");
                var approverFilter = Console.ReadLine()?.Trim();
                Console.Write("Lọc theo Creator (bỏ trống = tất cả): ");
                var creatorFilter = Console.ReadLine()?.Trim();

                var queryParts = new List<string>();
                if (!string.IsNullOrWhiteSpace(statusFilter))
                    queryParts.Add($"status={Uri.EscapeDataString(statusFilter)}");
                if (!string.IsNullOrWhiteSpace(approverFilter))
                    queryParts.Add($"approver={Uri.EscapeDataString(approverFilter)}");
                if (!string.IsNullOrWhiteSpace(creatorFilter))
                    queryParts.Add($"creator={Uri.EscapeDataString(creatorFilter)}");

                var listUrl = queryParts.Count == 0
                    ? "/documents"
                    : $"/documents?{string.Join("&", queryParts)}";

                var listRes = await documentHttp.GetAsync(listUrl);
                await PrintListAsync(listRes, jsonOptions);
                break;

            case "3":
                Console.Write("Nhập Document Id: ");
                var detailId = Console.ReadLine()?.Trim();
                var detailRes = await documentHttp.GetAsync($"/documents/{detailId}");
                await PrintDetailAsync(detailRes, jsonOptions);
                break;

            case "4":
                Console.Write("Nhập Document Id cần gửi duyệt: ");
                var submitId = Console.ReadLine()?.Trim();
                var submitRes = await documentHttp.PostAsync($"/documents/{submitId}/submit", null);
                await PrintResponseAsync(submitRes, jsonOptions);
                break;

            case "5":
                Console.Write("Nhập Document Id cần phê duyệt: ");
                var approveId = Console.ReadLine()?.Trim();
                var approveRes = await documentHttp.PostAsync($"/documents/{approveId}/approve", null);
                await PrintResponseAsync(approveRes, jsonOptions);
                break;

            case "6":
                Console.Write("Nhập Document Id cần từ chối: ");
                var rejectId = Console.ReadLine()?.Trim();
                Console.Write("Lý do từ chối (có thể bỏ trống): ");
                var reason = Console.ReadLine();
                var rejectRes = await documentHttp.PostAsJsonAsync(
                    $"/documents/{rejectId}/reject",
                    new RejectDocumentRequest(reason),
                    jsonOptions);
                await PrintResponseAsync(rejectRes, jsonOptions);
                break;

            case "7":
                var notifRes = await notificationHttp.GetAsync($"/notifications?recipient={Uri.EscapeDataString(currentUser)}");
                await PrintNotificationsAsync(notifRes, jsonOptions);
                break;

            default:
                Console.WriteLine("Lựa chọn không hợp lệ.");
                break;
        }
    }
    catch (Exception ex)
    {
        Console.WriteLine($"Lỗi kết nối API: {ex.Message}");
    }
}

await hubConnection.DisposeAsync();

static async Task PrintResponseAsync(HttpResponseMessage response, JsonSerializerOptions options)
{
    Console.WriteLine($"Status: {(int)response.StatusCode} {response.StatusCode}");
    if (response.IsSuccessStatusCode)
    {
        var doc = await response.Content.ReadFromJsonAsync<DocumentResponse>(options);
        if (doc is not null) PrintDocument(doc);
        return;
    }

    var body = await response.Content.ReadAsStringAsync();
    Console.WriteLine($"Error: {body}");
}

static async Task PrintDetailAsync(HttpResponseMessage response, JsonSerializerOptions options)
{
    Console.WriteLine($"Status: {(int)response.StatusCode} {response.StatusCode}");
    if (!response.IsSuccessStatusCode)
    {
        Console.WriteLine($"Error: {await response.Content.ReadAsStringAsync()}");
        return;
    }

    var detail = await response.Content.ReadFromJsonAsync<DocumentDetailResponse>(options);
    if (detail is null) return;

    Console.WriteLine($"Id: {detail.Id}");
    Console.WriteLine($"Title: {detail.Title} | Status: {detail.Status}");
    Console.WriteLine($"Content: {detail.Content}");
    Console.WriteLine($"Creator: {detail.Creator} -> Approver: {detail.Approver}");
    if (!string.IsNullOrWhiteSpace(detail.RejectionReason))
        Console.WriteLine($"RejectionReason: {detail.RejectionReason}");
    Console.WriteLine($"UpdatedAt: {detail.UpdatedAt:O}");
    Console.WriteLine("Lịch sử xử lý:");
    foreach (var h in detail.Histories)
    {
        var from = h.FromStatus?.ToString() ?? "None";
        Console.WriteLine($"  - [{h.CreatedAtUtc:HH:mm:ss} UTC] {h.Action}: {from} -> {h.ToStatus} | Actor: {h.Actor} | Note: {h.Note} | CorrId: {h.CorrelationId}");
    }
}

static async Task PrintListAsync(HttpResponseMessage response, JsonSerializerOptions options)
{
    Console.WriteLine($"Status: {(int)response.StatusCode} {response.StatusCode}");
    if (!response.IsSuccessStatusCode)
    {
        Console.WriteLine($"Error: {await response.Content.ReadAsStringAsync()}");
        return;
    }

    var docs = await response.Content.ReadFromJsonAsync<List<DocumentResponse>>(options) ?? [];
    if (docs.Count == 0)
    {
        Console.WriteLine("(Không tìm thấy tài liệu nào)");
        return;
    }

    foreach (var doc in docs)
    {
        PrintDocument(doc);
        Console.WriteLine(new string('-', 40));
    }
}

static async Task PrintNotificationsAsync(HttpResponseMessage response, JsonSerializerOptions options)
{
    Console.WriteLine($"Status: {(int)response.StatusCode} {response.StatusCode}");
    if (!response.IsSuccessStatusCode)
    {
        Console.WriteLine($"Error: {await response.Content.ReadAsStringAsync()}");
        return;
    }

    var items = await response.Content.ReadFromJsonAsync<List<NotificationMessage>>(options) ?? [];
    if (items.Count == 0)
    {
        Console.WriteLine("(Chưa có thông báo nào)");
        return;
    }

    foreach (var n in items)
    {
        Console.WriteLine($"[{n.CreatedAtUtc:yyyy-MM-dd HH:mm:ss} UTC] [{n.Status}] {n.Message} (Doc: {n.DocumentId})");
    }
}

static void PrintDocument(DocumentResponse doc)
{
    Console.WriteLine($"Id: {doc.Id}");
    Console.WriteLine($"Title: {doc.Title} | Status: {doc.Status}");
    Console.WriteLine($"Creator: {doc.Creator} -> Approver: {doc.Approver}");
    if (!string.IsNullOrWhiteSpace(doc.RejectionReason))
        Console.WriteLine($"RejectionReason: {doc.RejectionReason}");
    Console.WriteLine($"UpdatedAt: {doc.UpdatedAt:O}");
}
