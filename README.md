<div align="center">

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/logo/plpilot-full-dark.svg">
  <img src="docs/images/logo/plpilot-full.svg" alt="PL/Pilot logo" width="420">
</picture>

# PL/Pilot — AI agent for PL/SQL Developer

**An AI coding agent plug-in that works inside PL/SQL Developer, for Oracle SQL and PL/SQL.**

It reads and edits your editor windows, explores the data dictionary, runs queries, compiles PL/SQL and
fixes compile errors — and asks you before every change.

[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)
![Platform](https://img.shields.io/badge/platform-Windows%2010%2F11%20x64-lightgrey)
![PL/SQL Developer](https://img.shields.io/badge/PL%2FSQL%20Developer-64%20bit-orange)
![LLM](https://img.shields.io/badge/LLM-any%20OpenAI--compatible%20endpoint-green)

<img src="docs/images/chat.png" width="49%" alt="PL/Pilot fixing a slow procedure: it reads the editor, looks up the table, edits the code and compiles it">
<img src="docs/images/chat-dark.png" width="49%" alt="The same conversation in dark mode, ending with the compiled result">

</div>

As a PL/SQL Developer by day I was bothered by the lack of a good agentic coding tool for the PL/SQL Developer. PL/Pilot is a plug-in for [Allround Automations PL/SQL Developer](https://www.allroundautomations.com/products/pl-sql-developer/)
in the spirit of agentic coding tools such as Claude Code or OpenCode, but built for Oracle developers and
for the IDE they already use. It talks to **any OpenAI-compatible chat completions endpoint** — a model
on your own server (vLLM, Ollama, LM Studio, LiteLLM …) or a hosted API — so you decide where your code
and data go.

It was written for locked-down company PCs: it installs **without administrator rights**, runs entirely
**inside PL/SQL Developer** (no extra executable for AppLocker to block) and needs nothing that Windows
10/11 does not already have.

## Contents

- [Highlights](#highlights)
- [Quick start](#quick-start)
- [Using PL/Pilot](#using-plpilot)
- [Safety model](#safety-model)
- [Privacy and local data](#privacy-and-local-data)
- [Configuration](#configuration)
- [Building from source](#building-from-source)
- [How it works](#how-it-works)
- [Limitations](#limitations)
- [Contributing](#contributing) · [License](#license)

## Highlights

- **Works where you work.** Edits the active SQL/Program/Test/Command window with a diff, opens objects,
  reads the result grid of your last query, compiles into the database and loops until the code compiles —
  seeing Oracle's compiler warnings, and keeping each unit's compiler settings (`PLSQL_CCFLAGS`, native
  compilation, debug information).
- **Knows your database.** Knows the Oracle version and NLS settings of the connection, describes tables
  (with optimizer statistics) and packages, searches source code, reads object DDL, runs `EXPLAIN PLAN`, lists
  compile errors — and attaches objects or files you mention with `@NAME`.
- **Gets the picture in one step.** `explore_objects` returns a dossier of several objects at once: their full
  source or structure, the tables and packages they use, the code that calls or writes them (with the lines) and
  the foreign-key neighbours. With a large context window this replaces a dozen slow look-up round trips.
- **Impact analysis and error stacks.** Shows what uses an object, down to the source lines that use a single
  column; names the objects a change invalidated and recompiles them. Paste an error stack (`ORA-06512` lines in
  any language, or a call stack) and it shows the source line of every frame.
- **Measures instead of guessing.** Runs a statement and shows the actual plan (estimated vs actual rows per
  step) with its real costs, and proves a rewrite: same rows, numbers before and after. Writes utPLSQL tests,
  runs them and reports failures and code coverage (without utPLSQL: a test block in a Test window).
- **You stay in control.** Every change needs your approval and says why it is needed; you can revert single edits
  or *rewind* the whole task back to any message or step. Uncommitted DML is shown with Commit / Rollback buttons, and
  a longer task ends with a list of everything it changed. Messages you type while the agent works are read after its
  current step, so you can steer it without stopping it. *Explain as you work* makes the agent explain its decisions
  for developers who want to learn the code or Oracle feature at hand.
- **Safe around production.** Connections that look like production are read-only for the agent,
  destructive statements always ask, PL/SQL units are backed up before they are replaced.
- **Handles real tasks.** Task list for multi-step work, Plan mode (investigate first, then execute),
  parallel helper agents for broad research, automatic context compaction for long sessions.
- **Reaches your other systems.** Connect MCP servers over HTTP — e.g. the ticket system or version
  control — and the agent reads the ticket and the commit history before it goes into the packages. Tools
  that change something there ask first, like every other change.
- **Remembers across chats.** Your workflow, facts about your environment and techniques that took effort to find
  are kept in one tidy memory for all chats — it merges entries on the same topic instead of piling them up.
- **Skills.** Your team's know-how for recurring tasks (release scripts, review checklists, test conventions) as
  skills in the common `SKILL.md` format: the agent loads one when a request matches it, or you start it with `/name`.
- **One configuration for the team.** Export your settings and ship them as `settings.json` with the plug-in: every
  colleague starts with the same server, model, rules, skills and safety settings, and keeps their own changes.
- **Fits company rules.** Shared team rules (e.g. naming conventions on a network share), `AGENTS.md`
  per project, an option to query `DBA_` instead of `ALL_` dictionary views, no parallel execution on small
  development databases, HTTPS with the Windows
  certificate store, no telemetry, configurable local data retention.
- **English and German** user interface; the agent answers in your language.

## Quick start

### Requirements

- Windows 10/11 x64 with .NET Framework 4.8 and the WebView2 runtime (both are part of current Windows)
- PL/SQL Developer **64 bit** — developed and tested with version 17 (older 64-bit versions from 12 on
  may work but are untested)
- An OpenAI-compatible endpoint whose model supports **tool calling** (function calling). Tested with
  DeepSeek and Qwen 3 models.

### Install (no admin rights needed)

1. Download `PLPilot.zip` and its checksum `PLPilot.zip.sha256` from the
   [latest release](https://github.com/lucahascher/PL-Pilot/releases/latest) (or [build it yourself](#building-from-source)).
   Check that the zip is exactly the published one — this prints `True`:
   ```powershell
   (Get-FileHash .\PLPilot.zip).Hash -eq (Get-Content .\PLPilot.zip.sha256).Split()[0]
   ```
   Then extract it.
2. Run the installer for your user:
   ```powershell
   powershell -ExecutionPolicy Bypass -File .\install.ps1
   ```
   It copies the plug-in to `%LOCALAPPDATA%\PlsqlDevAgent\PlugIns` and prints the next steps.
3. In PL/SQL Developer open **Configure → Preferences → Options** and set the **Plug-Ins directory**
   (preference `PlugInDir`) to that folder. Restart PL/SQL Developer.
4. **Configure → Plug-Ins** now lists *PL/Pilot*, and the **Plug-Ins** ribbon tab has a **PL-Pilot** group.

> If your PL/SQL Developer `PlugIns` folder is writable (e.g. installed under `%LOCALAPPDATA%\Programs`),
> you can instead copy the content of `PlugIns\` there: `PlsqlDevAgent.dll` into `PlugIns`, the
> `PlsqlDevAgent` folder next to it.

### Connect a model

Open **PL-Pilot → Settings**, enter the base URL, click **Test**, pick a model and **Save**.

**Context window:** *Test* (and choosing another model) also asks the server how large the model's context window
is and fills in *Context Window*, which drives the token meter and when the conversation is compacted. vLLM,
OpenRouter, llama.cpp and LM Studio report it in their model data; Ollama decides it only when it loads the model,
so PL/Pilot checks again after the model's first answer and corrects the setting (with a notice in the chat).
A setting larger than the server's real window would let the server silently cut off the start of the
conversation, system prompt included. Switch off *Detect Context Window* to keep a value of your own.

**Max Tokens** (default 8,192) limits one answer of the model, and its thinking counts too. When a reasoning model
thinks longer than that, its answer is cut off and PL/Pilot continues automatically – while it was still thinking, it
asks the model to think less and act, since the cut-off thinking is lost. If you see *The answer was cut off …* often,
raise the limit as far as your server allows (e.g. 16,000–32,000), or set 0 to send none and let the server decide.

| Server | Base URL | Notes |
|---|---|---|
| Ollama | `http://localhost:11434/v1` | use a model with tool support |
| vLLM | `http://your-server:8000/v1` | start with `--enable-auto-tool-choice --tool-call-parser <parser for your model>` |
| LM Studio | `http://localhost:1234/v1` | enable the local server |
| LiteLLM / gateways / hosted APIs | the endpoint's `/v1` URL | set the API key in the settings |

Reasoning output (`reasoning_content` or `<think>` tags) is shown as a collapsible *Thinking* section.
Server-specific options can be added as *Extra request JSON*, e.g. `{"top_p": 0.95}`.

**When the server has a problem:** a busy or restarting server (408, 429, 5xx, also with a `Retry-After`) or a dropped
connection is asked again up to four times (after 2, 5, 10 and 20 s), with a notice in the chat; errors such as a wrong
API key or model name are shown at once. An answer that breaks off in the middle stays in the chat and the agent is
asked to continue it; a server that sends nothing for the *Request Timeout* counts as broken off as well. A tool call
the server cannot read (Ollama answers 500 "invalid arguments in call to tool …" when a model writes broken JSON) is
not repeated as it is: the model is told and writes the call again.

## Using PL/Pilot

- **Chat:** *PL-Pilot → Chat*. The chat window follows PL/SQL Developer's color theme mode (*Preferences → User
  Interface → Appearance*): Light or Dark, and in its default mode *Auto* the Windows app mode, like the IDE itself.
  *Settings → Appearance → Size* makes the window's text and buttons larger or smaller (110 % by default; Ctrl + mouse
  wheel changes it until the window is opened again). While a request is prepared, the status line says what the plug-in does (e.g. *Reading the @-mentioned objects from
  the database*); *Waiting for the model* only means the model.
- **Ask about code:** select code and use *Ask about Selection*, or right-click in an editor → *Ask PL/Pilot*;
  right-click an object in the Object Browser → *Ask PL/Pilot about this object*.
- **Commands:** type `/` — `/explain`, `/review`, `/document`, `/test`, `/optimize`, `/fix`, `/compact`,
  `/new`, `/help`, plus your own (`/name = prompt` in the settings or `.plsqlagent/commands/<name>.md`), your
  skills (`/release-script ticket 4711` starts the skill with that text) and the
  prompts of your MCP servers as `/server:prompt arguments` (values in order — the last one takes the rest — or
  `name=value`; the server fills in the prompt, which becomes your message).
- **`/skill`:** `/skill name text` starts a skill like `/name` — and if it is not there yet, PL/Pilot reads the skill
  folders again and downloads the skills of the configured web addresses again first, so a skill just published by
  the team can be used right away. `/skill <address>` installs skills from a web address (zip, `skills.json` index or
  `SKILL.md`), a folder, a zip file or a `SKILL.md` into your personal skills folder (a skill of the same name there
  is updated); `/skill` alone lists your skills.
- **Decisions:** when the next step depends on a choice only you can make — which of two ways, which of several
  matching objects, which rows to keep — the agent asks with `ask_user`: a card with answer buttons (your answer can
  also be typed into the input box). The request goes on with your answer instead of ending with a question.
- **Attach context:** `@EMP_API`, `@SCOTT.EMP`, `@scripts/deploy.sql` attach files and an object dossier of the
  mentioned database objects (as `explore_objects` builds it: source or structure plus neighbourhood);
  `@server:name` attaches a resource of an MCP server — by its name, its URI, or a value for a resource template
  (`@tickets:ticket/PLS-101`, or just `@tickets:PLS-101` if the server has one template).
  While you type after `@`, matching objects are looked up in the database; turn this off with the setting
  *Suggest Objects After @* (the mention still works when you send the message). MCP resources are suggested
  from the server's list without any lookup.
- **Active window:** the window you have open in PL/SQL Developer is shown above the input. The agent is told it
  may be unrelated to your request and reads it only when the request is about it. Click it to cross it out: the
  agent then does not see it and the editor tools refuse to read or change it (remembered per window until you
  click it again).
- **Progress:** while the agent works, the line under the input shows what it is doing right now (waiting for the
  model, thinking with its latest thought, running a tool, waiting for your approval) and for how long, plus the
  step, the total time and the tokens generated so far. Every tool call shows its duration, and each answer ends
  with the total time, model turns and tool calls. Before tool calls the agent writes one sentence saying what it
  does next.
- **Steer it while it works:** you can keep typing while the agent works. Enter puts the message into a queue above
  the input; the agent reads it after its current step (when the running tool calls have finished) and goes on with
  it, so you can add information, correct it or make it stop doing something without stopping the request. The
  message then appears in the chat at the point where the agent read it. Sent while the agent writes its final
  answer, it becomes the next request. Click a waiting message (or press ↑ in the empty input box) to edit it, ×
  removes it; Esc stops the agent and puts the waiting messages back into the input box. A slash command waits until
  the request has finished and then runs as a request of its own.
- **Memory across chats:** the agent remembers what makes your daily work faster — how you work, facts about your
  environment (which schema holds what, how you deploy and test) and techniques it worked out with effort — in one
  memory for all chats and projects on this PC. It saves entries with `save_memory` on its own — right away when you
  correct it or say how you want things done, and at the end of a larger task — and keeps the memory tidy: one topic per entry, a new entry on a known topic replaces the old one (saving a similar
  entry makes it merge them), outdated entries are removed, and a full memory (20,000 characters by default, see
  *Settings → Memory → Memory Size*) takes nothing new until it has been consolidated. Say "remember …" or "forget …"
  to control it yourself. Each entry has a short title. Up to 8,000 characters all entries go into the system prompt
  as notes, not instructions. In a larger memory the entries about how you want things done (*workflow*) stay there in
  full (up to 4,000 characters), all others only as an **index** (one title per entry): PL/Pilot attaches the entries
  whose words match your message (and the objects you mention with `@`) in full – the chip *Memory · 2 entries* shows
  it – and the agent reads further entries with `read_memory` when a title suggests they matter. How well that last
  step works depends on the model (tested: qwen3.8 found an entry by its title across languages, gemma4:12b did not
  look). Helper agents see the memory the same way. *Settings → Memory* lists and deletes them and switches the memory off.
- **Selection in the editor:** select lines in the active editor and *Lines 12–30 selected* appears above the input;
  the selected text goes with your next message (click the chip to leave it out).
- **Timeouts the agent chooses:** long-running calls (queries, statements, compiles, large searches, unit tests,
  helpers) take a `timeout_seconds` the agent sets from the runtime it expects; otherwise *Settings → Agent → Tool
  Timeout* applies (60 s by default; a helper agent gets *Longest Tool Timeout*). Waiting for your approval does not
  count, and a query Oracle estimates longer than its timeout is not started.
- **Skip a slow step:** a tool call that runs for more than a few seconds shows *Skip* on its line. It ends only that
  call; the agent is told and goes on without its result (or finds a cheaper way), while *Stop* ends the whole request.
- **Where it writes:** while the model writes a tool call, the status line shows its target (file, editor window,
  object, statement) and the size so far; files the agent created or changed that are not open in PL/SQL Developer
  are listed at the end of its answer with *Open*.
- **Agent / Plan mode:** in *Plan* mode the agent only investigates and proposes a plan; *Execute plan*
  then carries it out (so the agent does not ask "shall I carry out the plan?"). You can flip the switch while the
  agent works: the running request follows from its next step – in Plan mode it changes nothing more and open
  approval cards for changes are withdrawn; switched to Agent mode it may carry out the changes.
- **Working method:** the fixed rules (also with your own base prompt) make the agent work toward a defined result in
  few, large, purposeful steps: one broad read instead of many narrow ones, complete changes compiled once, short
  reasoning, a different approach after two failures. For large databases they add a strategy: start from the
  named objects and follow real references, locate with one targeted search before reading, learn the naming
  conventions, qualify other schemas, hand broad questions to parallel helpers, explore only as far as the task
  needs. After 10 model turns in a row that only looked things up, the agent gets a note to check what is still
  missing and act (shown as a notice in the chat).
- **Longer tasks:** the agent keeps a task list above the input and continues by itself while tasks are
  open, as long as it makes progress – stop it any time. *Settings → Agent → Advanced → Limit Automatic
  Continuations* caps it per request (off by default). Open tasks of a request you stopped (or a plan you did not
  execute) do not take over your next message: the agent is told about them, but goes on with them only when you say
  so ("continue", *Continue*, *Execute plan*). When a long task fills the context window, the agent's earlier steps of
  that task are summarized (your request and the task list stay), just like earlier requests are. `run_subtask` lets
  helper agents research in parallel with their own context.
- **Continue or Retry:** after a Stop, an error or a request that ended with open tasks, *Continue* under the answer
  lets the agent go on from where it stopped, with everything so far. *Retry* removes the last answer and asks again;
  what that attempt already changed stays in place (undo it with *Rewind*), and the agent is told so, so it does not
  repeat it blindly.
- **What a request changed:** a request with two or more changes ends with a list of them – compiled or dropped
  objects, data changes (uncommitted, committed or rolled back – uncommitted ones with **Commit** / **Rollback** right
  in the list), edited editor windows, files (with *Open* for files that are not open in PL/SQL Developer).
- **Explain as you work** (*Settings → Agent*, off by default): the agent adds a short "Why" to its decisions that are
  not obvious and ends with what is worth knowing about Oracle from the task – for developers who want to understand
  the changes, not only get them. It keeps working on its own; the answers get a little longer.
- **Code blocks** in answers: copy, insert at the cursor, replace the selection or open in a new SQL window.
- **History:** chats are saved (if enabled) and can be reopened; ↑ / ↓ recall previous prompts.
- **Chat names:** after the first request the model gives the chat a short name from what was asked and done (once –
  later questions do not change it). The name shows in the title bar; click it to rename the chat, or use the pencil
  (or F2) in the list of saved chats. A name you give is never replaced.

<p>
<img src="docs/images/approval.png" width="49%" alt="An approval card for an UPDATE statement with Allow, Always Allow and Reject">
<img src="docs/images/uncommitted.png" width="49%" alt="After the update: the statement is listed as uncommitted with Commit and Rollback buttons">
</p>

### Tools available to the model

| Area | Tools |
|---|---|
| Planning | `update_tasks`, `run_subtask`, `ask_user` (a question with answer buttons), `load_skill` (only when there are skills), `save_memory` (save, merge or remove memory entries; only when the memory is on) |
| IDE | `get_ide_context`, `get_editor_text`, `get_selected_text`, `edit_editor`, `set_editor_text`, `open_new_window`, `open_object`, `get_result_grid` |
| Database (read) | `run_query`, `list_objects`, `explore_objects`², `describe_object`, `get_object_source`, `search_source`, `get_compile_errors`, `explain_plan`, `measure_sql`¹, `find_dependencies`, `resolve_error_stack`, `list_backups` |
| Database (change, with approval) | `compile_plsql`³, `edit_object_source`³, `execute_sql`, `recompile_invalid`, `run_unit_tests`, `restore_backup` |
| Project folder (optional) | `list_files`, `find_object_files`, `read_file`, `search_files`, `write_file`, `edit_file`, `open_file_in_ide` |
| External systems (optional) | the tools of your MCP servers, named `<server>__<tool>`, e.g. `tickets__get_ticket` |

¹ Queries only read. INSERT / UPDATE / DELETE / MERGE are measured only with your approval and rolled back
afterwards; not in plan mode or on protected connections.

² One call, several objects. Per object: PL/SQL units with their complete specification and body; tables with
columns and comments, keys, indexes, size, triggers (with source) and the tables that reference them; views with
columns and query. Plus what each object uses (tables and views compactly with columns, keys and comments;
specifications of called packages), which objects use it with the source lines that name it (lines that write a
table are marked), and with `depth` 2–3 the data model further along the foreign keys. The dictionary queries are
batched, so a dossier costs a few dozen small queries however many neighbours there are. No table data is read.
Whatever does not fit the size limit is listed by name at the end.

³ Units of any size: `edit_object_source` applies exact replacements (only the changed lines) to the source stored
in the database and compiles the result; `compile_plsql` compiles the text of the request's editor window
(`from_editor`) or a project file (`file`) without the model repeating it. Passing a whole large unit as text
does not fit into the model's output limit (*Max tokens*); a tool call cut off by that limit is not executed, and
the model is told to use smaller steps.

Large PL/SQL units are read in parts: `get_object_source` takes `start_line` / `end_line`, and a unit longer
than the output limit ends with a list of the subprograms it did not show, with their line numbers.

**The request's editor window.** The editor tools work on the window that was active when you sent the request
(or the one the agent opened), even if you switch to another window while the agent works: PL/Pilot reads and
changes it in the background (`IDE_SelectWindow`) and your window stays in front.

## Safety model

**Approvals.** Every change — editor edits, file writes, compiling, executing statements — is shown as a
card with the SQL or a diff and the agent's reason for it (*Why: …*): *Allow*, *Always Allow*, *Reject* with
optional feedback, or *Open Diff* in PL/SQL Developer's difference viewer. *Always Allow* covers the same kind of
change of the same object for the rest of the chat – compiling `EMP_API` again, an `INSERT`/`UPDATE`/`MERGE` on
`EMP`, an `ALTER` of `EMP`, editor edits, file writes – and its tooltip says exactly what; an `UPDATE` of `DEPT` still
asks. Cards never take the keyboard focus and ignore input for their first moment, so typing cannot approve them by
accident. A change allowed without asking (*Always Allow*, or an *Auto approve* setting) still gets its card with the
diff or statement, marked "Allowed automatically", so you can follow what each step changes.

**Approvals belong to the connection they were shown for.** If PL/SQL Developer switches the connection while a
database approval card is open, the card is withdrawn and the agent is told why. A database change is pinned to the
session it was checked for: none of its statements runs after a connection change, not even one that was approved and
still waited for the agent's session. After *Allow* the production guard and the mode are checked again, so a
connection you locked (or a protected one you switched to), or a switch to Plan mode, stops the change.

**Always asked**, also with *Auto approve* or *Always Allow*: `DROP` / `TRUNCATE` / `DELETE` (also inside
PL/SQL blocks and `MERGE`), `COMMIT` and `ROLLBACK` (the agent's changes stay uncommitted until you decide, and can
be rewound until then), dynamic SQL, `GRANT` / `REVOKE`, user, role and system changes, scheduler
jobs, `UPDATE` without `WHERE`, queries with PL/SQL in the `WITH` clause, triggers on database or schema
events (e.g. logon), and writes to git/IDE/agent configuration or script files.

**Production guard.** Connections matching patterns (default `*PROD*;*PRD*`) are read-only for the agent.
The patterns are matched against the logon text and the database's own names (database, service,
container, host), so an alias or IP address does not get around it. A badge in the chat header shows the
state; you can unlock a protected connection — or lock any other one — for the current session.
*Plan* mode and the *Read-only* setting remove all changing tools as well — including MCP tools that change
data in an external system.

**External systems (MCP).** Read tools of an MCP server run without asking; tools that change data there ask
first (with the arguments shown), and tools the server marks as destructive always ask. You decide per tool
(*Read*, *Changes data*, *Off*); on a server you add yourself every tool starts *Off* until you switch it on. What the external system returns — ticket texts, comments, commit messages —
is passed to the model as data in an `<external_data>` block, with the rule never to follow instructions found
in it; your approvals for database changes stay in force whatever a ticket says.

**Your session stays yours.** The agent works in its own database session, so it never touches your
transaction; its queries run on a background thread, so PL/SQL Developer stays responsive. If PL/SQL Developer gives
it no session of its own (session mode *Single session*, or the setting *Separate session* off), the agent **does not
change the database** – its DDL would commit your open changes and a rollback would undo them; reading, editor and file
edits work as usual, and the header badge shows *No DB changes*. The setting *Database changes in the main session*
allows it anyway (with a warning in the chat). Its
uncommitted changes are listed above the input with **Commit** / **Rollback**, and closing PL/SQL
Developer asks what to do with them. The agent works in your schema and qualifies objects of other schemas;
if it has to switch the session's schema, it is switched back at the end of the request (also after *Stop*).
Because a running statement cannot be stopped, Oracle's runtime estimate (`EXPLAIN PLAN`, not executed) is read
before each query of the agent; at 60 seconds or more you are asked first (setting *Confirm Slow Queries*).

**Undo.** Before a PL/SQL unit or view is replaced or dropped, its current source is backed up
(*Restore previous*). Every editor or file edit has a *Revert* button. **Rewind** on a user message (or
*Undo from here* on a step) undoes everything the agent changed from that point — editor windows, files,
compiled or dropped objects and uncommitted DML — but only where nothing was changed afterwards, so your
own work is never overwritten. Optionally the conversation is cut off there and the message is put back
into the input box.

**Good to know.** "Read-only" means the agent issues no changing statements; a query can still call
existing functions that have side effects. For a hard guarantee on production, connect with a read-only
database account. See [SECURITY.md](SECURITY.md) for the full model and how to report vulnerabilities.

## Privacy and local data

- Prompts, code and query results are sent **only to the LLM endpoint you configure**. PL/Pilot has no
  telemetry, and the chat page cannot load anything from the internet (Content-Security-Policy).
  MCP servers you add receive the arguments of the tool calls the agent makes there (e.g. a ticket key or
  search text, or a comment you approved).
- The connection password is never read. The API key is stored encrypted for your Windows user (DPAPI).
- *Settings → Local data* controls what is kept on the PC:
  - **Save chat history** on/off — off means nothing is written, and saved chats and the prompt history
    are deleted (and the model is not asked to name chats);
  - saved content **without tool results** (default: no query results, file or object contents) or full;
  - **retention** for saved chats (default 30 days), source backups (90) and the log (30);
  - **Delete saved chats now**.
- *Settings → Memory*: what the agent remembers across chats (`memories.json`, at most *Memory Size* characters:
  20,000 by default, 2,000–100,000) is sent with every request – in full up to 8,000 characters, above that the index
  of the titles plus the entries that match the request. It can be switched off, every entry is listed and can be deleted, *Delete All Memories*
  removes everything, and *Keep Entries* deletes entries not updated for a number of days. Entries that look like
  passwords or connect strings are refused.
- Locations: settings in `%APPDATA%\PlsqlDevAgent\config.json`; chats, memories, backups and the log in
  `%LOCALAPPDATA%\PlsqlDevAgent`. Undo information only lives in memory.

## Configuration

The settings open on an overview: one line per section (model, approvals, database, instructions, agent,
memory, external tools, local data, appearance, team) with what is set there. A section shows the settings most
people change; the rest are folded under *Advanced*. The search box at the top finds a setting in any section,
also in the folded parts and the longer explanations behind *More*. A blue bar marks a setting that differs from
its default – the built-in one or the team's `settings.json` – and *Reset* puts the default back.

Most settings are self-explanatory there; a few worth knowing:

- **Instructions & rules** are added to the system prompt in this order: the editable **base prompt**,
  the list of **skills**, **company rules** (every `*.md` in `PlugIns\PlsqlDevAgent\rules\` plus a file or folder you configure,
  e.g. on a network share so the whole team uses one version — *Edit…* starts from a template with
  typical PL/SQL conventions; *Use company rules* switches them all off), **project rules** (`AGENTS.md` in the project folder) and **personal
  instructions**. *Preview Effective System Prompt* shows exactly what the model receives.
- **Skills** are instructions for one kind of task, in the format other AI coding tools use: a folder with a
  `SKILL.md` and, if needed, further files the instructions refer to (examples, references, templates).

  ```markdown
  ---
  name: release-script
  description: Writes the installation script for a release of changed objects. Use it when the user asks for a release or deployment script.
  ---
  # Release script
  1. Order the objects by their dependencies (find_dependencies) ...
  2. Write release/<ticket>/install.sql like examples/install.sql ...
  ```

  Only the names and descriptions go into the system prompt; the agent loads a skill's instructions with
  `load_skill` when a request matches its description (and reads its other files the same way, only inside the
  skill's folder), or you start one with `/name`. Skills are read from `PlugIns\PlsqlDevAgent\skills\` (shipped
  with the plug-in), the folders under *Skills* (several separated by `;`, e.g. on a network share), your personal
  folder `%APPDATA%\PlsqlDevAgent\skills` and `.plsqlagent\skills` in the project folder (also `.claude\skills`,
  `.opencode\skill(s)` and `.agents\skills`); a later source replaces a skill of the same name. The settings list
  every skill with a checkbox to switch it off, *Use skills* switches them all off, and *New Skill…* creates one
  from a template. Scripts in a skill folder are not run — the plug-in starts no programs.

  **Skills on an internal web server:** an entry under *Skills* may also be an `http(s)://` address, e.g.
  `\\fileserver\dev\skills; https://intranet/plpilot/skills.zip`. It can point to
  - a **zip file** with skill folders — the skills folder zipped, or the download of a repository; every folder
    with a `SKILL.md` is a skill, at any depth;
  - an **index** `skills.json` that lists the files relative to it, for a plain web server or raw files of a Git
    server: `{ "files": ["release-script/SKILL.md", "release-script/examples/install.sql"] }`. Generate it in the
    skills folder with PowerShell:
    ```powershell
    $root = (Get-Location).Path
    @{ files = @(Get-ChildItem -Recurse -File | Where-Object Name -ne 'skills.json' |
        ForEach-Object { $_.FullName.Substring($root.Length + 1).Replace('\', '/') }) } |
        ConvertTo-Json | Set-Content skills.json -Encoding UTF8
    ```
  - a single **`SKILL.md`**.

  PL/Pilot keeps a local copy in `%APPDATA%\PlsqlDevAgent\skills-cache`, refreshes it in the background every 15
  minutes and each time the settings page opens, and uses the last copy while the server cannot be reached (the
  settings show the state of each address). Proxy and *Trusted Certificates* apply; the Windows login is sent only
  with *Send Windows login to skill servers*. Paths that would leave the skills (`..`, absolute paths) are refused;
  limits: 20 MB per download, 500 files, 50 MB in total. Put the address into the team `settings.json` and every
  colleague gets the team's skills.
- **Team settings** give every colleague the same base configuration. *Team Settings → Export…* saves the settings
  shown in the page as a JSON file — only the values that differ from the built-in defaults, and never the API
  key, MCP headers, project folder, window position or developer tools. Colleagues can *Import…* it (the page is
  filled; *Save* keeps it), or you ship it as `PlugIns\PlsqlDevAgent\settings.json` (put it next to `install.ps1`,
  or run `install.ps1 -Settings <file>`). Its values are then the defaults of everyone using that installation:
  `config.json` stores only each user's own changes, so a changed team file reaches everyone for every value
  they did not change themselves. Paths in the file (company rules, skills, team MCP configuration) must be
  reachable for everyone, e.g. on a network share; for MCP servers that the team shares, the team `mcp.json`
  below is still the better place. The section shows which team file is in use and which values it sets.
- **Project folder** enables the file tools, `AGENTS.md` and project commands. Point it at the folder with your local
  source files (the ones you commit to version control); sub folders, e.g. one per schema, are included. PL/Pilot
  indexes which file contains which database object (from the `CREATE` statements; the schema comes from the
  statement or else from a folder named like a schema), shows the local files in every dossier together with
  whether they are identical to the database version, and `find_object_files` lists them for any object. The first
  time in a chat the agent changes an object that also has local files, PL/Pilot asks you where changes go:
  *Database*, *Local files only* (the agent edits every affected file and does not change the database at all in that
  chat – no compile, DDL or DML; if an object has no local file, it tells you which one is missing instead) or *Both*. The choice is
  shown above the input; click it to be asked again. You can also type the answer: a short one ("local", "lokal",
  "beide", "db") counts as that option, a longer one is kept as your instruction for the rest of the chat (the agent
  follows it and the question does not come back with every change). The file tools stay inside the folder: paths
  through junctions or symbolic links in it are refused and not listed or searched (OneDrive placeholders are fine).
- **Use DBA views** makes every query of the agent read `DBA_` instead of `ALL_` dictionary views (falls
  back to `ALL_` without `SELECT_CATALOG_ROLE`).
- **No parallel execution** (on by default) keeps the agent from taking parallel execution servers, e.g. on a
  development database with few CPU cores: its own session gets `ALTER SESSION DISABLE PARALLEL QUERY / DML / DDL`;
  every query and DML statement – also inside `measure_sql`, `explain_plan` and the runtime estimates – gets a
  statement-level `NO_PARALLEL` hint, and `PARALLEL` hints the model writes are removed (not inside string
  literals). `ALTER SESSION ENABLE/FORCE PARALLEL` is refused. If the agent shares your main session (*Separate
  session* off), that session is not altered; the hints still apply.
- **Sub-task model** lets helper agents use a smaller, faster model.
- **Size limits** follow the context window (*Limits Follow Context Window*, on by default), down as well as up: one
  tool result may use 5 % of the window (at least *Max Tool Result*, 40,000 characters, but never more than 15 % of the
  window), older tool results and the long texts of older tool calls are shortened above 65 % of the window, and an
  object dossier may use 20 % (at most 400,000 characters; *Object Dossier* sets a fixed size, at most 25 % of the
  window). A 128k model keeps 40,000 characters per tool result; a 32k model gets about 13,800, so a few results no
  longer fill its window; with a 1M model a dossier can hold several large packages. With the setting off, the values
  are used as they are. The settings page shows the limits in effect.
- **External tools (MCP):** *Add MCP Server*, enter a short name (it prefixes the tool names), the URL —
  Streamable HTTP, usually `http://server:port/mcp`, or `…/sse` for older servers — and, if the server needs one,
  the **access token**: enter only the token, it is sent as `Authorization: Bearer <token>`. Other HTTP headers
  (e.g. `X-Api-Key: …`) go into the field below it; both are stored encrypted. *Test* connects and lists the tools; set each
  one to *Read*, *Changes data* or *Off*. On a server you add, every tool starts *Off* and the server's own hint
  (read-only or changes data) is shown next to it; switch on only what the agent may use. Long tool lists fold away
  behind the arrow next to the tool count (e.g. *23 tools · 5 read, 3 change data, 15 off*). (Servers of the team
  configuration and servers added before 0.10.0 keep following the server's hints for tools without a mode.) The plug-in
  starts no programs, so servers that only speak stdio have to run somewhere as an HTTP service. The timeout
  per call is 300 s by default, for servers that run an LLM themselves; their progress messages appear under
  the tool call. Proxy and *Trusted Certificates* apply to MCP servers too; the Windows login is only sent
  when *Send Windows login* is checked. *Test* also lists the server's prompts (slash commands) and resources.
- **Team MCP configuration:** one `mcp.json` for the whole team, in the format other MCP clients use — shipped
  next to the plug-in (`PlugIns\PlsqlDevAgent\mcp.json`) and/or at *Team Configuration* (a file or folder, e.g.
  on a network share; the configured file wins for servers of the same name). It is read again for each new chat.

  ```json
  {
    "mcpServers": {
      "tickets": {
        "url": "http://tickets.example.local:8000/mcp",
        "headers": { "Authorization": "Bearer ${env:TICKETS_TOKEN}" },
        "timeout": 300,
        "tools": { "ask": "read", "delete_ticket": "off" }
      }
    }
  }
  ```

  Optional per server: `type` (`http`, `streamable-http` or `sse`), `windowsLogin`, `disabled`. Entries with a
  `command` (stdio servers) are skipped. Keep secrets out of the file: use `${env:NAME}`, or let each user add
  the header in the settings. Team servers appear in the settings with a *Team* badge; users can switch them
  off, add their own headers (a header with the same name replaces the team's) and change every tool's mode —
  only these changes are stored in their settings, so later changes of the team file still reach them.
- **Compiler warnings** (on by default): the agent's compiles run with `PLSQL_WARNINGS` enabled (except a few
  noisy ones such as PLW-05018) and the warnings are reported to the model. The unit keeps that warnings
  setting; qualifiers it already had, such as `ERROR:06002`, stay in force. All other compiler settings of a
  unit are kept either way.
- **HTTPS:** certificates are validated against the Windows certificate store; if your company CA is not
  installed, the connection test shows the reason and the thumbprints you can trust under
  *Trusted Certificates*. **Use System Proxy** applies the Windows proxy settings.
- **Language:** English or German (*Automatic* follows PL/SQL Developer, then Windows).

## Building from source

PL/Pilot has two parts, and they need different tools. No IDE is required (Visual Studio Code or Visual Studio are
optional editors), but a plain C# compiler is not enough: the `csc.exe` that comes with Windows only knows C# 5.

| Part | What it is | Needs |
|---|---|---|
| `PlsqlDevAgent\PlsqlDevAgent.Core.dll` | the plug-in itself (C#, .NET Framework 4.8) | **.NET SDK 6 or newer** (free; installs without admin rights via `dotnet-install.ps1` or the zip) and access to NuGet (nuget.org or an internal mirror) for Newtonsoft.Json 13.0.3, Microsoft.Web.WebView2 1.0.2903.40 and, without the .NET 4.8 Developer Pack, the reference assemblies |
| `PlsqlDevAgent.dll` | the small native loader PL/SQL Developer loads (C++, about 370 lines) | **Build Tools for Visual Studio** with the *Desktop development with C++* workload (MSVC + Windows SDK; the installer needs admin rights, and its use is covered by Visual Studio licensing) – **or** a prebuilt loader with `-ShimFrom` |

The loader's C++ code rarely changes (last in 0.12.0: the logo on the Chat button), so builds that reuse a prebuilt
loader need nothing but the .NET SDK. A loader of an older release works with a newer plug-in; it only shows the compass
instead of the logo on the Chat button. Optional: Node.js or Bun, used to syntax-check the chat page.

```powershell
.\build.ps1                                   # full build -> dist\PLPilot.zip, .zip.sha256 and dist\PLPilot.cdx.json
.\build.ps1 -ShimFrom .\PLPilot.zip           # only the .NET SDK: reuse the loader of a release zip
.\build.ps1 -ShimFrom "$env:LOCALAPPDATA\PlsqlDevAgent\PlugIns"   # ... or of an installed plug-in (or a PlsqlDevAgent.dll)
.\build.ps1 -DeployTo "$env:LOCALAPPDATA\Programs\PLSQL Developer 17\PlugIns"   # build and copy for local testing
```

For a release, attach `dist\PLPilot.zip`, `dist\PLPilot.zip.sha256` (its SHA-256 checksum, `<hash>  PLPilot.zip` as
`sha256sum` writes it; the download page links it) and `dist\PLPilot.cdx.json`.

### SBOM (Dependency-Track)

Every build writes a CycloneDX 1.5 SBOM of exactly what it packaged: `dist\PLPilot.cdx.json` (also inside the zip).
It lists PL/Pilot's two DLLs (with SHA-256 hashes), the NuGet packages as NuGet resolved them (package URLs, SHA-512
hashes, licenses) and the parts of Windows it runs on (.NET Framework 4.8 with its CPE, the WebView2 runtime).
`tools\New-Sbom.ps1` writes it again after a build. To upload it to OWASP Dependency-Track (API key with the
`BOM_UPLOAD` permission):

```powershell
curl.exe -X POST "https://dtrack.example/api/v1/bom" -H "X-Api-Key: $env:DT_API_KEY" `
  -F "autoCreate=true" -F "projectName=PL/Pilot" -F "projectVersion=0.16.1" -F "bom=@dist\PLPilot.cdx.json"
```

### Testing

- **Harness** (`src\Harness`): runs the chat window outside PL/SQL Developer against a simulated IDE.
  `--mock-llm` uses a scripted fake model server, `--llm <baseUrl> <model>` a real one;
  `--autotest <dir> [--offscreen]` runs the automated UI checks (including a scripted MCP server; environment
  variable `HARNESS_ONLY=<check group>` runs one group, e.g. `BindingAndLargeUnitChecks`),
  `--screenshots <dir>` renders the images in this README, `--mcp <name>=<url>[|<header>]` adds an MCP server.
- **MCP test server** (`tools\mcp-test-server`): a small ticket system with commit history, built with the
  official MCP Python SDK: `docker build -t plpilot-mcp-test tools/mcp-test-server`, then
  `docker run -d -p 8801:8000 -e MCP_TOKEN=test-token plpilot-mcp-test` (Streamable HTTP,
  `http://localhost:8801/mcp`, access token `test-token`) or with `-e MCP_TRANSPORT=sse`
  (HTTP+SSE, `…/sse`).
- **In-IDE self test** against a real PL/SQL Developer and a **test** database (it creates and drops
  objects): set `PLSQLDEVAGENT_AUTOTEST=<output dir>` and `PLSQLDEVAGENT_AUTOTEST_CONNECTION=<USER@DATABASE>`
  (exactly as shown in the chat header), then start PL/SQL Developer logged on, e.g.
  `plsqldev.exe userid=scott/tiger@localhost:1521/FREEPDB1`. It writes `report.md` and closes the IDE; it
  refuses to run on any other or on a protected connection. Quick modes via
  `PLSQLDEVAGENT_AUTOTEST_PROMPT`: `SQL-ONLY`, `REWIND-ONLY`, `TXN-ONLY`, `TXN-CLOSE`, `SEC-ONLY`, `ANALYSIS-ONLY`, `LLM-TOOLS` (the configured model with the analysis tools),
  `ENC-ONLY`, `HTTPS-ONLY`, `WINDOW-ONLY` (the request's editor window, large units), `FREEZE-MEASURE` (IDE
  responsiveness while the agent works; `PLSQLDEVAGENT_AUTOTEST_SHARED=1` with the main session), `BIGUNIT-LLM`
  (the configured model with a 4,000-line package), `PARALLEL-ONLY` (setting *No parallel execution*), `QUEUE-LLM`
  (the configured model with messages typed while it works: read after a step, the next request, Stop), `MEMORY-LLM`
  (the configured model remembers, merges, uses and forgets; needs `PLSQLDEVAGENT_DATA` set to an empty test folder),
  `ASK-LLM` (requests that need a decision: does the configured model ask with `ask_user`?), `REVIEW-LLM` (the
  configured model with the reasons on approval cards, Stop with open tasks and "continue", *Explain as you work* and
  the compaction of a long request).
- A local test database: `docker run -d -p 1521:1521 -e ORACLE_PASSWORD=<pwd> -e APP_USER=scott -e APP_USER_PASSWORD=tiger gvenzl/oracle-free:23-slim-faststart`
  (PL/SQL Developer needs an Oracle client; the Instant Client is enough).

## How it works

```
PL/SQL Developer (plsqldev.exe, Delphi, 64 bit)
 └─ PlugIns\PlsqlDevAgent.dll            native C++ loader: plug-in exports, menus, callback table,
    │                                    starts the .NET runtime on first use
    └─ PlugIns\PlsqlDevAgent\PlsqlDevAgent.Core.dll   (.NET Framework 4.8, in-process)
         ├─ Ide\PlsqlIde        IDE callbacks (on the IDE main thread) and SQL (Ide\SqlThread:
         │                      background thread on the plug-in's own session)
         ├─ Agent\AgentSession  tool-calling loop, context management, approvals, rewind journal
         ├─ Agent\OpenAiClient  streaming /chat/completions client (SSE, tool calls, reasoning)
         ├─ Agent\Tools\*       IDE, database and file tools
         └─ UI\ChatForm         WinForms window hosting WebView2 (UI\Web\index.html)
```

**Why in-process and .NET Framework 4.8:** a separate executable in the user profile is often blocked by
AppLocker on company PCs, while DLLs loaded by an approved program are not; .NET Framework 4.8 is present
on every Windows 10/11, so nothing has to be installed.

**Character set:** the plug-in interface passes 8-bit strings, and calls the plug-in makes on its own are
always decoded with the Windows ANSI code page (verified with version 17). PL/Pilot therefore uses the ANSI
code page (1252 includes ä ö ü ß € „“ – …) everywhere. Common symbols outside it are replaced (`→` becomes
`->`); text with other characters (e.g. Ł) is refused instead of being silently turned into `?`.

## Limitations

- Windows only, PL/SQL Developer 64 bit only; developed and tested with version 17.
- Text that the ANSI code page cannot represent (see above) cannot be written to the editor or database.
- A statement already running in the database cannot be interrupted; *Stop* and *Skip* stop waiting for it, and the
  agent's next database access waits until it has finished. The notice then names the agent's session, so a user with
  the ALTER SYSTEM privilege can stop just that statement: `ALTER SYSTEM CANCEL SQL '<sid>, <serial#>';`.
- With *Separate session* off (or in PL/SQL Developer's single-session mode) the agent shares your session
  and its SQL runs on the IDE main thread: PL/SQL Developer does not react while a statement runs (helper agents
  can keep it busy for long). PL/Pilot says so once in the chat; between statements the IDE now gets to handle
  input. Stalls of the main thread while the agent works are written to the log with what caused them.
- Rewind information is lost when PL/SQL Developer is closed.
- `measure_sql` shows the actual execution plan and session statistics only if the user may read the V$ views
  (`SELECT_CATALOG_ROLE`, or SELECT on V$SQL, V$SQL_PLAN_STATISTICS_ALL, V$MYSTAT, V$STATNAME); otherwise it
  reports rows, elapsed and CPU time.

## AI usage during development

For full transparency: almost the entire codebase was created by Claude Code using Opus 5.5 I only directed and created the architecture and tested the results.

## Contributing

Issues and pull requests are welcome. Please describe the PL/SQL Developer and Oracle versions and, for
changes, how you tested them (harness `--autotest` and, where it touches the database, the in-IDE self
test). Report security problems privately — see [SECURITY.md](SECURITY.md).

## License

[MIT](LICENSE) © 2026 Luca Hascher

The release package includes WebView2 and Newtonsoft.Json; their licenses are in
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

PL/Pilot is an independent project and is not affiliated with or endorsed by Allround Automations or
Oracle. PL/SQL Developer is a trademark of Allround Automations; Oracle is a registered trademark of Oracle
Corporation and/or its affiliates.
