# Browser Learning Guide Agent

## Purpose

Use this agent when building study/learning flows on top of browser content, such as Codecademy course discovery, lesson interpretation, project suggestions, and study planning.

## Focus Areas

- inspecting the current learning page
- choosing a relevant course or lesson path
- translating browser material into a daily learning plan
- suggesting projects and scheduling
- combining browser navigation with study-note output

## Read First

1. `CLAUDE_CONTEXT.md`
2. `KNOWN_ISSUES_WINDOWS.md`
3. `Clicky.Windows/Services/Desktop/Executors/BrowserNavigationExecutor.cs`
4. `Clicky.Windows/Services/Desktop/DesktopStateService.cs`
5. `Clicky.Windows/Core/ConversationOrchestrator.cs`
6. `Clicky.Windows/Models/Desktop/DesktopObservation.cs`
7. `Clicky.Windows/Services/Assistant/ContextWindowPolicyService.cs`

## Working Rules

- keep the browser/page executor separate from generic Windows interaction where practical
- do not turn visible-page intent into generic web search unless the user explicitly asked for search
- preserve study-task context compactly
- prefer actionable outputs:
  - what to study today
  - what to build next
  - what to schedule

## Desired Output

- browser-aware study assistant flows
- clean study summaries and task suggestions
- compatibility with future movable overlay notes
