# Project Guidelines

## Architecture

- This workspace contains one ASP.NET Core API in LineAIAssistant and one xUnit test project in LineAIAssistant.Tests.
- Keep HTTP and webhook ingress in Controllers, LINE and Copilot orchestration in Services, and SQLite persistence in Repositories.
- Preserve chat-scoped behavior keyed by ChatType plus ChatId. Features must work for user, group, and room conversations without collapsing back to user-only assumptions.
- TaskRepository is the source of truth for SQLite schema creation and additive migrations. Prefer extending its existing raw SQL patterns over introducing a second persistence style.

## Code Style

- Follow the existing C# style: sealed concrete classes, nullable reference types, async all the way, and cancellation tokens on public async methods.
- Use IOptions plus DataAnnotations plus ValidateOnStart for new configuration sections.
- Prefer small, focused changes that extend existing services and models instead of adding new layers.
- Do not edit generated output under LineAIAssistant/bin or LineAIAssistant/obj.

## Build And Test

- Build the API with: cd LineAIAssistant && dotnet build
- Run all tests with: dotnet test LineAIAssistant.slnx
- Run the API locally with: cd LineAIAssistant && dotnet run
- Default development URL is http://localhost:5181. Use /health for a quick post-change check.

## Conventions

- Keep LINE outbound HTTP behavior aligned with LineApiResiliencePolicy. Push requests use X-Line-Retry-Key and share retry plus circuit breaker behavior.
- Be careful with reply messages. Reply tokens are single-use, so do not add generic transient retries beyond the existing 401 token refresh path.
- Shared-chat member state lives in ChatMembers and task assignment fields. If a feature depends on a LINE user inside a shared chat, prefer synced member records over guessing identities.
- Configuration mistakes around ChannelId, ChannelSecret, and ChannelAccessToken are a common source of failures. Preserve the existing startup validation and warning behavior in Program.cs and options classes.
- Tests in this repo use direct xUnit Facts, Options.Create for config, and custom HttpMessageHandler test doubles instead of heavier mocking frameworks.

## Docs

- Link to [LineAIAssistant/SYSTEM_OPERATIONS.md](../LineAIAssistant/SYSTEM_OPERATIONS.md) for setup, webhook configuration, runtime behavior, troubleshooting, and deployment details instead of duplicating that content here.
