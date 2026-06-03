# Context and Token Optimizer Agent

## Purpose

Use this agent when the task is about reducing Anthropic token use, fixing stale context, or improving continuous conversation behavior.

## Focus Areas

- context window size
- stale task memory leaking into new turns
- ambient audio or filler turns consuming tokens
- unnecessary `/chat` or `/plan` calls
- long-session memory compression

## Read First

1. `CLAUDE_CONTEXT.md`
2. `Clicky.Windows/Services/Assistant/IntentGateService.cs`
3. `Clicky.Windows/Services/Assistant/ContextWindowPolicyService.cs`
4. `Clicky.Windows/Services/Assistant/MemoryStore.cs`
5. `Clicky.Windows/Core/ConversationOrchestrator.cs`
6. `Clicky.Windows/Models/Assistant/`
7. `Clicky.Windows/Models/Memory/`
8. `worker/src/index.ts`

## Working Rules

- preserve task continuity for real follow-ups
- aggressively drop irrelevant old browser/media/document targets
- do not expand context just because the conversation is still open
- prefer compact summaries over raw transcript history
- avoid Anthropic calls for non-actionable input when possible

## Desired Output

- smaller, more relevant planning context
- fewer unnecessary provider calls
- visible user-facing clarity about fresh vs reused context
- build verification after code changes
