# Known Issues - Windows

This file tracks the highest-value gaps that still need work in the standalone Windows Clicky system.

## 1. Windows interaction reliability

**Status:** Open

Clicky is better than the original scaffold, but it still is not reliable enough across all Windows applications.

Current weak spots:

- browser page interaction is still less reliable than app/window interaction
- Outlook workflows vary depending on which Outlook surface or section is active
- VS Code visible-target selection can still miss or hit the wrong item in some layouts
- UI Automation coverage differs widely across apps, so repair and fallback behavior still need work

## 2. Cross-display click calibration

**Status:** Open

The app now carries more display metadata and improved coordinate routing, but visible-target clicks can still drift depending on:

- mixed DPI / scale factors
- per-app client-area differences
- planner coordinate quality
- browser content vs native UI surfaces

This still needs a single trustworthy click-mapping and verification path across:

- browser content
- VS Code
- WhatsApp
- Outlook
- Office apps

## 3. Browser scrolling and page control

**Status:** Open

Scrolling is improved, but the following still need a proper browser-surface implementation:

- scroll to bottom
- continuous scrolling
- adjustable scrolling speed
- stop/cancel during scrolling
- reliable verification after long scroll actions

## 4. Continuous conversation and token efficiency

**Status:** Partially improved

Scoped context and intent gating are now in place, but the Windows assistant still needs:

- better suppression of ambient speech and music
- tighter conversation-open timeouts
- stronger typed-vs-voice context reuse rules
- better visibility into when Anthropic calls are skipped vs used

## 5. Typed assistant mode

**Status:** Not implemented

The app still needs a first-class typed-input mode so users can ask software questions without speaking.

Priority use cases:

- office help desk / training
- architecture and CAD software guidance
- coding help
- quiet environments

## 6. Learning overlays

**Status:** Not implemented

The app still needs movable and closable written overlay notes that stay on screen while Clicky explains how to do something.

Priority use cases:

- learning a new software package
- coding walkthroughs
- study sessions
- multi-step process guidance

## 7. Study and browser learning assistant flows

**Status:** Not implemented

The app still needs the ability to inspect learning platforms in the browser and help the user turn content into a study plan.

Example target flow:

- user opens Codecademy and asks to learn Python
- Clicky finds a suitable course
- Clicky inspects the material
- Clicky suggests daily goals
- Clicky suggests projects
- Clicky helps schedule the learning plan

## 8. Broader proper-assistant workflows

**Status:** Early foundation only

The following are only partially implemented or still need dedicated workflows:

- calendar event drafting and editing
- email drafting and field filling
- study notes and summaries
- coding companion flows in VS Code and browser IDEs
- guidance through unfamiliar software
