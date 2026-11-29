using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Configuration;
using Shared.Contracts;

var config = new ConfigurationBuilder()
    .SetBasePath(AppContext.BaseDirectory)
    .AddJsonFile("appsettings.json", optional: true)
    .AddEnvironmentVariables()
    .Build();

var baseUrl = config["DocumentApi:BaseUrl"] ?? "http://localhost:5118";

var jsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web);
jsonOptions.Converters.Add(new JsonStringEnumConverter());

using var http = new HttpClient { BaseAddress = new Uri(baseUrl) };

Console.OutputEncoding = System.Text.Encoding.UTF8;
Console.InputEncoding = System.Text.Encoding.UTF8;
Console.WriteLine($"=== Approval Client (.NET 10) -> {baseUrl} ===");

while (true)
{
    Console.WriteLine();
    Console.WriteLine("1. Tạo tài liệu mới (Draft)");
    Console.WriteLine("2. Xem danh sách tài liệu");
    Console.WriteLine("3. Xem chi tiết tài liệu theo Id");
    Console.WriteLine("4. Gửi duyệt tài liệu (Submit)");
    Console.WriteLine("5. Phê duyệt tài liệu (Approve)");
    Console.WriteLine("6. Từ chối tài liệu (Reject)");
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
                Console.Write("Người tạo (Creator): ");
                var creator = Console.ReadLine() ?? "";
                Console.Write("Người phê duyệt (Approver): ");
                var approver = Console.ReadLine() ?? "";

                var createRes = await http.PostAsJsonAsync(
                    "/documents",
                    new CreateDocumentRequest(title, content, creator, approver),
                    jsonOptions);
                await PrintResponseAsync(createRes, jsonOptions);
                break;

            case "2":
                var listRes = await http.GetAsync("/documents");
                await PrintListAsync(listRes, jsonOptions);
                break;

            case "3":
                Console.Write("Nhập Document Id: ");
                var detailId = Console.ReadLine()?.Trim();
                var detailRes = await http.GetAsync($"/documents/{detailId}");
                await PrintResponseAsync(detailRes, jsonOptions);
                break;

            case "4":
                Console.Write("Nhập Document Id cần gửi duyệt: ");
                var submitId = Console.ReadLine()?.Trim();
                var submitRes = await http.PostAsync($"/documents/{submitId}/submit", null);
                await PrintResponseAsync(submitRes, jsonOptions);
                break;

            case "5":
                Console.Write("Nhập Document Id cần phê duyệt: ");
                var approveId = Console.ReadLine()?.Trim();
                var approveRes = await http.PostAsync($"/documents/{approveId}/approve", null);
                await PrintResponseAsync(approveRes, jsonOptions);
                break;

            case "6":
                Console.Write("Nhập Document Id cần từ chối: ");
                var rejectId = Console.ReadLine()?.Trim();
                Console.Write("Lý do từ chối (có thể bỏ trống): ");
                var reason = Console.ReadLine();
                var rejectRes = await http.PostAsJsonAsync(
                    $"/documents/{rejectId}/reject",
                    new RejectDocumentRequest(reason),
                    jsonOptions);
                await PrintResponseAsync(rejectRes, jsonOptions);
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
        Console.WriteLine("(Chưa có tài liệu nào)");
        return;
    }

    foreach (var doc in docs)
    {
        PrintDocument(doc);
        Console.WriteLine(new string('-', 40));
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
