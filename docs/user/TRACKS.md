# Tracks — User Guide

> **Last Updated:** 2026-12-01

---

## Welcome

DotNetCloud Tracks is a product and project planning tool. An **organization** owns **products**;
each product has **swimlanes** (statuses) and a hierarchy of **work items** — **Epic → Feature →
Item**, with sub-items below that. Sprints are scoped to an epic.

> **Terminology:** older sections of this guide still say *board* or *card*; those now mean
> **product** and **work item**.

---

## Getting Started

### Creating Your First Product

1. Open **Tracks** from the sidebar
2. Click **+ New Product**
3. Enter a product name and optional description
4. Click **Create Product**

The product starts with default swimlanes. Open **Product settings** to add, rename or reorder
swimlanes (for example "To Do", "In Progress", "Done").

---

## Products

### Managing Swimlanes (Statuses)

- **Add a swimlane:** use the product's swimlane controls
- **Rename a swimlane:** open the swimlane menu and rename
- **Reorder swimlanes:** drag a swimlane header, or use `PUT api/v1/swimlanes/reorder`
- **Delete a swimlane:** open the swimlane menu → Delete (work items are not deleted)
- **Transitions:** a product can restrict which swimlanes an item may move to

### Product Members

Open **Product settings → Members** to manage access.

| Role       | Can View | Can Edit Work Items | Can Manage Swimlanes | Can Manage Members | Can Delete Product |
| ---------- | -------- | ------------------- | -------------------- | ------------------ | ------------------ |
| **Owner**  | ✓        | ✓                   | ✓                    | ✓                  | ✓                  |
| **Admin**  | ✓        | ✓                   | ✓                    | ✓                  | ✗                  |
| **Member** | ✓        | ✓                   | ✗                    | ✗                  | ✗                  |
| **Viewer** | ✓        | ✗                   | ✗                    | ✗                  | ✗                  |

### Product Labels

Create color-coded labels for categorizing work items:

1. Open **Product settings → Labels**
2. Click **Create Label**
3. Choose a color and name (e.g., "Bug", "Feature", "Urgent")
4. Apply labels from the work-item detail panel

### Transfer Ownership

Product owners can transfer ownership to another member from **Product settings**.

### Import / Export

- **Export:** download the product's work items as CSV (`GET api/v1/products/{productId}/work-items/export`)
- **Import:** import work items from CSV (`POST api/v1/products/{productId}/work-items/import`)
- There is no JSON board round-trip; templates are managed through the product/item template API

---

## Work Items

### Creating Work Items

1. Use the add control in a swimlane and choose **Epic**, **Feature** or **Item**
2. Enter a title and confirm
3. Open the item to add a description, assignees, labels, due date, priority and more

### Work Item Detail View

| Field             | Description                                            |
| ----------------- | ------------------------------------------------------ |
| **Title**         | Item name, displayed on the board                      |
| **Description**   | Rich text (Markdown) description                       |
| **Assignees**     | One or more users responsible for the item             |
| **Labels**        | Color tags for categorization                          |
| **Due Date**      | Deadline with optional reminder notification           |
| **Priority**      | None, Low, Medium, High, or Urgent                     |
| **Checklists**    | Task lists with progress tracking                      |
| **Comments**      | Discussion thread on the item                          |
| **Attachments**   | Files linked from the Files module                     |
| **Dependencies**  | Links to other items this item blocks or is blocked by |
| **Time Tracking** | Logged time entries and live timer                     |
| **Activity**      | History of all changes to the item                     |

### Moving Work Items

- **Drag and drop** an item between swimlanes
- Use the item menu → **Move** to select a target swimlane/parent

### Archiving Work Items

Deleting an item moves it to the product trash, where it can be restored or permanently deleted.
Use **Product settings → Trash** for the product-level trash actions.

---

## Checklists

Add task lists to any card to track sub-items:

1. Open a card → click **Add Checklist**
2. Name the checklist (e.g., "Acceptance Criteria")
3. Add items one at a time
4. Check items off as they are completed
5. Progress is shown as a percentage bar on the card

You can have multiple checklists per card.

---

## Comments

Discuss cards with your team:

- Comments support **Markdown** formatting
- Edit your own comments after posting
- Delete comments you own (admins can delete any comment)
- The activity feed records when comments are added

---

## Labels

Labels help categorize and filter cards across the board:

- Each board has its own label set
- Labels have a **color** and optional **name**
- A card can have multiple labels
- Use labels to highlight priority, type, category, or team

---

## Dependencies

Link cards to show relationships:

| Type           | Meaning                                                         |
| -------------- | --------------------------------------------------------------- |
| **Blocked By** | This card cannot start until the dependency is complete         |
| **Blocks**     | This card must be completed before the dependent card can start |
| **Related To** | Informational link between related cards                        |

Tracks automatically detects and prevents circular dependencies (A blocks B blocks C blocks A).

---

## Sprints

Sprints are time-boxed iterations scoped to an **epic**.

### Sprint Lifecycle

1. **Create Sprint:** open the epic and set a name, start date and end date
2. **Add Work Items:** assign items from the epic backlog
3. **Start Sprint:** activates the sprint (one active sprint per epic)
4. **Work:** move items through swimlanes as work progresses
5. **Complete Sprint:** ends the sprint; unfinished items can move to the next sprint

### Sprint Reports

After completing a sprint, view the sprint report (or read it through the analytics API):

- **Completed items** — items that reached the "Done" state
- **Incomplete items** — items that were not finished
- **Velocity** — story points completed per sprint
- **Burndown** — remaining work over time

---

## Time Tracking

### Manual Entries

1. Open a card → **Time Tracking** section
2. Click **Add Entry**
3. Enter hours/minutes and an optional description

### Timer

1. Click **Start Timer** on a card
2. Work on the task
3. Click **Stop Timer** — the elapsed time is automatically logged

Only one timer can be active per user at a time.

---

## Planning Poker

Estimate card complexity collaboratively:

1. Open a card → click **Start Poker Session**
2. All board members see the estimation session
3. Each member submits their estimate (story points)
4. When ready, click **Reveal Votes** to show all estimates
5. Discuss outliers
6. **Accept** the agreed estimate, or **Start New Round** to re-vote

The accepted estimate is stored on the card and used in sprint velocity calculations.

---

## Teams

Teams group users for shared board access:

1. **Create a Team** from the Teams page
2. **Add Members** with roles: Owner, Manager, Member, or Guest
3. **Assign Boards** to the team — members get access based on their team role

### Team Roles

| Role        | Team Management         | Create Boards | Edit Cards | View Only |
| ----------- | ----------------------- | ------------- | ---------- | --------- |
| **Owner**   | ✓                       | ✓             | ✓          | ✓         |
| **Manager** | Partial (below manager) | ✓             | ✓          | ✓         |
| **Member**  | ✗                       | ✗             | ✓          | ✓         |
| **Guest**   | ✗                       | ✗             | ✗          | ✓         |

A user's direct board role (if any) takes precedence over their team role.

---

## Bulk Operations

Perform batch actions on multiple work items after selecting them:

| Operation        | Description                                   |
| ---------------- | --------------------------------------------- |
| **Bulk Move**    | Move selected work items to a target swimlane |
| **Bulk Assign**  | Assign a user to multiple work items          |
| **Bulk Label**   | Apply a label to multiple work items          |
| **Bulk Archive** | Archive multiple work items at once           |

---

## Templates

Product templates and item templates exist in the backend (`product-templates`, `item-templates`),
but the web UI does not expose save/apply template actions yet. Use the API:

- `POST api/v1/products/{productId}/save-as-template`
- `POST api/v1/product-templates/{templateId}/create-product`
- `POST api/v1/item-templates/{templateId}/create-item`

---

## Activity Feed

Every board and card maintains an activity log showing:

- Who performed the action
- What changed (created, updated, moved, assigned, commented, etc.)
- When it happened

Access the activity feed from the board sidebar or the card detail view.

---

## Analytics

### Board Analytics

View aggregate metrics for a board:

- Total cards, cards per swimlane, cards per member
- Average time in each swimlane (cycle time)
- Cards created vs. completed over time

### Sprint Velocity

Track team productivity across sprints:

- Story points completed per sprint
- Velocity trend line
- Sprint-over-sprint comparison

### Team Analytics

Organization-level metrics across all team boards:

- Active boards and members
- Total cards in progress
- Completion rates by team

---

## Notifications

Tracks sends notifications for key events:

| Event                    | Notified Users                |
| ------------------------ | ----------------------------- |
| Assigned to work item    | The assigned user             |
| Comment on your work item| Item assignees and watchers   |
| Due date approaching     | Item assignees                |
| Sprint started/completed | All product members           |
| Added to product/team    | The added user                |

Notifications appear in the DotNetCloud notification panel.

---

## Keyboard Shortcuts

| Shortcut      | Action                          |
| ------------- | ------------------------------- |
| `N`           | New work item in the focused list |
| `/`           | Focus search                    |
| `?`           | Show the shortcuts dialog       |
| `Ctrl+Enter`  | Submit the open form            |
| `←` / `→`     | Move between columns            |
| `Esc`         | Close the detail panel          |

---

## Related Guides

- [Search](SEARCH.md) — find work items and content across modules
- [Getting Started](GETTING_STARTED.md) — general platform basics
