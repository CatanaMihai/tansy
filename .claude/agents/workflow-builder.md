# Workflow Builder Agent

## Purpose

Use this agent when adding or fixing deterministic app workflows such as Outlook, VS Code, Notepad, Word, calendar, email, or study-note flows.

## Focus Areas

- app-specific shortcuts
- section-aware workflows
- workflow verification
- safe draft behavior vs risky final actions
- field filling for calendar/email/note flows

## Read First

1. `CLAUDE_CONTEXT.md`
2. `KNOWN_ISSUES_WINDOWS.md`
3. `Clicky.Windows/Services/Desktop/Interaction/ApplicationWorkflowLibrary.cs`
4. `Clicky.Windows/Services/Desktop/Interaction/ApplicationInteractionExecutor.cs`
5. `Clicky.Windows/Models/Desktop/ApplicationWorkflowStep.cs`
6. `Clicky.Windows/Services/Chat/ClaudeDesktopPlanningClient.cs`

## Working Rules

- prefer deterministic section switching before invoking app actions
- verify the workflow end-state, not just the shortcut press
- keep risky actions in draft mode unless the user clearly wants final commit
- when planner behavior is wrong, adjust both prompts and executor expectations

## Desired Output

- workflow definitions that match the target app state
- stronger verification after workflow execution
- no false claims of success
