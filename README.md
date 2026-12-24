# Hệ thống Phê duyệt Tài liệu Phân tán (Document Approval System)

**Đề tài 12 — Học phần Phát triển ứng dụng phân tán (.NET 10)**

## 1. Kiến trúc hệ thống

```text
Approval.Client (Console + SignalR Client)
   ├── HTTP REST ──────────► Document.Api (.NET 10 Minimal API)
   │                             ├── PostgreSQL (document_approval_db: Documents, DocumentHistories, OutboxMessages)
   │                             └── OutboxPublisherService ──► RabbitMQ (exchange: document.events)
   │                                                                │
   └── SignalR (/hubs/notifications) ◄── Notification.Service ◄─────┘
                                              ├── Queue: notification.document.events (+ DLQ)
                                              └── PostgreSQL (notification_db: Notifications, ProcessedEvents)
```

### Công nghệ & Cơ chế đã cài đặt
- **Ngôn ngữ & Nền tảng:** C#, .NET 10, ASP.NET Core Minimal API.
- **Cơ sở dữ liệu:** PostgreSQL 16 (`document_approval_db` cho `Document.Api`, `notification_db` cho `Notification.Service`).
- **Message Broker:** RabbitMQ 3 (Topic Exchange `document.events`, Dead-Letter Exchange `document.events.dlx`, DLQ `notification.document.events.dlq`).
- **Real-time Notification:** ASP.NET Core SignalR (`/hubs/notifications`).
- **Độ tin cậy & Phục hồi:**
  - **Transactional Outbox Pattern:** Lưu sự kiện vào bảng `OutboxMessages` cùng transaction DB; nếu RabbitMQ tạm dừng, sự kiện vẫn an toàn và tự động được gửi lại khi RabbitMQ hoạt động trở lại.
  - **Idempotent Consumer:** Lưu `EventId` vào `ProcessedEvents` để tránh xử lý trùng lặp thông báo.
  - **Retry & Dead-Letter Queue (DLQ):** Consumer tự kết nối lại khi RabbitMQ ngắt quãng, retry tối đa 3 lần khi lỗi xử lý, và đẩy message lỗi sang DLQ.
  - **Correlation ID (`X-Correlation-Id`):** Gắn xuyên suốt từ HTTP request -> `DocumentHistories` -> RabbitMQ message -> `Notification.Service`.
  - **Health Check:** Endpoint `/health` trên cả `Document.Api` và `Notification.Service`.

---

## 2. Cấu trúc thư mục

```text
DocumentApprovalSystem/
├── docker-compose.yml
├── DocumentApprovalSystem.slnx
├── README.md
└── src/
    ├── Shared.Contracts/        # DTOs, Enums, RabbitMQ Topology & Integration Events
    ├── Document.Api/            # Minimal API quản lý tài liệu, lịch sử, Outbox Publisher
    ├── Notification.Service/    # RabbitMQ Consumer, SignalR Hub, lưu thông báo
    └── Approval.Client/         # Console Client tương tác API & nhận SignalR real-time
```

---

## 3. Hướng dẫn cài đặt, build và chạy hệ thống

### Cách 1: Chạy toàn bộ backend bằng Docker Compose (Khuyến nghị)

1. Khởi động PostgreSQL, RabbitMQ, `Document.Api` và `Notification.Service`:
   ```bash
   docker-compose up -d --build
   ```
2. Kiểm tra trạng thái các container & health check:
   ```bash
   docker-compose ps
   curl http://localhost:5118/health
   curl http://localhost:5119/health
   ```
   - Swagger `Document.Api`: http://localhost:5118/swagger
   - Swagger `Notification.Service`: http://localhost:5119/swagger
   - RabbitMQ Management UI: http://localhost:15672 (`guest` / `guest`)

3. Chạy Console Client trên máy (có thể mở 2 cửa sổ terminal cho `Creator` và `Approver` để thấy thông báo real-time):
   ```bash
   dotnet run --project src/Approval.Client
   ```

### Cách 2: Chạy trực tiếp bằng .NET CLI (khi chỉ bật Postgres & RabbitMQ bằng Docker)

```bash
docker-compose up -d postgres rabbitmq
dotnet run --project src/Document.Api --urls http://localhost:5118
dotnet run --project src/Notification.Service --urls http://localhost:5119
dotnet run --project src/Approval.Client
```

---

## 4. API chính

### `Document.Api` (`http://localhost:5118`)
- `POST /documents` — Tạo tài liệu mới (`Draft`) và ghi lịch sử `Created`
- `GET /documents?status=&approver=&creator=` — Tra cứu tài liệu theo trạng thái / người xử lý / người tạo
- `GET /documents/{id}` — Xem chi tiết tài liệu kèm danh sách `histories`
- `POST /documents/{id}/submit` — Gửi duyệt (`Draft -> Submitted`) + phát sự kiện `document.submitted`
- `POST /documents/{id}/approve` — Phê duyệt (`Submitted -> Approved`) + phát sự kiện `document.approved`
- `POST /documents/{id}/reject` — Từ chối (`Submitted -> Rejected`) + phát sự kiện `document.rejected`
- `GET /health` — Kiểm tra trạng thái PostgreSQL và RabbitMQ

### `Notification.Service` (`http://localhost:5119`)
- `GET /notifications?recipient=` — Tra cứu lịch sử thông báo theo người nhận
- `GET /health` — Kiểm tra trạng thái PostgreSQL và RabbitMQ Consumer
- SignalR Hub: `/hubs/notifications` (method `Subscribe(username)`, event `ReceiveNotification`)
