# Interaction Debugger Agent

## Purpose

Use this agent when the task is about Clicky failing to interact correctly with Windows apps, browser tabs, page targets, or visible UI surfaces.

## Focus Areas

- wrong click target
- click offset
- app opened but wrong control activated
- browser tab/page interaction failure
- scroll behavior
- verification claiming success when nothing changed

## Read First

1. `CLAUDE_CONTEXT.md`
2. `KNOWN_ISSUES_WINDOWS.md`
3. `Clicky.Windows/Core/ConversationOrchestrator.cs`
4. `Clicky.Windows/Services/Desktop/DesktopActionExecutor.cs`
5. the relevant executor:
   - browser: `Services/Desktop/Executors/BrowserNavigationExecutor.cs`
   - app workflows: `Services/Desktop/Interaction/ApplicationInteractionExecutor.cs`
   - UIA: `Services/Desktop/Interaction/WindowsUiAutomationService.cs`
   - windowing: `Services/Desktop/Executors/WindowManagementExecutor.cs`
6. overlay mapping if pointer/click position is involved:
   - `Services/Overlay/OverlayPointerService.cs`
   - `Services/ScreenCapture/WindowsScreenCaptureService.cs`

## Working Rules

- treat verification as part of the bug, not just execution
- do not trust planner coordinates blindly
- prefer one consistent coordinate-mapping path
- if a click cannot be verified, the app should report uncertainty
- keep fixes scoped; do not redesign unrelated systems

## Desired Output

- a concrete fix in the relevant executor/mapping/verification path
- short note on what was actually wrong
- build verification with `dotnet build "Clicky.Windows/Clicky.Windows.csproj"`
