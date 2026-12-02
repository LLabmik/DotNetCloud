# DotNetCloud Tracks Module

> **Module ID:** `dotnetcloud.tracks`
> **Version:** 2.0.2
> **Status:** Implemented (Phase 4; rewritten as the v2 product/work-item model)
> **License:** AGPL-3.0

> **⚠️ Terminology:** this overview retains some pre-2.0 *board*/*card* wording. The current API and
> model are documented in [`REST_API.md`](REST_API.md): Organization → Product → Swimlane, with
> work items (Epic → Feature → Item).

---

## Overview

The Tracks module provides product and project planning for DotNetCloud organizations. Products own swimlanes (statuses), members, labels, goals, milestones, custom fields and work items. Work items form an Epic → Feature → Item hierarchy with sub-items; sprints are epic-scoped. The module also provides time tracking, planning poker, dependencies, checklists, comments, attachments, automation/recurring rules, reviews, teams, analytics and real-time collaboration.

## Key Features

| Feature             | Description                                                                                    |
| ------------------- | ---------------------------------------------------------------------------------------------- |
| **Kanban Boards**   | Multi-swimlane boards with customizable columns, backgrounds, and visibility (public/private)  |
| **Cards**           | Rich cards with descriptions (Markdown), due dates, priority, assignees, and position tracking |
| **Swimlanes**       | Ordered columns within boards, reorderable, with card containment                              |
| **Sprints**         | Time-boxed iterations with start/complete lifecycle, card assignment, and velocity tracking    |
| **Comments**        | Threaded comments on cards with Markdown support                                               |
| **Checklists**      | Multi-checklist support per card with toggleable items and progress tracking                   |
| **Labels**          | Color-coded labels per board, assignable to cards for categorization                           |
| **Dependencies**    | Card-to-card dependency tracking with cycle detection                                          |
| **Time Tracking**   | Manual time entries and start/stop timer per card                                              |
| **Planning Poker**  | Multi-round estimation sessions with vote submission, reveal, and acceptance                   |
| **Attachments**     | File attachments on cards integrated with the Files module                                     |
| **Bulk Operations** | Batch move, assign, label, and archive cards across swimlanes                                  |
| **Board Templates** | Create reusable board structures; instantiate boards from templates                            |
| **Card Templates**  | Create reusable card structures from existing cards                                            |
| **Teams**           | Team-based board ownership with role hierarchy (Owner > Manager > Member > Guest)              |
| **Analytics**       | Board analytics, team analytics, sprint reports, and velocity charts                           |
| **Activity Feed**   | Per-board and per-card activity logs with actor/action/target tracking                         |
| **Real-Time**       | SignalR hub for live card moves, board updates, and poker sessions                             |
| **Notifications**   | Event-driven notifications for assignments, comments, due dates, and mentions                  |
| **Import/Export**   | Board export to JSON and import from external sources                                          |

## Architecture

The Tracks module follows the DotNetCloud module architecture pattern with seven projects:

```
src/Modules/Tracks/
├── DotNetCloud.Modules.Tracks/                # Core domain models, DTOs, interfaces, events
├── DotNetCloud.Modules.Tracks.Data/           # EF Core context, entity configs, services
├── DotNetCloud.Modules.Tracks.Data.SqlServer/ # SQL Server migrations
├── DotNetCloud.Modules.Tracks.Host/           # REST controllers, gRPC services
├── DotNetCloud.Modules.Tracks.Shared/         # Contracts shared by host and UI
├── DotNetCloud.Modules.Tracks.Web/            # Blazor WebAssembly UI
└── DotNetCloud.Modules.Tracks.Web.Services/   # Browser-side services
```

### Module Manifest

The `TracksModuleManifest` declares:

- **Required Capabilities:** `IAuditLogger`, `IUserDirectory`, `INotificationService`, `IOrganizationDirectory`, `IRealtimeBroadcaster`
- **Published Events:** `ProductCreatedEvent`, `ProductDeletedEvent`, `WorkItemCreatedEvent`, `WorkItemUpdatedEvent`, `WorkItemMovedEvent`, `WorkItemDeletedEvent`, `WorkItemAssignedEvent`, `WorkItemCommentAddedEvent`, `WorkItemCommentDeletedEvent`, `SprintStartedEvent`, `SprintCompletedEvent`, `PokerSessionStartedEvent`, `PokerSessionRevealedEvent`, `PokerSessionCompletedEvent`, `TeamCreatedEvent`, `TeamDeletedEvent`, `MilestoneReachedEvent`
- **Subscribed Events:** none

### Data Flow

```
Client → REST API / gRPC → Service Layer → EF Core → Database
                                         → ITracksRealtimeService → SignalR (IRealtimeBroadcaster)
                                         → ITracksNotificationService → Core Notification System
                                         → IEventBus → Other Modules
```

## Project Structure

### DotNetCloud.Modules.Tracks (Core)

| Directory   | Contents                                                                                                                                                               |
| ----------- | ---------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `Models/`   | Entity models (`Board`, `BoardSwimlane`, `Card`, `Sprint`, `Comment`, `Checklist`, `Label`, `Dependency`, `TimeEntry`, `PokerSession`, `Attachment`, `TeamRole`, etc.) |
| `DTOs/`     | Data transfer objects for all API requests/responses                                                                                                                   |
| `Events/`   | Domain events implementing `IEvent` (board, card, sprint, poker events)                                                                                                |
| `Services/` | Service interfaces (`IBoardService`, `ICardService`, `ISwimlaneService`, etc.)                                                                                         |

### DotNetCloud.Modules.Tracks.Data (Data Access)

| Directory        | Contents                                                                                                                                                                                                                                                                                                                                                                                                                                                                            |
| ---------------- | ----------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `Configuration/` | EF Core `IEntityTypeConfiguration` for all 20+ entities                                                                                                                                                                                                                                                                                                                                                                                                                             |
| `Services/`      | Service implementations (21 services: `BoardService`, `CardService`, `SwimlaneService`, `SprintService`, `CommentService`, `ChecklistService`, `LabelService`, `DependencyService`, `TimeTrackingService`, `PokerService`, `AttachmentService`, `ActivityService`, `TeamService`, `AnalyticsService`, `SprintReportService`, `BulkOperationService`, `BoardTemplateService`, `CardTemplateService`, `DueDateReminderService`, `TracksRealtimeService`, `TracksNotificationService`) |
| `Migrations/`    | PostgreSQL and SQL Server migrations                                                                                                                                                                                                                                                                                                                                                                                                                                                |

### DotNetCloud.Modules.Tracks.Host (Web Host)

| Directory      | Contents                                                      |
| -------------- | ------------------------------------------------------------- |
| `Controllers/` | 15 REST API controllers (see API section below)               |
| `Services/`    | gRPC services (`TracksGrpcService`, `TracksLifecycleService`) |
| `Protos/`      | Protobuf service definitions (11 RPCs)                        |

## Controllers

The module currently exposes **34 controllers / 194 routes** (Products, Swimlanes, WorkItems,
Sprints, Comments, Checklists, Dependencies, TimeEntries, Attachments, Poker, Reviews, Goals,
Milestones, Teams, Templates, Analytics, Automation, RecurringRules, CustomFields, CustomViews,
Guests, ShareLinks, Webhooks, Activity, Widget and more). The complete route inventory is in
[`REST_API.md`](REST_API.md); the old board/card controller list has been removed.

## Authorization Model

Tracks uses a two-tier authorization model:

### Product Roles

| Role       | Permissions                                                       |
| ---------- | ----------------------------------------------------------------- |
| **Owner**  | Full control: delete product, transfer ownership, manage members  |
| **Admin**  | Manage members, swimlanes, labels, sprints; edit all work items   |
| **Member** | Create/edit own work items, add comments, manage checklists       |
| **Viewer** | Read-only access to product, swimlanes and work items             |

### Team Roles

| Role        | Permissions                                               |
| ----------- | --------------------------------------------------------- |
| **Owner**   | Full team control, manage all products, promote managers  |
| **Manager** | Create products, manage team members (below manager level) |
| **Member**  | Access team products, create work items                   |
| **Guest**   | Read-only access to team products                         |

Product membership takes precedence over team membership. A user's effective product role is the higher of their direct product role and their mapped team role.

## Database Support

| Provider   | Status                         |
| ---------- | ------------------------------ |
| PostgreSQL | Supported (schema: `tracks.*`) |
| SQL Server | Supported (schema: `tracks.*`) |

## Module Lifecycle

The `TracksModule` class implements `IModuleLifecycle`:

| Phase          | Action                                                                     |
| -------------- | -------------------------------------------------------------------------- |
| **Initialize** | Resolve `IEventBus`, subscribe event handlers for product/work-item/sprint events |
| **Start**      | Set running state, start due date reminder background service              |
| **Stop**       | Unsubscribe event handlers, stop background services                       |
| **Dispose**    | Release resources                                                          |

## Enums

The current enums live with the domain model (work-item type, status, priority, sprint state, poker
state, activity type, dependency type). See `src/Modules/Tracks/DotNetCloud.Modules.Tracks` and
[`REST_API.md`](REST_API.md) for current values; the pre-2.0 `BoardMemberRole`/`CardPriority` table
has been removed.

## gRPC Services

`tracks_service.proto` declares **147 RPCs** covering products, work items, swimlanes, sprints and
the supporting collaboration features. The pre-2.0 eleven-RPC board/card surface no longer exists.

## Related Documentation

- [REST API Reference (current)](REST_API.md)
- [Legacy boards/cards API (historical)](API.md)
- [User Guide](../../user/TRACKS.md)
- [User Guide (legacy, in this directory)](USER_GUIDE.md)
- [Chat ↔ Tracks Integration](../CHAT_TRACKS_INTEGRATION.md)

## Test Coverage

| Test Project                       | Tests | Description                                                                                          |
| ---------------------------------- | ----- | ---------------------------------------------------------------------------------------------------- |
| `DotNetCloud.Modules.Tracks.Tests` | 344   | Unit, integration, security, and performance tests for all services, models, events, and controllers |
