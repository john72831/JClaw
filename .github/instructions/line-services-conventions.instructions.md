---
description: "Use when editing service-layer code under LineAIAssistant/Services, especially LINE webhook handling, messaging, access token flows, Copilot orchestration, reminders, or resilience behavior. Covers chat scope, reply token safety, ChatMembers usage, and LINE API retry rules."
name: "line-services-conventions"
applyTo: "LineAIAssistant/Services/**/*.cs"
---
# Service Layer Conventions

- Keep ingress concerns in Controllers, orchestration in Services, and SQLite schema or query logic in Repositories. Do not move persistence logic into services.
- Treat ChatType plus ChatId as the source of truth for sessions, tasks, reminders, and shared-chat behavior. New service code must work for user, group, and room chats.
- When a shared chat depends on a LINE user, prefer synced ChatMembers data and LineConversationContext over guessing identities from direct-chat assumptions.
- Preserve reply token safety. Reply messages are single-use, so do not add generic transient retries beyond the existing 401 token refresh path.
- Route new LINE outbound or profile/token HTTP calls through LineApiResiliencePolicy. Push retries must reuse the same X-Line-Retry-Key for the same logical operation.
- Keep loading animation behavior limited to direct user chats unless the LINE API capability changes and the operations documentation is updated accordingly.
- Follow the existing async style: public async methods take CancellationToken, propagate it through HTTP and repository calls, and avoid sync-over-async helpers.
- When runtime behavior changes, update health reporting, configuration options, and SYSTEM_OPERATIONS.md in the same change if they are affected.
- Prefer focused extensions to existing services and models over adding new abstraction layers.
