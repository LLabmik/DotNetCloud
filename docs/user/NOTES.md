# Notes — User Guide

> **Last Updated:** 2026-08-27

---

## Welcome

DotNetCloud Notes is a Markdown-first note-taking system with folders, tags, version history, cross-module links, and sharing.

---

## Creating & Editing Notes

### Creating a Note

1. Open **Notes** from the left sidebar
2. Click **New Note**
3. Enter a **Title** (required)
4. Write your content in Markdown or plain text
5. Optionally:
   - Select a **Folder** to organize the note
   - Add **Tags** for categorization
   - Toggle **Favorite** for quick access (pin is available in the Android app)
6. Click **Save**

### Editing a Note

1. Click on a note to open it
2. Edit the title or content
3. Click **Save**

Each save creates a new version in the note's history (see Version History below).

### Markdown Support

Notes support Markdown formatting:

- **Bold**: `**text**`
- _Italic_: `*text*`
- ~~Strikethrough~~: `~~text~~`
- Headings: `# H1`, `## H2`, `### H3`
- Lists: `- item` or `1. item`
- Task lists: `- [ ] todo` or `- [x] done`
- Code blocks: triple backticks
- Links: `[text](url)`
- Images: `![alt](url)`
- Tables, blockquotes, and more
- Emoji shortcodes: `:smile:`, `:rocket:`

### Editor Features

The Notes editor provides a split-pane interface with live preview:

- **Toolbar** — formatting buttons for bold, italic, strikethrough, headings, lists, task lists, links, images, code blocks, blockquotes, tables, and horizontal rules
- **Edit mode** — write Markdown in a monospace text editor
- **Split mode** — side-by-side editor and rendered preview (default)
- **Preview mode** — read-only rendered view of the note

All Markdown content is rendered with full sanitization — dangerous HTML like scripts, iframes, and event handlers are automatically stripped for security.

### Deleting a Note

1. Select a note
2. Click **Delete**
3. The note is soft-deleted and can be recovered by an administrator

---

## Folders

Folders provide hierarchical organization for your notes.

### Creating a Folder

1. In the Notes sidebar, click **New Folder**
2. Enter a folder name
3. Click **Save**

The web UI keeps folders flat (one level).

### Moving Notes Between Folders

1. Open the note
2. Use the **Folder** picker at the top of the note (next to the folder icon)
3. The move is applied immediately — no need to enter edit mode or save

Choosing **No folder (unfiled)** takes the note out of its current folder without deleting it.

You can also change the folder while editing a note: pick a different value in the **Folder** dropdown in the editor and click **Save**.

> Notes created while a folder is selected in the sidebar start out in that folder.

### Seeing Which Folder a Note Is In

The sidebar note list tags every filed note with its **folder name in small red text** at the bottom of the card, so you can see where a note lives without opening it. Notes that aren't in a folder show no tag.

If a note was shared with you and it lives in the owner's folder, the tag reads **Shared folder** — folders belong to their owner, so another user's folder names aren't visible to you.

### Deleting a Folder

1. Right-click a folder
2. Click **Delete**
3. Notes in the folder become unfiled (they are not deleted)

### Folder Sorting

Folders are shown in a simple list. Drag-and-drop reordering is not available in the web UI.

---

## Tags

Tags let you categorize notes across folders with free-form labels.

### Adding Tags

1. Open a note
2. In the **Tags** field, enter a comma-separated list of tags
3. Save the note

You can add multiple tags to a single note (e.g., "work", "idea", "todo", "project-alpha").

### Searching by Tag

Use the search bar with tag names to find all notes with specific tags.

---

## Searching Notes

1. Click the **Search** icon in the Notes toolbar
2. Enter keywords to search note titles, content, and tags
3. Results are ranked by relevance and paginated

Search covers:

- Note titles
- Note content (full-text)
- Tag names

---

## Version History

Every time you save a note, a new version is automatically created. This gives you a complete edit history.

### Viewing History

1. Open a note
2. Click **Version History**
3. Browse previous versions with timestamps

### Restoring a Version

1. Open the version history
2. Click **Restore** on the version you want
3. The note's content is replaced with the selected version's content
4. A new version is created (the restore itself is versioned — nothing is lost)

### Optimistic Concurrency

If two users edit the same note simultaneously:

1. The first save succeeds
2. The second save receives a **version conflict** error
3. The second user must reload the note, merge their changes, and save again

This prevents accidental overwrites.

---

## Cross-Module Links

Notes can link to entities in other DotNetCloud modules:

| Link Type       | Links To                         |
| --------------- | -------------------------------- |
| `File`          | A file in the Files module       |
| `CalendarEvent` | An event in the Calendar module  |
| `Contact`       | A contact in the Contacts module |
| `Note`          | Another note                     |

### Viewing Links

Cross-module links are displayed on the note. The web UI renders existing links but does not expose
an **Add Link** control; links are created through the API.

---

## Sharing Notes

You can share individual notes with other users. Note sharing is user-scoped only (team sharing is not available for notes).

### Sharing a Note

1. Open the note
2. Click **Share**
3. Search for the user
4. Choose a permission level:
   - **Read Only** — can view the note
   - **Read/Write** — can view and edit the note
5. Click **Share**

### Removing a Share

1. Open the note's share panel
2. Click **Remove** next to the share

### Important Notes About Sharing

- Only the note owner can manage shares and delete the note
- Folder-level sharing is not supported — each note must be shared individually
- Shared notes appear in the recipient's note list alongside their own notes

---

## Importing Notes

### Import from JSON

DotNetCloud accepts a JSON manifest format for bulk note imports:

```json
[
  {
    "title": "Meeting Notes",
    "content": "# Project Kickoff\n\nDiscussed timeline and milestones.",
    "folder": "Work",
    "tags": ["meeting", "project"]
  },
  {
    "title": "Shopping List",
    "content": "- Milk\n- Bread\n- Eggs",
    "folder": "Personal",
    "tags": ["list"]
  }
]
```

### Import

Notes import (JSON manifest or Markdown) is available through the API, but the web UI does not expose
an **Import** control yet.

---

## Tips & Best Practices

### Quick Access

- **Favorite** notes you reference frequently
- **Pin** is available in the Android app

### Organization Strategies

- Use **folders** for broad categories (Work, Personal, Projects)
- Use **tags** for cross-cutting themes (urgent, idea, reference)
- Use **links** to connect related notes, files, contacts, and events

### Keyboard Shortcuts

The web notes UI does not define dedicated keyboard shortcuts.

---

## Troubleshooting

### Note Not Saving

- Check for version conflicts — another user may have edited the note
- Reload the note and retry

### Imported Notes Missing Content

- Verify JSON format matches the expected schema
- For Markdown imports, ensure each note starts with an H1 heading
- Check the import report for per-item error details

### Search Not Finding Results

- Search indexes update in near-real-time
- Try searching for partial words or different terms
- Verify the note exists in your owned or shared notes

### Folder Deleted But Notes Still Visible

- This is expected — deleting a folder orphans its notes (moves them to "unfiled")
- Notes are never deleted when their folder is deleted

---

## Related Guides

- [User Documentation](README.md) — all user guides
- [Search](SEARCH.md) — find notes across modules
- [Calendar](CALENDAR.md) — link notes to events
- [Contacts](CONTACTS.md) — link notes to contacts
