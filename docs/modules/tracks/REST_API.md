# Tracks Module — REST API Reference (v2)

> **Current for:** Tracks `2.0.2` (module manifest), Core `0.7.5`.
>
> This is the authoritative reference for the current Tracks API. It supersedes the legacy
> boards/cards reference in [`API.md`](API.md), which documents the pre-2.0 model and is kept only
> as a historical record.

---

## Model

Tracks v2 is organised as:

```
Organization
└── Product
    ├── Swimlanes            (status lanes; ordered, with transitions)
    ├── Members / Labels     (product-scoped)
    ├── Goals / Milestones
    ├── Custom fields / Views
    ├── Automation / Recurring rules
    └── Work items
        └── Epic → Feature → Item → sub-items
```

- **Swimlanes** are the board columns (statuses). `PUT api/v1/swimlanes/reorder` reorders them.
- **Sprints are epic-scoped** (`workitems/{epicId}/sprints`), not board-scoped.
- **Work items** have a product-scoped number, addressable via
  `GET api/v1/workitems/by-number/{productId}/{itemNumber}`.
- Some internal identifiers retain the word *card* (for example the `CardNotFound` error code) for
  compatibility; the HTTP routes use `workitems`.

## Conventions

| Item | Value |
| --- | --- |
| Base route (module host) | `/api/v1` |
| Core proxy prefix | `/apps/dotnetcloud.tracks` |
| Authentication | Core-minted user assertion; the module-wide filter rejects anonymous calls |
| Success envelope | `{ "success": true, "data": ... }` |
| Error envelope | `{ "success": false, "error": { "code": "...", "message": "..." } }` |
| Timestamps | ISO 8601 UTC |

The module also exposes `GET /api/info` as a version probe.

---

## Identity and organisations

| Method | Route | Description |
| --- | --- | --- |
| `GET` | `api/v1/me` | Current user claims |
| `GET` | `api/v1/organizations` | Organisations visible to the caller |
| `GET` | `api/v1/organizations/{orgId}/palette` | Command-palette entries |
| `GET` | `api/v1/users/search` | Search users |
| `POST` | `api/v1/users/display-names` | Resolve display names for a batch of user IDs |

---

## Products

| Method | Route | Description |
| --- | --- | --- |
| `GET` | `api/v1/organizations/{orgId}/products` | List products |
| `POST` | `api/v1/organizations/{orgId}/products` | Create a product |
| `GET` | `api/v1/products/{productId}` | Get a product |
| `PUT` | `api/v1/products/{productId}` | Update a product |
| `DELETE` | `api/v1/products/{productId}` | Soft-delete a product |
| `GET` | `api/v1/organizations/{orgId}/products/deleted` | List deleted products |
| `POST` | `api/v1/products/{productId}/restore` | Restore a product |
| `DELETE` | `api/v1/products/{productId}/permanent` | Permanently delete a product |
| `GET`/`POST` | `api/v1/products/{productId}/members` | List / add members |
| `DELETE` | `api/v1/products/{productId}/members/{userId}` | Remove a member |
| `PUT` | `api/v1/products/{productId}/members/{userId}/role` | Change a member's role |
| `GET`/`POST` | `api/v1/products/{productId}/labels` | List / create labels |
| `PUT`/`DELETE` | `api/v1/products/{productId}/labels/{labelId}` | Update / delete a label |

### Templates

| Method | Route | Description |
| --- | --- | --- |
| `GET` | `api/v1/product-templates` | List product templates |
| `GET` | `api/v1/product-templates/{templateId}` | Get a product template |
| `POST` | `api/v1/product-templates/{templateId}/create-product` | Create a product from a template |
| `POST` | `api/v1/products/{productId}/save-as-template` | Save a product as a template |
| `GET` | `api/v1/products/{productId}/item-templates` | List item templates |
| `POST` | `api/v1/item-templates/{templateId}/create-item` | Create an item from a template |

---

## Swimlanes

| Method | Route | Description |
| --- | --- | --- |
| `GET`/`POST` | `api/v1/products/{productId}/swimlanes` | List / create swimlanes |
| `GET`/`POST` | `api/v1/workitems/{workItemId}/swimlanes` | List / add swimlanes for an item |
| `PUT`/`DELETE` | `api/v1/swimlanes/{swimlaneId}` | Update / delete a swimlane |
| `PUT` | `api/v1/swimlanes/reorder` | Reorder swimlanes |
| `GET`/`PUT` | `api/v1/products/{productId}/swimlane-transitions` | Read / replace transition rules |
| `GET` | `api/v1/swimlanes/{swimlaneId}/allowed-targets` | Allowed target lanes |

---

## Work items

| Method | Route | Description |
| --- | --- | --- |
| `GET` | `api/v1/swimlanes/{swimlaneId}/items` | List items in a lane |
| `POST` | `api/v1/swimlanes/{swimlaneId}/epics` | Create an epic |
| `POST` | `api/v1/swimlanes/{swimlaneId}/features` | Create a feature |
| `POST` | `api/v1/swimlanes/{swimlaneId}/items` | Create an item |
| `POST` | `api/v1/workitems/{parentId}/subitems` | Create a sub-item |
| `GET` | `api/v1/workitems/{workItemId}` | Get a work item |
| `GET` | `api/v1/workitems/by-number/{productId}/{itemNumber}` | Get by product number |
| `PUT` | `api/v1/workitems/{workItemId}` | Update a work item |
| `DELETE` | `api/v1/workitems/{workItemId}` | Soft-delete |
| `GET` | `api/v1/products/{productId}/work-items/deleted` | List deleted items |
| `POST` | `api/v1/workitems/{workItemId}/restore` | Restore |
| `DELETE` | `api/v1/workitems/{workItemId}/permanent` | Permanently delete |
| `DELETE` | `api/v1/products/{productId}/work-items/trash` | Empty the trash |
| `PUT` | `api/v1/workitems/{workItemId}/move` | Move to another lane/parent |
| `GET` | `api/v1/workitems/{workItemId}/children` | Child items |
| `GET`/`POST` | `api/v1/workitems/{workItemId}/assignments` | List / add assignees |
| `DELETE` | `api/v1/workitems/{workItemId}/assignments/{userId}` | Unassign |
| `POST`/`DELETE` | `api/v1/workitems/{workItemId}/labels/{labelId}` | Add / remove a label |
| `GET` | `api/v1/workitems/{workItemId}/watchers` | List watchers |
| `POST`/`DELETE` | `api/v1/workitems/{workItemId}/watch` | Watch / unwatch |
| `GET` | `api/v1/products/{productId}/work-items` | List, filter and sort |
| `POST` | `api/v1/products/{productId}/work-items/bulk` | Bulk operation |
| `GET` | `api/v1/products/{productId}/work-items/export` | Export CSV |
| `POST` | `api/v1/products/{productId}/work-items/import` | Import CSV |

---

## Sprints (epic-scoped)

| Method | Route | Description |
| --- | --- | --- |
| `GET`/`POST` | `api/v1/workitems/{epicId}/sprints` | List / create sprints |
| `GET`/`PUT`/`DELETE` | `api/v1/sprints/{sprintId}` | Get / update / delete |
| `POST` | `api/v1/sprints/{sprintId}/start` | Start a sprint |
| `POST` | `api/v1/sprints/{sprintId}/complete` | Complete a sprint |
| `POST`/`DELETE` | `api/v1/sprints/{sprintId}/items/{itemId}` | Add / remove an item |
| `GET` | `api/v1/workitems/{epicId}/backlog` | Epic backlog |
| `GET`/`POST` | `api/v1/workitems/{epicId}/sprint-plan` | Read / write the sprint plan |
| `PUT` | `api/v1/sprints/{sprintId}/adjust` | Adjust scope |

---

## Collaboration

| Area | Routes |
| --- | --- |
| Comments | `GET/POST api/v1/workitems/{id}/comments`, `PUT/DELETE .../comments/{commentId}`, `GET .../comments/deleted`, `POST .../comments/{commentId}/restore`, `DELETE .../comments/{commentId}/permanent` |
| Reactions | `GET/POST api/v1/comments/{commentId}/reactions`, `DELETE .../reactions/{emoji}` |
| Checklists | `GET/POST api/v1/workitems/{itemId}/checklists`, `DELETE .../checklists/{checklistId}`, `POST .../checklists/{checklistId}/items`, `PUT .../items/{checklistItemId}/toggle`, `DELETE .../items/{checklistItemId}` |
| Attachments | `GET/POST api/v1/workitems/{id}/attachments`, `DELETE .../attachments/{attachmentId}` |
| Dependencies | `GET api/v1/workitems/{id}/dependencies`, `GET .../dependents`, `POST .../dependencies`, `DELETE .../dependencies/{dependencyId}` |
| Time entries | `GET/POST api/v1/workitems/{id}/time-entries`, `DELETE .../time-entries/{entryId}`, `POST .../timer/start`, `POST .../timer/stop` |
| Activity | `GET api/v1/products/{productId}/activity`, `GET api/v1/workitems/{workItemId}/activity` |
| Share links | `GET/POST api/v1/work-items/{id}/share-links`, `DELETE api/v1/share-links/{linkId}` |

---

## Planning and analytics

| Area | Routes |
| --- | --- |
| Goals | `GET/POST api/v1/products/{productId}/goals`, `GET/PUT/DELETE api/v1/goals/{goalId}`, `POST/DELETE api/v1/goals/{goalId}/work-items[/{workItemId}]` |
| Milestones | `GET/POST api/v1/products/{productId}/milestones`, `GET/PUT/DELETE api/v1/milestones/{milestoneId}`, `PUT .../status` |
| Planning poker | `POST api/v1/workitems/{epicId}/poker`, `GET api/v1/poker/{sessionId}`, `GET api/v1/review-sessions/{reviewSessionId}/poker`, `POST .../vote`, `.../reveal`, `.../accept`, `GET .../vote-status` |
| Reviews | `POST api/v1/workitems/{epicId}/reviews`, `GET api/v1/reviews/{sessionId}`, `.../participants`, `POST .../join`, `.../leave`, `PUT .../current-item`, `POST .../end` |
| Discussions | `GET/POST api/v1/sprints/{sprintId}/discussions`, `GET/POST api/v1/reviews/{reviewSessionId}/discussions` |
| Analytics | `GET api/v1/products/{productId}/analytics`, `.../velocity`, `.../dashboard`, `.../roadmap`, `.../analytics/capacity`, `GET api/v1/sprints/{sprintId}/report`, `.../burndown`, `.../capacity` |
| Widget | `GET api/v1/widget/upcoming` |

---

## Configuration and governance

| Area | Routes |
| --- | --- |
| Custom fields | `GET/POST api/v1/products/{productId}/custom-fields`, `PUT/DELETE api/v1/custom-fields/{fieldId}`, `PUT .../custom-fields/reorder`, `GET/PUT api/v1/work-items/{id}/custom-field-values`, `PUT .../batch`, `DELETE .../{customFieldId}` |
| Custom views | `GET/POST api/v1/products/{productId}/views`, `PUT/DELETE .../views/{viewId}` |
| Automation rules | `GET/POST api/v1/products/{productId}/automation-rules`, `GET/PUT/DELETE api/v1/automation-rules/{ruleId}` |
| Recurring rules | `GET/POST api/v1/products/{productId}/recurring-rules`, `GET/PUT/DELETE api/v1/recurring-rules/{ruleId}`, `POST api/v1/recurring-rules/process` |
| Webhooks | `GET/POST api/v1/products/{productId}/webhooks`, `PUT/DELETE .../{subscriptionId}`, `POST .../{subscriptionId}/test`, `GET api/v1/webhooks/{subscriptionId}/deliveries` |
| Guests | `GET/POST api/v1/products/{productId}/guests`, `DELETE api/v1/guests/{guestId}`, `POST/DELETE api/v1/guests/{guestId}/work-items/{workItemId}/permissions` |
| Teams | `GET/POST api/v1/teams`, `GET/PUT/DELETE api/v1/teams/{teamId}`, `GET/POST .../members`, `DELETE .../members/{userId}`, `PUT .../members/{userId}/role` |

---

## Errors

Controllers return the standard error envelope:

```json
{
  "success": false,
  "error": {
    "code": "CardNotFound",
    "message": "Work item not found."
  }
}
```

Common codes include `CardNotFound` (work item not found), `ConcurrencyConflict`,
`DependencyCycleDetected`, `ChecklistNotFound`, `InvalidOperation` and `BadRequest`. The exact
constants live in the module's `ErrorCodes` class.

---

## Related

- [Tracks module overview](README.md)
- [Tracks user guide](USER_GUIDE.md)
- [Legacy boards/cards reference (historical)](API.md)
