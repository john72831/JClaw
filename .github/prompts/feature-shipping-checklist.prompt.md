---
description: "Use when reviewing whether a feature is ready to ship with code, tests, health checks, and docs updated together"
name: "feature-shipping-checklist"
argument-hint: "Describe the feature, files, or change set to review"
agent: "agent"
---

Review the current workspace for release readiness of this feature scope:

${input:featureScope:Describe the feature, files, or recent changes to verify.}

Follow the project rules in [workspace instructions](../copilot-instructions.md).
Use [operations documentation](../../LineAIAssistant/SYSTEM_OPERATIONS.md) as the source of truth for runtime behavior and operational expectations.

Your task is a single focused shipping-readiness audit. Do not implement changes unless the user explicitly asks for fixes after the review.

Check these areas:

1. Code completeness
   Ensure the feature is implemented end-to-end across the relevant controllers, services, repositories, models, options, and background jobs.

2. Behavioral consistency
   Check for regressions against the existing chat-scoped design, LINE API behavior, resilience rules, and shared-chat conventions.

3. Test coverage
   Verify whether the feature has appropriate unit or integration-style coverage following this repo's test patterns.

4. Operational readiness
   Verify whether health output, configuration, runtime assumptions, migrations, and failure behavior are still accurate.

5. Documentation completeness
   Verify whether [SYSTEM_OPERATIONS.md](../../LineAIAssistant/SYSTEM_OPERATIONS.md), [README.md](../../README.md) or other existing docs need updates, and prefer linking existing docs instead of duplicating them.

Output format:

## Findings

List concrete issues, missing updates, risks, or regressions in severity order. If there are none, say that explicitly.

## Gaps To Close

List any missing tests, docs, config, health, or migration work needed before shipping.

## Ship Status

State one of: Ready, Ready with minor follow-up, or Not ready.
Give a short justification.

## Suggested Next Step

Recommend the single most useful next action.

Review mindset:

- Be strict about missing tests and missing documentation when behavior changed.
- Treat shared chat behavior, reply token handling, and LINE retry semantics as high-risk areas.
- Prefer file references and concrete evidence over general statements.
