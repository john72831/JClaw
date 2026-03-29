# Line AI Assistant 系統操作手冊

本手冊說明如何設定、啟動、測試、部署與維護以 C#、GitHub Copilot SDK、LINE Messaging API 與 SQLite 建成的 AI 私人助理系統。

## 1. 系統概要

系統組成如下：

- ASP.NET Core Web API：接收一對一、群組與多人聊天室的 LINE webhook，提供健康檢查。
- GitHub Copilot SDK：處理自然語言、多輪對話、工具呼叫，以及透過 MCP 連接外部資料源。
- SQLite：保存以聊天空間為範圍的任務資料、提醒狀態與已處理 webhook event id。
- LINE Messaging API：回覆使用者、推送 AI 回應；一對一聊天可顯示 loading animation。
- BackgroundService：背景掃描到期任務並推送提醒。

主要檔案：

- [Program.cs](Program.cs)
- [Controllers/WebhookController.cs](Controllers/WebhookController.cs)
- [Controllers/HealthController.cs](Controllers/HealthController.cs)
- [Services/CopilotAssistantService.cs](Services/CopilotAssistantService.cs)
- [Services/LineWebhookProcessor.cs](Services/LineWebhookProcessor.cs)
- [Services/TaskReminderService.cs](Services/TaskReminderService.cs)
- [Repositories/TaskRepository.cs](Repositories/TaskRepository.cs)

## 2. 已完成功能

目前專案已完成以下能力：

- 一對一、群組、多人聊天室 LINE 訊息接收與簽名驗證
- Follow 與 Join 事件歡迎訊息
- Copilot session 依聊天空間持久化與自動續接
- 可透過 MCP servers 讓 Copilot 主動呼叫外部搜尋或資料工具
- 群組與多人聊天室共享待辦清單
- 共享聊天成員自動同步與顯示名稱快取
- 多使用者任務指派
- 群組與多人聊天室基本角色管理（owner、admin、member）
- LINE Messaging API、member profile API、channel access token API 的自動 retry 與 circuit breaker
- 任務新增、列出、更新、完成、刪除
- 解析相對日期前可由 AI 呼叫目前時間工具
- webhook event id 持久化去重
- 長訊息自動分段，超過 LINE 限制時最多拆成 5 段
- 任務即將到期提醒與逾期提醒
- SQLite 自動建表與 schema 升級
- 健康檢查端點
- xUnit 自動化測試
- Docker 建置檔

## 3. 前置需求

啟動前請先確認：

1. 已安裝 .NET 10 SDK。
2. 已安裝並登入 GitHub Copilot CLI，或已準備外部 CLI server。
3. 已建立 LINE Official Account 與 Messaging API channel。
4. 已取得以下資訊：
   - LINE Channel Secret
   - LINE Channel Access Token

建議先確認 Copilot CLI 狀態：

```bash
copilot --version
copilot auth status
```

## 4. 組態設定

本專案使用以下組態區段：

- `LineMessaging`
- `CopilotAssistant`
- `TaskStorage`
- `TaskReminders`
- `LineApiResilience`

開發環境請編輯 [appsettings.Development.json](appsettings.Development.json)：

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
    "UseStreaming": false,
    "McpServers": {
      "web-search": {
        "Type": "local",
        "Command": "dotnet",
        "Args": ["run", "--project", "WebSearchMcpServer/WebSearchMcpServer.csproj"],
        "Cwd": "/Users/john72831/Documents/Copilot SDK",
        "Tools": ["search_web", "fetch_url"]
      }
    }
  },
  "TaskStorage": {
    "ConnectionString": "Data Source=data/tasks.dev.db"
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

說明：

- `ChannelId`：當 `AutoRefreshAccessToken=true` 時必填，用來向 LINE 自動換發新的 Messaging API token。
- `CliUrl`：若填入，例如 `localhost:4321`，系統會連到外部 Copilot CLI server，不自行啟動本機 CLI。
- `CliPath`：若使用自訂 Copilot CLI 路徑，可填入完整路徑。
- `McpServers`：將 Copilot 連到一個或多個 MCP server。這個專案已內建 `WebSearchMcpServer`，開發環境會透過 `dotnet run --project WebSearchMcpServer/WebSearchMcpServer.csproj` 自動啟動，提供 `search_web` 與 `fetch_url` 兩個工具。
- `TaskReminders:ReminderLeadMinutes`：距離到期多久前要主動提醒。
- `AutoRefreshAccessToken`：啟用後，系統會用 `ChannelId + ChannelSecret` 自動向 LINE 換發 30 天有效的 token，並在接近到期時自動更新。
- `AccessTokenRefreshSkewSeconds`：距離 token 到期多久前就提早換發。
- `LineApiResilience:MaxRetryAttempts`：LINE 外呼發生暫時性錯誤時，最多重試幾次，不含第一次請求。
- `LineApiResilience:BaseDelayMilliseconds`：重試退避的起始延遲。
- `LineApiResilience:MaxDelayMilliseconds`：重試退避的最大延遲上限。
- `LineApiResilience:ConsecutiveFailureThreshold`：連續暫時性失敗幾次後打開 circuit breaker。
- `LineApiResilience:CircuitBreakSeconds`：circuit breaker 開路後維持多久才允許再次嘗試。

也可改用環境變數：

```bash
export LineMessaging__ChannelId='your-channel-id'
export LineMessaging__ChannelSecret='your-channel-secret'
export LineMessaging__ChannelAccessToken='your-channel-access-token'
export LineMessaging__AutoRefreshAccessToken='true'
export CopilotAssistant__Model='gpt-5'
export CopilotAssistant__CliUrl='localhost:4321'
export CopilotAssistant__McpServers__web-search__Type='local'
export CopilotAssistant__McpServers__web-search__Command='dotnet'
export CopilotAssistant__McpServers__web-search__Args__0='run'
export CopilotAssistant__McpServers__web-search__Args__1='--project'
export CopilotAssistant__McpServers__web-search__Args__2='WebSearchMcpServer/WebSearchMcpServer.csproj'
export CopilotAssistant__McpServers__web-search__Cwd='/Users/john72831/Documents/Copilot SDK'
export CopilotAssistant__McpServers__web-search__Tools__0='search_web'
export CopilotAssistant__McpServers__web-search__Tools__1='fetch_url'
export TaskStorage__ConnectionString='Data Source=data/tasks.db'
export TaskReminders__Enabled='true'
export LineApiResilience__MaxRetryAttempts='2'
export LineApiResilience__CircuitBreakSeconds='30'
```

注意：

- 若 `AutoRefreshAccessToken=true`，則 `ChannelId` 與 `ChannelSecret` 必填，`ChannelAccessToken` 可留空。
- 若 `AutoRefreshAccessToken=false`，則 `ChannelAccessToken` 必填。
- `TaskStorage:ConnectionString` 若使用相對路徑，會以應用程式執行目錄為基準。

## 5. 本機啟動

在專案目錄執行：

```bash
cd '/Users/john72831/Documents/Copilot SDK/LineAIAssistant'
dotnet run
```

啟動後可先檢查健康狀態：

```bash
curl http://localhost:5181/health
```

健康檢查回應會包含：

- `Status`
- `DatabaseHealthy`
- `AssistantReady`
- `AssistantConnectionState`
- `LineApiCircuits`

## 6. LINE Webhook 設定

LINE Webhook URL 需要對外可達。開發時建議搭配 ngrok：

```bash
ngrok http 5181
```

將 ngrok 產生的 HTTPS URL 設為 LINE Developers Console 的 Webhook URL，例如：

```text
https://example.ngrok-free.app/api/webhook
```

在 LINE Developers Console：

1. 開啟 Messaging API channel。
2. 啟用 `Use webhook`。
3. 填入 Webhook URL。
4. 啟用 `Webhook redelivery`。
5. 使用 `Verify` 驗證 webhook 是否可達。

若要在群組或多人聊天室中使用助理：

1. 將 LINE Official Account 加入目標群組或多人聊天室。
2. 確認該聊天空間內有實際傳送文字訊息給助理。
3. 若是新加入群組或聊天室，系統會在 `join` event 回覆共享待辦的使用方式。

## 7. 訊息處理流程

### 一般文字訊息

1. LINE 對 `/api/webhook` 發送 POST。
2. 系統以 `X-Line-Signature` 驗證請求來源。
3. 以 `webhookEventId` 寫入 SQLite 去重，避免 redelivery 重複執行。
4. 若 webhook 內帶有 `source.userId`，系統會同步該成員的 LINE 顯示名稱並寫入本地成員名錄。
5. 若訊息來自一對一聊天，顯示 loading animation；群組與多人聊天室不顯示，因 LINE API 僅支援對 `userId` 顯示 loading。
6. Copilot session 依聊天空間建立或續接。一對一聊天使用 `userId`，群組聊天使用 `groupId`，多人聊天室使用 `roomId`。
7. AI 視需要呼叫任務、成員或 MCP 工具；若目前是群組或多人聊天室，工具操作的是該聊天空間的共享待辦清單與成員資料。
8. 透過 LINE push message 傳回結果，目標可為 `userId`、`groupId` 或 `roomId`。

### LINE API retry 與 circuit breaker 行為

系統目前對 LINE 外呼採用較保守但可觀測的 resilience 策略：

- `push message`：遇到 `429`、`408`、`5xx` 或暫時性網路錯誤時會自動 retry，並附上 `X-Line-Retry-Key` 避免重複送出
- `loading animation`、`member profile`、`channel access token`：遇到暫時性錯誤時會自動 retry
- `reply message`：因 reply token 具有單次使用限制，保守起見不做一般暫時性 retry，但若收到 `401` 且啟用 token auto refresh，仍會刷新 access token 後重送一次
- 若同一類 LINE API 連續發生暫時性失敗達到門檻，circuit breaker 會開路；開路期間系統會快速失敗，不再持續打 LINE API
- `health` 端點會把目前的 circuit 狀態放在 `LineApiCircuits`，若有任何 circuit 開路，整體狀態會顯示 `degraded`

### Follow 事件

當使用者首次加入好友，系統會用 reply message 傳送歡迎與範例指令。

### Join 事件

當助理被加入群組或多人聊天室，系統會用 reply message 說明這個聊天空間現在可以共用同一份待辦清單。

## 8. 任務工具

AI 可自動呼叫下列工具：

- `get_current_datetime`
- `add_task`
- `list_tasks`
- `list_chat_members`
- `update_task`
- `assign_task`
- `complete_task`
- `delete_task`
- `update_chat_member_role`

若要讓 Copilot 主動查網路資料，可以把網路搜尋能力做成 MCP server 再接進 `CopilotAssistant:McpServers`。Copilot 本身不會直接瀏覽網頁，必須透過你提供的 MCP 工具來查詢即時資訊、新聞或外部文件。

工具的作用範圍取決於當前聊天來源：

- 一對一聊天：操作該使用者自己的待辦
- 群組聊天：操作該群組共享待辦
- 多人聊天室：操作該聊天室共享待辦

共享聊天中的成員資料規則：

- 只有在該聊天空間至少發過一則訊息的成員，才會進入本地成員名錄
- AI 若要把任務指派給某人，會先用 `list_chat_members` 找出可用成員與對應 `userId`
- 若成員尚未出現在名錄內，系統會要求對方先在該聊天空間發言一次
- 每個共享聊天空間第一位被同步的成員預設為 `owner`
- `owner` 可將其他成員設為 `admin` 或 `member`

支援的對話示例：

- 幫我新增明天下午三點交報告
- 列出我這週還沒完成的待辦
- 列出這個群組還沒完成的待辦
- 把 7 號任務指派給 Alice
- 列出這個群組有哪些成員
- 把 Bob 設成 admin
- 把 3 號任務改到週五上午 9 點
- 幫我清掉 5 號任務的到期日
- 完成 2 號任務

## 9. 任務提醒機制

系統背景服務會定期掃描所有未完成且有到期日的任務。

提醒規則：

- 任務距離到期時間少於 `ReminderLeadMinutes` 且尚未提醒：發送即將到期提醒
- 任務已超過到期時間且尚未提醒：發送逾期提醒

目前設計為每種提醒各發一次：

- `UpcomingReminderSentAt`
- `OverdueReminderSentAt`

若任務被改期，提醒狀態會自動重置。

提醒會推送回原本建立任務的聊天空間，因此若任務建立於群組或多人聊天室，提醒也會發回同一個共享聊天空間。

## 10. 本機測試

建置：

```bash
cd '/Users/john72831/Documents/Copilot SDK/LineAIAssistant'
dotnet build
```

執行全部測試：

```bash
cd '/Users/john72831/Documents/Copilot SDK'
dotnet test
```

目前測試涵蓋：

- LINE 簽名驗證
- TaskRepository 的新增、查詢、更新、完成、刪除
- 群組與一對一聊天的任務 scope 隔離
- 成員自動同步、任務指派與角色更新
- LINE member profile API 的 group/room endpoint 呼叫與 401 refresh 重試
- push message transient retry 與 `X-Line-Retry-Key` 重用
- LINE API circuit breaker 開路
- 舊版只含 `UserId` 欄位的 SQLite schema 自動升級
- 提醒狀態重置邏輯
- webhook event id 去重

## 11. HTTP 測試檔使用方式

可使用 [LineAIAssistant.http](LineAIAssistant.http) 進行測試：

- `GET /health`
- `POST /api/webhook` 模擬 webhook

注意：

- 模擬 webhook 若要通過簽名驗證，必須使用正確的 `X-Line-Signature`。
- 若要模擬群組或多人聊天室行為，payload 內的 `source.type` 需分別設為 `group` 或 `room`，並帶入對應的 `groupId` 或 `roomId`。
- 若只是測 controller 連通性，可先用整合測試方式，不建議在正式環境停用簽名驗證。

## 12. 資料維護

SQLite 檔案預設位於：

- 開發環境：`data/tasks.dev.db`
- 一般環境：`data/tasks.db`

資料庫目前包含：

- `Tasks`
- `ChatMembers`
- `ProcessedWebhookEvents`

`Tasks` 現在會以聊天空間為範圍保存任務，核心欄位包含：

- `ChatType`：`user`、`group` 或 `room`
- `ChatId`：對應的 LINE `userId`、`groupId` 或 `roomId`
- `AssignedToUserId` / `AssignedToDisplayName`：任務目前指派對象
- `CreatedByUserId` / `CreatedByDisplayName`：任務建立者快照

`ChatMembers` 會保存共享聊天的已知成員資料，核心欄位包含：

- `UserId`
- `DisplayName`
- `Role`
- `JoinedAt`
- `LastSeenAt`

若資料庫仍是舊版 schema，只含 `UserId` 欄位，系統啟動時會自動補上 `ChatType` 與 `ChatId`，並把既有資料轉為 `user` scope。

建議維運方式：

1. 定期備份 `.db` 檔案。
2. 若需清空資料，先停止應用程式。
3. 刪除資料庫前先做備份。
4. 系統重新啟動時會自動建表與補欄位。

## 13. Docker 部署

專案已提供：

- [Dockerfile](Dockerfile)
- [.dockerignore](.dockerignore)

建置映像：

```bash
cd '/Users/john72831/Documents/Copilot SDK/LineAIAssistant'
docker build -t line-ai-assistant .
```

執行容器時，建議搭配外部 Copilot CLI server：

```bash
docker run --rm -p 8080:8080 \
  -e LineMessaging__ChannelSecret='your-channel-secret' \
  -e LineMessaging__ChannelAccessToken='your-channel-access-token' \
  -e CopilotAssistant__CliUrl='host.docker.internal:4321' \
  -e TaskStorage__ConnectionString='Data Source=data/tasks.db' \
  line-ai-assistant
```

若要在外部啟動 Copilot CLI server：

```bash
copilot --server --port 4321
```

## 14. 常見問題排除

### 應用程式啟動失敗

可能原因：

- `appsettings.Development.json` 尚未填入 LINE 金鑰
- 環境變數缺失
- Copilot CLI 未安裝或未登入
- `CliUrl` 指向的外部 server 不可達

### `/health` 顯示 degraded

請檢查：

1. `DatabaseHealthy` 是否為 `false`
2. `AssistantReady` 是否為 `false`
3. `AssistantConnectionState` 是否為 `Error` 或 `Disconnected`
4. `LineApiCircuits` 是否有任何項目為 `open`

### LINE `Verify` 失敗

請檢查：

1. ngrok URL 是否仍有效
2. 路徑是否為 `/api/webhook`
3. 應用程式是否正在執行
4. 防火牆或代理是否阻擋請求

### 使用者收到重複回覆

系統已把 `webhookEventId` 寫入 SQLite 去重。若仍出現重複回覆，請檢查是否有多個實例共用不同資料庫。

### 為什麼群組或多人聊天室沒有 loading animation

這是 LINE Messaging API 的限制。`/v2/bot/chat/loading/start` 只接受 `userId`，若傳 `groupId` 或 `roomId` 會回傳錯誤，因此目前只有一對一聊天會顯示 loading animation。

### 為什麼某段時間內 LINE 訊息會快速失敗，不會一直重試

這通常表示 LINE API 的 circuit breaker 已開路。當系統連續遇到 `429`、`408`、`5xx` 或暫時性網路失敗達到門檻後，會暫停對該類 API 的外呼一段時間，避免持續擴大失敗與拖慢整體處理。可先查看 `/health` 回傳中的 `LineApiCircuits`，等開路時間過後再重試。

### 為什麼不能直接把任務指派給某個還沒出現在系統裡的人

目前系統只會同步在該聊天空間實際發過訊息、且 webhook 內帶有 `source.userId` 的成員。若某位成員尚未被同步，請先讓對方在該群組或聊天室發送一則訊息，再重新執行指派。

### 為什麼我不能修改自己的角色

目前角色管理採保守設計：第一位同步到共享聊天的成員為 `owner`，而 `owner` 只能調整其他成員為 `admin` 或 `member`，暫不支援 owner 轉移與自行變更角色。

### Copilot 沒有回覆

請檢查：

1. `copilot auth status` 是否正常
2. 主機是否可執行 Copilot CLI
3. `CopilotAssistant:Model` 是否可用
4. `CopilotAssistant:CliUrl` 是否設定正確
5. 應用程式 log 是否出現 SDK 連線錯誤

## 15. 後續可選擴充

目前專案已完成兩個階段擴充：

- 群組聊天室與多人聊天室支援
- 多使用者任務指派與基本角色管理

接下來若還要繼續擴充，建議方向如下：

1. Redis 或外部 DB 支援
2. Web 管理介面
3. 更完整的角色權限，例如 owner 轉移與細部授權
4. 更細的健康監控與告警整合
