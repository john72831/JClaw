# LineAIAssistant

LineAIAssistant 是一個以 ASP.NET Core Web API、GitHub Copilot SDK、LINE Messaging API 與 SQLite 建成的 AI 私人助理。它可以接收一對一、群組與多人聊天室的 LINE 訊息，透過 Copilot 進行對話與工具呼叫，並把任務、提醒與聊天成員狀態以聊天空間為範圍持久化。

## 特色

- 支援一對一、群組與多人聊天室的 LINE webhook。
- 以 ChatType + ChatId 作為聊天範圍，不會把共享聊天室簡化成單一使用者情境。
- 內建 Copilot session 持久化與續接。
- 支援任務新增、列出、更新、完成、刪除與指派。
- 支援共享聊天室成員同步與基本角色管理。
- 具備 LINE API retry 與 circuit breaker 機制。
- 支援即將到期與逾期提醒。
- SQLite schema 會自動建立與升級。
- 提供健康檢查端點與 xUnit 測試。

## 專案結構

- [LineAIAssistant/Program.cs](LineAIAssistant/Program.cs)
- [LineAIAssistant/Controllers/WebhookController.cs](LineAIAssistant/Controllers/WebhookController.cs)
- [LineAIAssistant/Controllers/HealthController.cs](LineAIAssistant/Controllers/HealthController.cs)
- [LineAIAssistant/Services/CopilotAssistantService.cs](LineAIAssistant/Services/CopilotAssistantService.cs)
- [LineAIAssistant/Services/LineWebhookProcessor.cs](LineAIAssistant/Services/LineWebhookProcessor.cs)
- [LineAIAssistant/Services/TaskReminderService.cs](LineAIAssistant/Services/TaskReminderService.cs)
- [LineAIAssistant/Repositories/TaskRepository.cs](LineAIAssistant/Repositories/TaskRepository.cs)
- [LineAIAssistant/SYSTEM_OPERATIONS.md](LineAIAssistant/SYSTEM_OPERATIONS.md)

## 前置需求

- .NET 10 SDK
- GitHub Copilot CLI，或可連線的 Copilot CLI server
- LINE Official Account 與 Messaging API channel
- 可對外存取的 Webhook URL，開發時通常會搭配 ngrok

如果你要確認 Copilot CLI 狀態，可先執行：

```bash
copilot --version
copilot auth status
```

## 設定

主要設定區段如下：

- `LineMessaging`
- `CopilotAssistant`
- `TaskStorage`
- `TaskReminders`
- `LineApiResilience`

開發環境可直接修改 [LineAIAssistant/appsettings.Development.json](LineAIAssistant/appsettings.Development.json)，或改用環境變數。

### 範例設定

```json
{
  "LineMessaging": {
    "ChannelId": "your-channel-id",
    "ChannelSecret": "your-channel-secret",
    "ChannelAccessToken": "your-channel-access-token",
    "AutoRefreshAccessToken": false,
    "AccessTokenRefreshSkewSeconds": 300
  },
  "CopilotAssistant": {
    "CliPath": "",
    "CliUrl": "",
    "LogLevel": "info",
    "Model": "gpt-5",
    "RequestTimeoutSeconds": 45,
    "WorkingDirectory": "",
    "UseStreaming": false
  },
  "TaskStorage": {
    "ConnectionString": "Data Source=data/tasks.db"
  },
  "TaskReminders": {
    "Enabled": true,
    "PollingIntervalSeconds": 60,
    "ReminderLeadMinutes": 30
  },
  "LineApiResilience": {
    "Enabled": true,
    "MaxRetryAttempts": 2,
    "BaseDelayMilliseconds": 200,
    "MaxDelayMilliseconds": 2000,
    "ConsecutiveFailureThreshold": 5,
    "CircuitBreakSeconds": 30
  }
}
```

### 環境變數範例

```bash
export LineMessaging__ChannelId='your-channel-id'
export LineMessaging__ChannelSecret='your-channel-secret'
export LineMessaging__ChannelAccessToken='your-channel-access-token'
export LineMessaging__AutoRefreshAccessToken='true'
export CopilotAssistant__Model='gpt-5'
export CopilotAssistant__CliUrl='localhost:4321'
export TaskStorage__ConnectionString='Data Source=data/tasks.db'
export TaskReminders__Enabled='true'
export LineApiResilience__MaxRetryAttempts='2'
```

### 重要設定規則

- `AutoRefreshAccessToken=true` 時，`ChannelId` 與 `ChannelSecret` 必填，`ChannelAccessToken` 可以留空。
- `AutoRefreshAccessToken=false` 時，`ChannelAccessToken` 必填。
- `TaskStorage:ConnectionString` 使用相對路徑時，會以應用程式執行目錄為基準。
- `CopilotAssistant:CliUrl` 若填入外部 server 位址，系統會直接連線，不會自行啟動本機 CLI。

## 執行

在專案目錄啟動 API：

```bash
cd 'LineAIAssistant'
dotnet run
```

預設開發網址通常是 `http://localhost:5181`。

健康檢查：

```bash
curl http://localhost:5181/health
```

## Webhook

LINE Webhook 路由是 `POST /api/webhook`。

開發時通常會搭配 ngrok：

```bash
ngrok http 5181
```

把 ngrok 產生的 HTTPS URL 設到 LINE Developers Console，例如：

```text
https://example.ngrok-free.app/api/webhook
```

在 LINE Developers Console 中，通常需要確認：

- 已啟用 `Use webhook`
- Webhook URL 正確
- `Webhook redelivery` 已啟用

## 健康檢查

`GET /health` 會回傳：

- `Status`
- `Timestamp`
- `DatabaseHealthy`
- `AssistantReady`
- `AssistantConnectionState`
- `LineApiCircuits`

當資料庫、Copilot 連線狀態或 LINE circuit breaker 出現異常時，狀態可能會顯示為 `degraded`。

## 測試

執行全部測試：

```bash
dotnet test LineAIAssistant.slnx
```

## LINE 與對話行為

- 一對一聊天會使用使用者自己的聊天範圍。
- 群組與多人聊天室會共用同一份任務與成員資料。
- LINE push message 可送到 `userId`、`groupId` 或 `roomId`。
- loading animation 只會在一對一聊天使用，因為 LINE API 只支援對 `userId` 顯示。
- reply token 是單次使用，所以系統對 reply message 採取保守策略。

## 進一步閱讀

更完整的設定、部署、除錯與營運說明請見 [LineAIAssistant/SYSTEM_OPERATIONS.md](LineAIAssistant/SYSTEM_OPERATIONS.md)。
