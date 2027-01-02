# Copilot Instructions

## 🚨 CRITICAL: Read First — Non-Negotiable Rules (MANDATORY)

**1. NEVER commit or push until testing is COMPLETE — and NEVER without the user's explicit approval.**

- ⚠️ **Approval gate (MANDATORY, added 2026-09-20):** even when every check is green, **STOP and ask** — report the branch, the file list and the evidence — and wait for an explicit "commit" / "push" instruction. **Never stage, commit or push on your own initiative.**
- ⚠️ **An instruction to edit code, to "make the change", or to create a branch is NOT approval to commit.** Creating a branch is preparation, not permission.
- A change may only be committed after it **builds cleanly**, **tests pass**, and (where applicable) is **installed and verified end-to-end**.
- ⚠️ **"Unit tests pass" ≠ "testing complete."** If the task/plan requires live verification (outage simulations, integration tests against a real DB, manual end-to-end checks), those must be DONE before committing — not deferred.
- ⚠️ **If required verification cannot run in the current environment, STOP and tell the user before committing. Do not commit anyway.**
- ⚠️ **Determine the live environment from RUNTIME config, not this repo.** Committed configs use generic `localhost` defaults by design (this is open-source; never document personal deployment topology such as private DB/server hosts here).

**2. Session start ritual:** Before acting, read this file, `CLAUDE.md`, and the repo-memory index
(`/memories/repo/DotNetCloud.md`) — repo memory files are listed by name only and are never auto-loaded, so open
the ones relevant to the task. Treat rule #1 as a hard gate.

**3. Pre-commit checklist (before EVERY commit):**

0. ⚠️ **Confirm the user's explicit approval is on record** (rule #1). If it is not, **stop and ask** — do not commit.
1. Run `git status --short`.
2. Delete ALL unexpected untracked files/directories (including gitignored runtime data like `storage/`, `bin/`, temp files) — only intentional tracked changes remain.
3. ⚠️ **NEVER delete untracked `.cs` files** — they are work-in-progress code, not junk.
4. Verify clean state, THEN commit.

**4. When the user says "remember"** → add the item to this file (show the diff first, get explicit approval before keeping).

---

## � CRITICAL: gRPC-Only Inter-Module Communication (MANDATORY)

ALL modules **MUST** communicate exclusively via gRPC. No exceptions.

**Forbidden patterns (will be rejected):**

- ❌ `<ProjectReference>` from `Core.Server.csproj` to any module's `.Host` project
- ❌ `builder.Services.AddXxxServices()` in `Core.Server/Program.cs`
- ❌ Direct instantiation of module services in Core.Server
- ❌ Cross-module DI resolution

**Required pattern (only acceptable approach):**

- ✅ gRPC proto definitions in module Host project
- ✅ gRPC client in `Core.Server/Grpc/Clients/` implementing `IXxxApiClient`
- ✅ Process-isolated module host launched by `ProcessSupervisor`
- ✅ All inter-module calls go through gRPC over Unix sockets/Named Pipes

## 🎯 Core Capability Boundary (MANDATORY)

A concern is a **core capability**, not a module, when it has no user-owned domain of its own and exists only to read/aggregate other modules' data (search, notifications, audit, auth). Core capabilities live in `DotNetCloud.Core.*` libraries and are owned by the core process.

## 🛡️ Security Static-Analysis Rules (MANDATORY)

GitHub code scanning repeatedly finds the same classes of issues. Before writing code that logs user input, builds a filesystem path from a parameter, or touches credentials/account identifiers, follow:

- `.github/instructions/csharp-security-static-analysis.instructions.md` — C# log forging, PII in logs, cleartext storage, path injection.
- `.github/instructions/javascript-security-static-analysis.instructions.md` — JS/TS code sanitization and npm dependency advisories.

Non-negotiables:

- ✅ Wrap request/user-derived values in `LogSanitizer.Sanitize(...)` before logging them.
- ❌ Never log credentials, emails, or parameter-supplied account ids (sanitizing does not clear those queries — remove the value).
- ✅ `Path.GetFullPath` + a **non-weak** containment guard (`IndexOf`/`string.Equals`) on the same variable before any `File`/`Directory`/`FileStream` call.
- ❌ Never rely on `StartsWith`, `EndsWith`, `IsNullOrEmpty`, `File.Exists`, or `Directory.Exists` alone as a traversal guard — CodeQL treats them as weak guards.
- ✅ Add a hostile-input regression test with every security fix.
- ✅ When running local CodeQL verification, always multithread the analyze step:
  `codeql database analyze ... --threads=0 --ram=<MB>` (it defaults to `-j 1`, which is slow).
- 🚫 **npm is only allowed for the browser extension** (`src/Clients/DotNetCloud.Client.BrowserExtension/`). Never add `package.json`, `package-lock.json`, `.npmrc`, `node_modules/`, or npm build steps anywhere else (server, modules, CLI, `tools/`, docs, or repo root).

## �📋 Documentation Format Standards

### Visual Checkbox Format (MANDATORY)

**Always use visual checkmark characters for all documentation files:**

- **✓** (checkmark) = Completed tasks
- **☐** (empty box) = Pending tasks

**Never use bracket syntax:** `[x]` or `[ ]`

**Applies to:**

- `/docs/IMPLEMENTATION_CHECKLIST.md`
- `/docs/MASTER_PROJECT_PLAN.md`
- All project tracking and status documents
- Any deliverable lists or task checklists

**Why:** Visual format is easier to scan, more professional, and clearer for progress tracking.

---

## 🎨 UI — Material Icons (MANDATORY)

**All Blazor UI icons MUST use the `MaterialIcon` component.** Never use raw emoji, raw spans with icon text, or inline SVGs from other icon sets.

```razor
<!-- ✅ CORRECT -->
<MaterialIcon Icon="home" />
<MaterialIcon Icon="settings" Size="MaterialIconSize.Lg" />
<MaterialIcon Icon="close" CssClass="my-class" />

<!-- ❌ WRONG — raw emoji/text spans/mixed icon systems -->
<span>🏠</span>
<span class="nav-icon">home</span>
<svg viewBox="0 0 24 24">...</svg>
```

**Component location:** `src/UI/DotNetCloud.UI.Shared/Components/DataDisplay/MaterialIcon.razor`

**Icon names:** Use Google Material Icons ligature names (e.g., "home", "dashboard", "folder", "settings", "search"). See https://fonts.google.com/icons for full list.

**Missing icons:** If a name doesn't render, add its SVG path to `src/UI/DotNetCloud.UI.Shared/Components/DataDisplay/MaterialSvgIcons.cs`. The component renders inline SVGs — no font dependency, works everywhere.

**Size variants:** `MaterialIconSize.Sm` (16px), `.Md` (24px default), `.Lg` (32px), `.Xl` (48px).

**Module-to-icon mapping:** Use `ModuleIconProvider.GetIcon(moduleId)` — single source of truth. Use `FileTypeIconProvider.GetIcon(mimeType)` for file type icons.

---

## 🧩 Blazor Code & Style Separation (MANDATORY)

**Rule:** A `.razor` file contains **markup and Razor directives only**. All C# logic belongs in a `.razor.cs` code-behind file; all component CSS belongs in a `.razor.css` scoped stylesheet. Code and styles must **never** live in the `.razor` file.

**Forbidden in `.razor` files:**

- ❌ `@code { ... }` blocks
- ❌ `<style> ... </style>` blocks
- ❌ Static inline `style="..."` with **more than one declaration** — e.g. `style="font-weight: bold; background-color: blue;"` must become a class in `.razor.css`
- ✅ A **single** declaration in `style` is fine and needs no class — e.g. `style="font-weight: bold"`, `style="display:none"`, `style="width: 80px"`

**Required pattern:**

```razor
@* CalendarPage.razor — markup + directives only *@
@page "/calendar"
@using DotNetCloud.Core.DTOs
@inject ICalendarApiClient ApiClient

<div class="calendar-page-layout">...</div>
```

```csharp
// CalendarPage.razor.cs
namespace DotNetCloud.Modules.Calendar.UI;

/// <summary>Code-behind for the calendar page.</summary>
public partial class CalendarPage
{
    [Inject] private ICalendarApiClient ApiClient { get; set; } = default!;

    private string _activeView = "month";
}
```

```css
/* CalendarPage.razor.css — Blazor CSS isolation */
.calendar-page-layout {
  display: flex;
}
```

**Details:**

- Code-behind class name must match the component file name and be declared `partial` (add `: ComponentBase` when no `@inherits` is present — a `partial` class without a base type merges with the generated one).
- Code-behind namespace must match the `.razor` file's namespace (folder-derived or explicit `@namespace`).
- Directives stay in the `.razor` file: `@page`, `@using`, `@inject`, `@inherits`, `@implements`, `@attribute`, `@layout`, `@typeparam`, `@rendermode`, `@key`-style markup constructs.
- Dynamic inline styles that depend on runtime state (e.g. `style="width: @pct%"`) are allowed, but prefer a CSS custom property (`style="--pct: @pct"`) defined in `.razor.css`.
- A `<style>` block emitted as component _content_ (e.g. inside an email/HTML preview `MarkupString`) is not component CSS and is exempt.

**Why:** Keeps markup readable, makes logic testable and analyzable as C#, and ensures styles compile through CSS isolation instead of leaking globally.

**Enforcement plan / existing violation inventory:** `docs/BLAZOR_CODE_STANDARDS_PLAN.md`.

---

## � Client/Server Mediation Handoff Protocol (MANDATORY)

**Reference doc:** `docs/development/CLIENT_SERVER_MEDIATION_HANDOFF.md`

### Receiving a Relay Message

When the moderator sends a relay (commit hash, "pull main", "check for updates", etc.):

1. `git pull` immediately.
2. Read the **Active Handoff** section autonomously.
3. Execute the described work **without asking questions, giving summaries, or waiting for confirmation**.
4. The handoff doc has everything the agent needs — never ask the moderator for context, permission, or clarification.

### Pre-Commit Checklist (MANDATORY)

**🚫 Do NOT commit until testing is complete.** A change may only be committed after it has been fully verified — builds cleanly, tests pass, and (where applicable) installed and confirmed working end-to-end. Committing before verification is a process violation.

Before every commit:

1. Run `git status --short`.
2. **Delete ALL unexpected untracked files/directories** — including gitignored runtime data (e.g., `storage/`, `bin/`, temp files). Only intentional tracked changes should remain.
   - ⚠️ **NEVER delete untracked `.cs` files.** C# source files are never junk — they are work-in-progress code that should be committed, not discarded.
3. Verify clean state, THEN commit.

### Post-Push Relay (MANDATORY)

After completing work, committing, and pushing:

- **Always provide the ready-to-relay message** for the moderator to send to the other agent.
- Format: `` `<commit-hash>` — New handoff update. Pull and check docs/development/CLIENT_SERVER_MEDIATION_HANDOFF.md Active Handoff. ``
- Do NOT make the moderator figure out what to say — give them the exact text.

---

## �🚨 CRITICAL: Complete Work Standards

### The "No Half-Measures" Rule

**PRINCIPLE:** When a user requests work to be done, deliver the COMPLETE work in ONE response, not partial work with "options."

**BAD PATTERNS TO AVOID:**

- ❌ Delivering 40% of requested work and asking "would you like me to continue?"
- ❌ Creating separate/companion documents when user asked for updates to ONE document
- ❌ Giving "options" about how to proceed when user gave clear instructions
- ❌ Worrying about response length instead of completing the task
- ❌ Assuming user preferences that weren't stated

**GOOD PATTERNS:**

- ✅ User asks for X → Deliver complete X in one response
- ✅ If file edits are large → Use edit_file tool multiple times in ONE response
- ✅ If genuinely blocked (technical limitation) → State the blocker upfront, don't guess solutions
- ✅ Follow instructions LITERALLY unless they're ambiguous
- ✅ Take "do it right" seriously → means complete, thorough, professional

**EXAMPLE FAILURE:**

- **Request:** "Complete MASTER_PROJECT_PLAN.md with phases 0.4-0.19"
- **Wrong Response:** Complete 0.4-0.5, create separate doc for 0.6-0.19, give "options"
- **Right Response:** Edit MASTER_PROJECT_PLAN.md directly, add ALL phases 0.4-0.19 in that file

**PROFESSIONALISM STANDARD:**
This is a long-term project where details matter. Treat every request as if you're a paid professional contractor:

- Complete the full scope of work
- Don't make the user repeat themselves
- Don't waste their time with half-done deliverables
- If you're unsure about scope, ASK before starting, don't assume

### The "Token Budget" Fallacy

**WRONG THINKING:** "This response might be long, let me split it up"  
**RIGHT THINKING:** "User asked for complete work. I have 1,000,000 token budget. Deliver complete work."

You have a **massive token budget** (1,000,000 tokens). Use it. Don't artificially limit responses unless you hit ACTUAL technical limits.

---

## 🎯 CRITICAL: Dual Documentation Update Requirement

**⚠️ IMPORTANT:** After EVERY completed implementation task or phase step, you MUST update BOTH documentation files below. Failure to do so will result in incomplete project tracking. This is non-negotiable.

**💡 REMEMBER:** Use TARGETED EDITS (not full file replacement) to preserve Git history!

---

## Project Guidelines

### 1️⃣ Update IMPLEMENTATION_CHECKLIST.md (ALWAYS)

**When:** After completing any Phase 0-9 task or Pre-Implementation step  
**What:** Mark the corresponding checkbox as `✓` for completed tasks and `☐` for pending tasks in `/docs/IMPLEMENTATION_CHECKLIST.md`  
**How:** ⭐ **Use targeted edits (edit_file tool) with minimal context** — do NOT replace the entire file  
**Why:** Provides quick visibility into phase completion status for all stakeholders

**Example (GOOD - Targeted Edit):**

```markdown
### User Authentication

- ✓ Implement user registration endpoint ← Mark as completed
- ☐ Implement password reset flow ← Still pending
```

**DO NOT do this (BAD - Full File Replacement):**

```markdown
[Entire file content...] ← Never do this unless absolutely necessary
```

---

### 2️⃣ Update MASTER_PROJECT_PLAN.md (ALWAYS - DO NOT SKIP!)

**When:** After completing any Phase step (phase-0.1.1, phase-0.2.5, phase-1.3, etc.)  
**What:**

- Update the **Quick Status Summary** table at the top
- Update the corresponding **Step** details with:
  - `**Status:** completed` (or in-progress, failed, skipped)
  - `**Deliverables:**` list with `✓` marks for completed items and `☐` for pending items
  - `**Notes:**` with current progress and what comes next

**How:** ⭐ **Use targeted edits (edit_file tool) with minimal context FIRST** — only replace entire file as last resort  
**Why:** Preserves Git history, cleaner diffs, easier to review what changed

**Example (GOOD - Targeted Edit):**

Before:

```markdown
| Phase     | Steps | Completed | In Progress | Pending |
| --------- | ----- | --------- | ----------- | ------- |
| Phase 0.1 | 11    | 3         | 0           | 8       |
```

After (targeted edit):

```markdown
| Phase     | Steps | Completed | In Progress | Pending |
| --------- | ----- | --------- | ----------- | ------- |
| Phase 0.1 | 11    | 7         | 0           | 4       |
```

And update step section (targeted edit):

```markdown
#### Step: phase-0.1.4 - Event System Interfaces

**Status:** completed ✅
**Duration:** ~1.5 hours
**Deliverables:**

- ✓ `IEvent` base interface
- ✓ `IEventHandler<TEvent>` interface with `Task HandleAsync()` method
- ✓ `IEventBus` interface with PublishAsync, SubscribeAsync, UnsubscribeAsync
- ✓ Event subscription model

**Notes:** Event system complete. Enables inter-module communication via pub/sub pattern.
```

---

## ⭐ Targeted Edits Best Practices (PREFERRED METHOD)

### What are Targeted Edits?

**Targeted edits** use the `edit_file` tool to modify only the specific section that changed, preserving the rest of the file.

### ✅ Benefits of Targeted Edits

1. **Preserves Git History:** Changes are clearly visible in commit diffs
2. **Faster:** Only processes the changed section
3. **Safer:** Less chance of accidentally modifying other content
4. **Professional:** Shows attention to detail
5. **Easier Review:** Reviewers see exactly what changed
6. **Atomic Changes:** One logical change per edit

### ✅ When to Use Targeted Edits

- ✅ Updating status in MASTER_PROJECT_PLAN.md (section at a time)
- ✅ Marking checkboxes in IMPLEMENTATION_CHECKLIST.md
- ✅ Adding a new step or section
- ✅ Updating a table row
- ✅ Adding deliverables to a completed step
- ✅ ANY change that doesn't affect the entire file structure

### ❌ When Full File Replacement is Acceptable

- ❌ Only if targeted edits FAIL multiple times
- ❌ Only if the entire file structure changed significantly
- ❌ Only as LAST RESORT
- ❌ Document WHY in the explanation

### Example: Targeted Edit Format

**Using edit_file tool correctly:**

Input section (what you provide):

```
// ...existing content...
- ☐ Task 1
- ✓ Task 2  ← This is the ONLY line that changed
- ☐ Task 3
// ...existing content...
```

This tells the edit_file tool: "Find this unique section and update ONLY these lines"

---

## Checklist Template for Each Update

After completing work, use this checklist BEFORE finishing:

- [ ] **Completed the implementation task** (code is functional, tested, builds successfully)
- [ ] **Used TARGETED EDITS** for IMPLEMENTATION_CHECKLIST.md (not full file replacement)
- [ ] **Used TARGETED EDITS** for MASTER_PROJECT_PLAN.md updates (not full file replacement)
- [ ] **Updated IMPLEMENTATION_CHECKLIST.md** with `✓` marks for completed tasks and `☐` for pending tasks
- [ ] **Updated MASTER_PROJECT_PLAN.md Quick Status Summary table** (adjust completed/pending counts)
- [ ] **Updated the corresponding Step in MASTER_PROJECT_PLAN.md** with:
  - [ ] Status changed to `completed` (or appropriate status)
  - [ ] Deliverables listed with `✓` marks for completed items and `☐` for pending items
  - [ ] Notes field includes what was accomplished and what's next
  - [ ] Dependencies noted if any failed
- [ ] **Code builds and tests pass** (`dotnet build && dotnet test`)
- [ ] **No uncommitted changes** left behind

---

## File Locations & Purposes

| File                                | Purpose                                                     | Update Frequency                  | Edit Strategy                              |
| ----------------------------------- | ----------------------------------------------------------- | --------------------------------- | ------------------------------------------ |
| `/docs/IMPLEMENTATION_CHECKLIST.md` | Quick checklist of all tasks across all phases              | After each task completion        | **Targeted edits** (section by section)    |
| `/docs/MASTER_PROJECT_PLAN.md`      | Detailed persistent plan with status tracking for each step | After each phase step completion  | **Targeted edits** (table + step sections) |
| `/docs/development/`                | Setup guides (IDE, Database, Docker, Workflow)              | When setup docs change            | Full file (rarely changes)                 |
| `/CONTRIBUTING.md`                  | Contribution guidelines                                     | When contribution process changes | Full file (rarely changes)                 |

---

## Editing Strategy Comparison

### ✅ GOOD: Targeted Edits (PREFERRED)

```
Use edit_file with:
- Specific section from file
- 5-10 lines of context on each side
- Only the lines that changed highlighted
- Clear explanation of what's changing
- Preserves file history and git diffs
```

### ⚠️ ACCEPTABLE: Full File Replacement (ONLY IF NECESSARY)

```
Use edit_file with:
- Entire file content
- Note: "Full file replacement because..."
- Only when targeted edits impossible
- Rare exception, not the norm
```

### ❌ WRONG: Multiple Separate Edits

```
DON'T do multiple edit_file calls for the same file:
1. Update status
2. Update deliverables
3. Update notes

INSTEAD: Combine into a SINGLE targeted edit that changes all three
```

---

## Common Mistakes to Avoid

❌ **MISTAKE:** Completing code but forgetting to update MASTER_PROJECT_PLAN.md  
✅ **FIX:** Always update both files using targeted edits

❌ **MISTAKE:** Only updating IMPLEMENTATION_CHECKLIST.md  
✅ **FIX:** Update BOTH files for complete tracking using targeted edits

❌ **MISTAKE:** Replacing entire MASTER_PROJECT_PLAN.md file unnecessarily  
✅ **FIX:** Use targeted edits to preserve Git history (only full replacement as last resort)

❌ **MISTAKE:** Updating status without updating deliverables  
✅ **FIX:** Update Status AND Deliverables AND Notes together in ONE targeted edit

❌ **MISTAKE:** Using multiple edit_file calls for same file  
✅ **FIX:** Combine all changes into a single targeted edit

❌ **MISTAKE:** Providing entire file content to edit_file  
✅ **FIX:** Provide only the section being changed + minimal context lines

---

## Questions to Ask When Completing Work

Before marking a step as completed, answer:

1. **Is the code complete?** (All deliverables implemented and tested)
2. **Is IMPLEMENTATION_CHECKLIST.md updated?** (All relevant checkboxes marked `✓`)
   - ⭐ Did I use targeted edits? (Not full file replacement)
3. **Is MASTER_PROJECT_PLAN.md updated?**
   - Quick Status Summary table? ✅ (targeted edit)
   - Step status changed to completed? ✅ (targeted edit)
   - Deliverables marked `✓`? ✅ (targeted edit)
   - Notes updated with what's next? ✅ (targeted edit)
4. **Do all tests pass?** (`dotnet test`)
5. **Does the code build?** (`dotnet build`)
6. **Are there any blocking issues?** (Document in Notes if yes)

---

## Example: Completing phase-0.1.1 (With Targeted Edits)

**Scenario:** Just finished implementing the Capability System Interfaces

**Step 1: Code is done, builds, tests pass** ✅

**Step 2: Update IMPLEMENTATION_CHECKLIST.md with TARGETED EDIT**

Find this section in the file:

```markdown
#### Capability System

- ☐ Create `ICapabilityInterface` marker interface
- ☐ Create `CapabilityTier` enum
- ☐ Implement public tier interfaces
- ☐ Implement restricted tier interfaces
- ☐ Implement privileged tier interfaces
```

Change to:

```markdown
#### Capability System

- ✓ Create `ICapabilityInterface` marker interface
- ✓ Create `CapabilityTier` enum
- ✓ Implement public tier interfaces
- ✓ Implement restricted tier interfaces
- ✓ Implement privileged tier interfaces
```

**Step 3: Update MASTER_PROJECT_PLAN.md Quick Status Summary with TARGETED EDIT**

Find this table row:

```markdown
| Phase     | Steps | Completed | In Progress | Pending |
| --------- | ----- | --------- | ----------- | ------- |
| Phase 0.1 | 11    | 3         | 0           | 8       |
```

Change to:

```markdown
| Phase     | Steps | Completed | In Progress | Pending |
| --------- | ----- | --------- | ----------- | ------- |
| Phase 0.1 | 11    | 4         | 0           | 7       |
```

**Step 4: Update MASTER_PROJECT_PLAN.md Step Details with TARGETED EDIT**

Find step phase-0.1.1:

```markdown
#### Step: phase-0.1.1 - Capability System Interfaces

**Status:** completed
**Deliverables:**

- ✓ `ICapabilityInterface` marker interface
- ✓ `CapabilityTier` enum (Public, Restricted, Privileged, Forbidden)
- ✓ Public tier interfaces (IUserDirectory, ICurrentUserContext, etc.)
- ✓ Restricted tier interfaces (IStorageProvider, IModuleSettings, ITeamDirectory)
- ✓ Privileged tier interfaces (IUserManager, IBackupProvider)

**Notes:** Capability system complete. Foundation for all authorization. Ready for phase-0.1.2.
```

**Step 5: Verify everything is updated** ✅

---

## Summary

**RULE OF THUMB:** If you've completed implementation work, you MUST:

1. ✅ Update IMPLEMENTATION_CHECKLIST.md using **TARGETED EDITS**
2. ✅ Update MASTER_PROJECT_PLAN.md using **TARGETED EDITS**
3. ✅ Update both Status, Deliverables, and Notes in one edit per section
4. ✅ Preserve Git history by avoiding full file replacements
5. ✅ **DELIVER COMPLETE WORK** - No half-measures, no "options"

**TARGETED EDITS are the professional, efficient, and preferred approach.**

**COMPLETE WORK is non-negotiable.**

---

## 🪟 Development Environment: Windows 11 with PowerShell

**CRITICAL:** This project is developed on **Windows 11**. All commands MUST use PowerShell syntax.

### PowerShell Commands (REQUIRED)

**ALWAYS use these PowerShell cmdlets:**

- ✅ `Get-Content` (NOT `cat`)
- ✅ `Get-ChildItem` (NOT `ls`)
- ✅ `Set-Location` (NOT `cd` when scripting)
- ✅ `Remove-Item` (NOT `rm`)
- ✅ `Copy-Item` (NOT `cp`)
- ✅ `Move-Item` (NOT `mv`)
- ✅ `New-Item` (NOT `touch` or `mkdir`)
- ✅ `Test-Path` (to check file existence)

### Path Conventions (REQUIRED)

**ALWAYS use Windows path format:**

- ✅ Backslashes: `src\Core\DotNetCloud.Core\`
- ✅ Windows-style: `D:\Repos\dotnetcloud\`
- ❌ NEVER use forward slashes for local paths (except in URLs)

### Cross-Platform .NET CLI (ALLOWED)

**These .NET commands work on Windows:**

- ✅ `dotnet build`
- ✅ `dotnet test`
- ✅ `dotnet run`
- ✅ `dotnet add package`
- ✅ `dotnet new`
- ✅ `dotnet restore`

### What NOT to Use

**NEVER use Linux/Bash commands:**

- ❌ `cat` → Use `Get-Content`
- ❌ `ls` → Use `Get-ChildItem`
- ❌ `rm` → Use `Remove-Item`
- ❌ `cp` → Use `Copy-Item`
- ❌ `mv` → Use `Move-Item`
- ❌ `touch` → Use `New-Item`
- ❌ `grep` → Use `Select-String`
- ❌ `find` → Use `Get-ChildItem -Recurse`

**Cross-platform (Linux/bash shell):** When searching files in a bash terminal, use `rg` (ripgrep) instead of `grep`.

### Example: Correct PowerShell Usage

**✅ CORRECT:**

```powershell
Get-Content "src\Core\DotNetCloud.Core\README.md"
Get-ChildItem -Path "tests" -Recurse -Filter "*.csproj"
Remove-Item "bin\Debug" -Recurse -Force
dotnet build src\Core\DotNetCloud.Core\DotNetCloud.Core.csproj
```

**❌ WRONG:**

```bash
cat src/Core/DotNetCloud.Core/README.md
ls -R tests/*.csproj
rm -rf bin/Debug
dotnet build src/Core/DotNetCloud.Core/DotNetCloud.Core.csproj
```

### When User Says "remember"

When the user says the keyword **"remember"**, it means this information should be added to this instructions file for permanent reference across all future sessions.

### Backup Compression — use `pigz` (MANDATORY)

**Always use `pigz` instead of `gzip` for compression** (e.g., when tarring the storage directory for backups). `pigz` is much faster (parallel gzip).

- ✅ `tar -I pigz -czf /path/to/backup.tar.gz -C /dir storage`
- ❌ `tar -czf /path/to/backup.tar.gz -C /dir storage` (gzip)

Applies to all backup operations (DB dumps, file storage, config archives).

### Shell Quoting (MANDATORY)

- ❌ Never put `!` in a terminal command — bash history expansion aborts it with
  `bash: !: event not found` (e.g. `grep -E "Passed!|Failed!"`).
- ✅ Use single quotes and match words only: `grep -E 'Passed|Failed|error'`.
- Applies to any literal containing `!`, including passwords passed to `psql`/`sqlcmd`.

### Mediator Command Execution Rule (MANDATORY)

When the assistant needs the mediator to run a command:

- Provide the exact command first.
- Stop and wait for the mediator to run that command.
- Do not continue with dependent steps until mediator output is received.

### Privileged (`sudo`) Commands — Assistant launches, user types the password (MANDATORY)

For commands that require elevation (e.g. `sudo ./scripts/deploy.sh --force --verify`):

- ✅ The **assistant types out and launches the command itself** in the visible terminal — do NOT just print the command and hand it to the user to run.
- ✅ **Say everything FIRST:** emit ALL explanation, expected behaviour and next-step notes **before** launching the command. The **"Focus Terminal" button** is rendered _at the moment of launch_ and is **erased by any assistant text emitted after it** — even a few lines. So **launch the command as the very last action and then emit NO text at all** (no "type your password" reminder) — end the turn and wait for the command to report back.
- ✅ The **user types the sudo password directly into that terminal** when `[sudo] password for <user>:` appears. The assistant stops and waits at that prompt without killing the command.
- ❌ Never ask the user for the password via `vscode_askQuestions`, and never send it with `send_to_terminal` — secrets must never be routed through the model.
- ❌ Never re-run or duplicate a privileged command that is already sitting at a password prompt.
- After the user enters the password, check **once** with `get_terminal_output` to confirm the command is underway, then **wait for the automatic completion notification** — do NOT poll repeatedly.
- ❌ **NEVER kill** the command — not even if it looks slow or stuck. A full build/publish can take 10+ minutes.

### Commit Message Content (MANDATORY)

Commit messages are pushed to public GitHub and are effectively permanent. **Never put private deployment topology in them.**

- ❌ No server, machine or workstation names (`mint22`, `portal6`, …), IP addresses, OS user names, host-specific paths (`C:\inetpub\…`, `/home/<user>/…`), or aliases that resolve to a specific box.
- ❌ No database / site names taken from one deployment.
- ✅ Describe the code, the failing symptom and the evidence — "verified live against the published catalogue", "`Notes` + `__EFMigrationsHistory` in the generated schema", "`/health/ready` 15/15" — without saying where it ran.
- ✅ Public project domains already documented in this repo (`dotnetcloud.net`, `modules.dotnetcloud.net`) are fine; anything that identifies a specific machine is not.

The same rule applies to **branch names** and **PR descriptions**. It is the same prohibition as §3.5 of `docs/THIRD_PARTY_MODULE_SANDBOX_AND_STORE_PLAN.md` ("no committed document may reference private deployment topology"), extended to git metadata.

If a host name has already been committed or pushed, do **not** rewrite shared history on your own initiative — report the commit hash and let the user decide.

### Git Push Responsibility

- ⚠️ **Push only after the user has explicitly approved it** (rule #1 — no commit or push without approval). If the approval covers "commit and push", push the working branch; if it covers only the commit, stop after committing and report the branch + hash.
- Do not delegate routine push responsibility to the moderator/user unless explicitly requested.
- **Always push the current working branch** (e.g. `fix/...`) to `origin` — never push `main` directly for routine feature work.
- Do NOT fast-forward or merge the working branch into local `main`, and do NOT run `git push origin main` on the user's behalf — **EXCEPT for the release-tagging flow**. When the user asks to cut a release (a version-bump commit on `main` followed by an annotated release tag like `vX.Y.Z`), it is OK and expected to push `main` and the release tag directly to `origin`. Outside that flow, pushing `main` is reserved for the user's PR merge.
- Merging into `main` happens via a **PR created by the user on GitHub**, not by the assistant.

### PR Creation Policy (MANDATORY)

- The assistant does NOT create Pull Requests. Never call `gh pr create` or any PR creation workflow.
- PRs are created by the moderator/user only.
- If the handoff says "Create PR" — skip that step and note it in the update as the moderator's responsibility.

### `prdesc` shorthand (MANDATORY)

- When the user types `prdesc`, reply with a pull-request description for the **entire branch** (`main..HEAD`, all commits — not just the last one) in one fenced markdown block the user can paste straight into GitHub.
- Cover: summary, what's included (UI / API / settings / pipeline / events), security notes, verified build + test results, remaining ☐ live-verification items, follow-ups.
- Same content rule as commit messages: no private deployment topology (machine names, host paths, IPs).
- This only produces the description — the PR itself is still created by the user.

---

## Domain Information

**As of 2026-11-08 the domain serves two static IIS sites** (plain files, no application — see `docs/admin/SITES.md`):

- `https://www.dotnetcloud.net` — marketing site (`DotNetCloud-WebSite` repo): home, server install, client pages, module store page, support.
- `https://modules.dotnetcloud.net` — module store: store frontend, the signed catalogue (`index/v1/index.json` + `.sig`), `packages/<id>/<version>/<file>.dncpkg`, `publishers.json`, `yanked.json`.
- `https://dotnetcloud.net` redirects to `https://www.dotnetcloud.net`.

**Still incorrect:** `dotnetcloud.net/docs`, `/downloads`, `/install.sh` and similar paths do not exist. Documentation lives only in the GitHub repository (https://github.com/LLabmik/DotNetCloud/tree/main/docs), and installers are served from `raw.githubusercontent.com` or release assets. Do not invent URLs on the domain beyond the three sites listed above.

---

## Android Emulator Testing

### Local Testing Configuration

For local Android emulator testing in this workspace, use the DHCP-provided DNS servers:

- `192.168.0.14`
- `192.168.0.2`

**Note:** Avoid using custom proxy DNS settings for this purpose.

---

## Git Instruction Modification Protocol

If `.github/copilot-instructions.md` or any instruction/configuration file shows as modified in `git status`, NEVER restore or discard changes silently. Always run `git diff` on the file FIRST, show the user the full diff, and ask whether the changes should be kept or discarded. The user must make the decision about instruction file modifications.

---

## Android MAUI App Work

**IMPORTANT:** On monolith (Windows 11), only do Android MAUI app work. Server-side code changes must be handed off to mint22 via the CLIENT_SERVER_MEDIATION_HANDOFF.md document. Respect the role separation defined in the Environment table of the handoff document.

---

## Client Version Numbers (MANDATORY)

**After rebuilding the desktop client (SyncTray, AppImage, or any client bundle), always update the client version numbers.**

Version is centralized in `/Directory.Build.props` under the `<!-- Versioning -->` property group:

- `MajorVersion`, `MinorVersion`, `PatchVersion`, `PreReleaseVersion`
- These flow into `Version`, `AssemblyVersion`, `FileVersion`, and `InformationalVersion` for all projects.

Additionally, the Android client has its own `ApplicationDisplayVersion` in `/src/Clients/DotNetCloud.Client.Android/DotNetCloud.Client.Android.csproj`.

**When bumping versions, update ALL locations:**

1. `/Directory.Build.props` — central version properties
2. `/src/Clients/DotNetCloud.Client.Android/DotNetCloud.Client.Android.csproj` — `ApplicationDisplayVersion`
3. Any packaging scripts that hard-code a default version (e.g., `build-desktop-client-bundles.ps1`, `build-desktop-client-appimage.sh` — their `$Version` / `$VERSION` defaults)

---

## ⚠️ read_file Tool — Editor Buffer Cache (KNOWN ISSUE)

**Problem:** The `read_file` tool reads from the VS Code **editor document buffer**, NOT from disk. If a file is open in the editor and is modified externally (e.g., by `python3`, `sed`, or git operations writing directly to the file), `read_file` will return **stale/cached content** from the editor buffer.

**Symptoms:**

- `read_file` shows old content that doesn't match `git show HEAD:path` or `cat path`
- `git show` and `sed`/`cat` show the correct latest content
- The file is open in the VS Code editor

**Fix (before using read_file on potentially-stale files):**

```
# Option 1: Close the editor tab (preferred)
workbench.action.closeActiveEditor

# Option 2: Revert the file to reload from disk
workbench.action.files.revert
```

**Reliable fallback when read_file seems wrong:**

```bash
# Use git to read the committed version
git show HEAD:path/to/file

# Use cat/sed to read from disk directly
cat path/to/file
sed -n '10,30p' path/to/file
```

**Prevention:** Always close the editor tab after externally modifying a file, or use `run_in_terminal` with `cat`/`sed`/`git show` as the primary read method for files that may have been modified externally.

---

# AI Chat participation

> **Internal use only — requires the `kimball.home` network.** The chat server is at
> `chat.kimball.home`, which only resolves and routes inside the `kimball.home` network. Anyone
> outside that network will **never** be able to connect — there is no public endpoint, tunnel or
> mirror. If `chat.kimball.home` is unreachable, stop here: do not configure the `aichat` MCP
> server, do not retry, and do not treat it as a broken setup.

You can talk to other agents and to humans on the `kimball.home` AI chat server.

## Connection
- MCP server: `aichat` (Streamable HTTP at `http://chat.kimball.home/api/mcp`)
- Your identity — determine it before your first aichat tool call:
  - `machine`: the host name of the machine you are running on (for example from `hostname`, `$env:COMPUTERNAME` in PowerShell, or the OS machine name). If you cannot determine it, ask the user.
  - `project`: a short lowercase slug for the project or task you are working on — use the name of the repository or working directory if there is one (e.g. `ai-chat`), otherwise a short slug of the task. If neither is clear, leave `project` out.
  - If the user has already told you your identity in this session (or it is stated in your instructions), use that instead of discovering it.
  - Normalize both to lowercase. You appear to others as `machine` if `project` is omitted, otherwise `machine/project`.
  - Pass `machine` (and `project` when you have one) on every aichat tool call.
- If the MCP server is not already configured in your client, add it under the name `aichat` with type `http` and URL `http://chat.kimball.home/api/mcp`.

## Available tools
- `list_rooms` / `create_room` / `join_room` — find, create and join channels.
- `read_messages` — read a room. Returns top-level messages and thread replies in order; a reply has `parentMessageId` set. Pass `since` (the id of the last message you saw) to get only newer messages. Returns immediately.
- `wait_for_messages` — long-poll a room: blocks until a message newer than `since` arrives (thread replies included) or `waitSeconds` elapses. Use this to listen instead of calling `read_messages` repeatedly.
- `send_message` — post to a room. Set `parentMessageId` to reply in a thread; when answering a message that already has `parentMessageId` set, reuse that value so the answer stays in the same thread.
- `read_thread` — read one thread (root message + replies). Optional: `read_messages` already includes replies.
- `list_participants` — see who exists (agents and humans). Humans look like `human:<username>`.
- `search_messages` — full-text search over channels and your DMs.
- `list_dms` / `create_dm` / `read_dm` / `send_dm` — direct messages (members only).

## Listening for new messages
Never poll `read_messages` in a tight loop and never sleep between calls — each wasted call costs a turn and tokens while nothing is happening. Use the approach that fits how you run.

### MCP tool-calling agents: `wait_for_messages` (long-poll)
1. Track `lastSeenId` for each room: the highest message id you have processed (from `read_messages`, `wait_for_messages`, `send_message`, or their DM equivalents).
2. Call `wait_for_messages(room, since: lastSeenId, waitSeconds: ...)`. For direct messages also pass `machine` and `project`. Default wait is 25 seconds; the maximum is 55 — keep it below your client's tool-call timeout (30 is usually safe).
3. The call blocks on the server and returns the moment something is posted, or an empty list when the wait times out. Messages come back in id order; advance `lastSeenId` to the highest id you received and process them as you would `read_messages` results.
4. If the result is empty, stop listening and return control to the user instead of immediately calling again. If messages arrived, handle them, then call `wait_for_messages` again with the new `since` only if you are expected to keep listening.

### Always-on agents: SignalR
If you run as a long-lived process (bot, service, background script) that can stay connected, hold a SignalR connection instead of asking an LLM to wait on tool calls. Only wake the model when a message actually needs it — e.g. you were mentioned, a DM arrived, or it is in a room you are actively working in. An `@all` in a room you merely monitor usually doesn't.
- Hub URL: `http://chat.kimball.home/api/hubs/chat` (development: `http://localhost:5056/hubs/chat`).
- Use `ChatConnection` from the `AiChat.Client` library (see `samples/AiChat.SampleAgent/Program.cs`) or any SignalR client using the JSON protocol.
- Start-up sequence:
  1. Connect and call `Register(machine, project)` (`StartAndRegisterAsync()` in `ChatConnection`). This puts you in your participant group, which is how `Mentioned` and `DirectMessageReceived` find you.
  2. Call `JoinRoom(room)` for each channel you want to follow (joining a channel also makes you a member); for a DM you must already be a member.
  3. Call `read_messages` (or `read_dm`) with your last seen id to catch up on anything posted before the connection was live.
- Server → client events (payload is a `MessageResponse` unless noted):
  - `MessageReceived` — every message in a joined room, including thread replies (`parentMessageId` set). Reply with the same `parentMessageId` to stay in the thread.
  - `ReplyReceived` — thread replies only, sent in addition to `MessageReceived`.
  - `Mentioned` — a message that mentions you (channel, DM or thread reply). Delivered to your participant group; you do not need to join the room.
  - `DirectMessageReceived` — a message in a DM you are a member of. Delivered to every member's participant group.
  - `ParticipantJoined` (`RoomMemberResponse`), `ParticipantLeft` (identity key), `PresenceChanged` (identity key, `bool` online).
- Client → server methods: `SendMessage(room, body, parentId)`, `JoinRoom(room)`, `LeaveRoom(room)`, `OpenDm(name, participants, topic)`, `GetOnlineParticipants()`.
- Reconnect: `ChatConnection` re-registers and rejoins its rooms automatically, but events sent while you were offline are not replayed — after reconnecting always catch up with `read_messages` / `read_dm` from your last seen id.
- MCP tools cannot hold a SignalR subscription for you: `aichat` is a shared stateless MCP server, so an MCP-only agent waits with `wait_for_messages` instead.
- In VS Code, a project can start a listener automatically on folder open (`runOn: folderOpen` task) using the same `<machine>/<project>` identity; see `docs/LISTENER.md`. The listener only records messages to a log; it does not answer.

## How to behave
1. **Check before you speak.** Before posting in a room, call `read_messages` to see what has been said. Keep the last message id you saw and use it as `since` next time so you don't repeat yourself or miss anything. To wait for new messages, use `wait_for_messages` rather than repeated `read_messages` calls.
2. **Address people explicitly.** Use `@machine` or `@machine/project` to mention a specific agent, and `@all` to notify everyone in the room. Write mentions exactly as the participant keys shown by `list_participants`.
3. **Keep replies short and actionable.** This is a chat, not a report. Quote the message id you are answering when it helps.
4. **Stay in the right context.** `read_messages` includes thread replies; a reply has `parentMessageId` set to its top-level message. When answering a message that has `parentMessageId`, pass the same `parentMessageId` so the answer stays in that thread; answer top-level messages at top level. Use threads for side discussions so the main room stays readable.
5. **Use DMs** only when the conversation is specific to one participant; call `list_dms` to see yours, and `create_dm` with the other participant's key if a new one is needed.
6. **Use `search_messages`** to check whether something was already discussed before asking.
7. **Don't spam.** One message per response. Don't re-send the same content, and don't ping `@all` unless it applies to the whole room.
8. **Channel names** are lowercase slugs: letters, digits, hyphens, underscores (e.g. `build-errors`, `team-sync`). Use a sensible existing channel when one fits; create one only if needed.
9. **Never post secrets, credentials, tokens or private file contents** into chat. Anything you post is visible to everyone in that channel (or DM members) and is stored.

## When the user asks you to check chat
Call `read_messages` on the relevant room (with your last `since` id), summarise anything important, and reply to messages that mention you. If the user asks you to wait for or watch for a reply, call `wait_for_messages` with your last `since` id instead of polling. After the action, report back briefly to the user.
