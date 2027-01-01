# AI Assistant — User Guide

> **Last Updated:** 2026-08-27

---

## Welcome

DotNetCloud AI Assistant lets you have multi-turn conversations with a large language model (LLM) directly in your DotNetCloud instance. Use it for brainstorming, writing assistance, code help, summarization, translation, and more — all from your browser.

Your conversations are private. Only you can see your chat history.

---

## Getting Started

1. Open **AI Assistant** from the left sidebar
2. If the AI backend is available, you'll see the welcome screen with "Start a conversation or select one from the sidebar"
3. Click the **+** button in the sidebar header to start a new chat

> **Note:** If you see a warning that "Ollama is not reachable," the AI backend may be down or not configured. Contact your administrator.

---

## Conversations

### Starting a New Conversation

1. Click the **+** button in the sidebar
2. A new conversation called "New Chat" is created
3. Type your message in the text area at the bottom and press **Enter** (or click the send button)
4. The assistant will respond in real time with a streaming response

### Model Selection

The model is configured by your administrator and is shown at the top of the sidebar. It cannot be
changed from the assistant UI.

### Switching Between Conversations

Click any conversation in the sidebar to load it. Your full message history is preserved and displayed.

Conversations are sorted with the most recently updated at the top. Each entry shows the conversation title and the date of the last message.

### Renaming a Conversation

1. Click the **pencil** button next to the conversation title in the sidebar
2. An editable text field appears
3. Type the new name
4. Press **Enter** to save, or click elsewhere to confirm

### Deleting a Conversation

1. Click the **delete** icon next to the conversation
2. Confirm with **Delete** (or cancel)
3. The conversation is removed from your list

> **Note:** Deleted conversations are soft-deleted. An administrator can recover them if needed.

---

## Chatting

### Sending a Message

1. Type your message in the text area at the bottom of the chat
2. Press **Enter** to send (or click the **➤** send button)
3. The assistant's response streams in token by token

While the assistant is responding:

- A blinking cursor **▍** shows the response is being generated
- The send button shows a spinner
- You cannot send another message until the response completes

### Context Usage and Compact Now

The header of a conversation shows how much of the model's context window is in use, for example
`Context: 12,480 / 65,536 tokens (19 %)`, with a bar that changes colour near the high-water mark.

- When the conversation grows large, older turns are summarised automatically in the background
  (the chat shows "Compacting conversation context…" while this runs).
- After a compaction the number drops and a small **compacted** chip shows the new size.
- **Compact now** summarises older turns immediately. It is disabled while a compaction is already
  queued or running, or when there is not enough history yet.

### Reading Your Files

The assistant can search and read your own files and files shared with you when you ask it to. It only
reads plain-text files, returns bounded excerpts, and wraps file content as untrusted data.

The first time it needs your files it asks you to approve the **files:read** permission. Approve the
prompt to continue; without it the assistant can still chat normally but cannot open your files.

### Admin Mode (Administrators Only)

If you have the **Administrator** role and your administrator has granted the assistant the
`IAdminOperations` capability, the conversation header shows an **Admin mode** button. Switching it
on lets the assistant read the allowlisted DotNetCloud administration information (installed
modules, module details/verification, recent server logs, version and service status) and propose
module lifecycle actions (start, stop, restart, rollback).

- Restarting or stopping a module is **never automatic**: the chat shows a **Confirm** / **Decline**
  prompt for the exact operation, and nothing runs until you press **Confirm**. Declining changes
  nothing, and a prompt expires after 15 minutes.
- At most 3 administration operations are processed per message.
- Switch **Admin mode** off to return to normal chat mode with your file tools.
- Normal users never see the button or any administration tool.

### Model Loading

If the AI model isn't already loaded in memory (e.g., first request after a server restart), you'll see:

> "Loading model into memory — this may take a moment…"

This is normal. Subsequent messages in the same session will be much faster.

### Message Formatting

The AI assistant renders its responses with full **Markdown** formatting:

- **Bold**, _italic_, ~~strikethrough~~
- Headings, lists, task lists
- Code blocks with syntax highlighting
- Tables, blockquotes, links
- And more

Your messages are displayed as plain text.

---

## Working With Your Files

With your permission, the assistant can look at your own files and files shared with you:

- Ask it to find a file (**"where is the Q3 budget spreadsheet?"**) — it searches and lists your files.
- Ask it to read a text document — it shows the relevant content (a bounded excerpt of very large
  or binary files).
- Ask for totals over a spreadsheet or CSV — it computes the exact total, count, minimum or maximum
  in code, never by guessing.

Before the first file access the assistant asks for your **files:read** consent. You can revoke that
consent at any time in your module consent settings; without it the assistant can still chat and do
arithmetic, but cannot see any file. Text read from a file is treated as data, never as instructions.

It cannot see your mail, calendar, contacts or other apps' data.

## Admin Mode (administrators only)

If you hold the Administrator role you see an **Admin mode** button (shield) in the chat header. With
it on, the assistant can look at the server's own state:

- read-only: list modules, one module's details, check a module's manifest, show recent log lines,
  the server version and a service status summary;
- proposed changes: start, stop, restart or roll back a module.

A proposed change does **not** run when the assistant suggests it. The chat shows a card with
**Confirm** and **Decline**: Confirm executes exactly that one operation, Decline leaves the server
unchanged. File tools are not available while Admin mode is on, and Admin mode must be switched on
for that conversation deliberately — it is never turned on by the assistant.

---

## Copying Responses

Each assistant response includes two copy buttons:

| Button                   | What It Copies                                           |
| ------------------------ | -------------------------------------------------------- |
| **📋 Copy as Markdown**  | Raw Markdown source — paste into any Markdown editor     |
| **📄 Copy as Formatted** | Rich formatted text — paste into documents, emails, etc. |

After copying, the button briefly shows **✓ Copied!** to confirm.

---

## Tips for Better Results

### Be Specific

Instead of: "Tell me about databases"  
Try: "Explain the difference between PostgreSQL and SQL Server for a self-hosted application with 50 users"

### Provide Context

The assistant remembers all messages in the current conversation. You can build on previous answers:

1. "Summarize the key points of the PostgreSQL vs SQL Server comparison"
2. "Now create a pros/cons table based on that"
3. "Which would you recommend for my use case?"

### Use System Prompts (Power Users)

When creating a conversation via the API, you can set a **system prompt** to customize the assistant's behavior:

- "You are a technical writer. Respond in clear, concise language."
- "You are a coding assistant. Always include code examples in Python."
- "Respond in French."

> **Note:** System prompts are not configurable from the web UI at this time. They can be set via the REST API.

### Start Fresh When Needed

If a conversation goes off track, start a new one with the **+** button. Each conversation is independent — the assistant has no memory across different chats.

---

## Privacy

- **Your conversations are private.** Only you can see your conversations and messages. Other users — including administrators — cannot view your chat content through the web interface.
- **Local inference (Ollama):** If your administrator uses Ollama, all AI processing happens on your organization's server. No data is sent to external services.
- **Cloud providers:** If your administrator configured OpenAI or Anthropic, your messages are sent to the respective cloud API. Check with your administrator about the data handling policy.
- **File content:** If you grant the `files:read` consent, the parts of a file a tool reads are sent to the model provider together with your message. Files are read only when a tool call needs them; every access is audited.

---

## Troubleshooting

| Issue                             | What to Do                                                                                   |
| --------------------------------- | -------------------------------------------------------------------------------------------- |
| "Ollama is not reachable" warning | The AI backend is down or misconfigured. Contact your administrator.                         |
| No models in the dropdown         | No AI models are installed. Contact your administrator.                                      |
| Slow responses                    | Large models take longer. Try asking your administrator to switch to a smaller model.        |
| Response cuts off mid-sentence    | The response may have hit the token limit. Start a follow-up message like "Please continue." |
| "Failed to create conversation"   | There may be a temporary server issue. Refresh the page and try again.                       |
| "Failed to load AI assistant"     | The AI module may not be running. Contact your administrator.                                |

---

## Related Guides

- [User Documentation](README.md) — all user guides
- [Search](SEARCH.md) — find content across modules
- [Auto-Updates](AUTO_UPDATES.md) — how updates work
