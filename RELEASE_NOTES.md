# PL/Pilot – Release Notes

## 0.16.1 – 2026-12-22

### Fixed

- **"Local files" still led to database changes.** Before the agent changes an object that also has local source
  files, PL/Pilot asks whether changes go to the database, the local files or both. After "Local files" the agent
  could still ask you to approve database changes – for an object without a local file, with `execute_sql` or other
  database tools – which nobody expects after that answer. The option is now called *Local files only (no database
  changes)*, and it means exactly that for the rest of the chat: the database-changing tools (`compile_plsql`,
  `execute_sql`, `edit_object_source`, `recompile_invalid`, `restore_backup`, `run_unit_tests`, `measure_sql` with
  DML) are no longer offered, a call the model still sends is refused without an approval card, and the window of a
  database object without a local file is not changed either. If an object that has to change has no local file,
  the agent tells you which file is missing and leaves it to you (e.g. to get it from version control) – it neither
  changes the database instead nor creates the file from the database source. Click the chip *Changes: Local files
  only* above the input to choose again; the database tools come back with the next step.
- **"Uncommitted" in the change summary, and no way to commit there.** The list at the end of a request ("Changes of
  this request") showed every data change as *uncommitted* – also when a later DDL statement or a COMMIT had already
  committed it – and the Commit / Rollback buttons were only in the notice above the input. Now the list shows the real
  state of each data change: *uncommitted*, *committed*, *rolled back*, or *session closed – check* after a connection
  change. While changes are uncommitted, the list has its own **Commit** and **Rollback** buttons (with the same
  confirmation as the notice); after a commit or rollback – in the list, in the notice or by the agent – the rows of
  every list in the chat change accordingly. A ROLLBACK the agent executes (when you ask for it) now also counts for
  *Rewind*: those changes need no undoing any more.

### Tested

- Harness: "Local files only" – database tools no longer offered, an `execute_sql` the model still sends refused
  without an approval card, the window of an object without a local file not changed, the tools offered again after
  choosing again. Change summary – two inserts listed as uncommitted with Commit / Rollback, Commit and Rollback in
  the list (rows, buttons and the notice above the input follow), an insert committed by a later CREATE TABLE listed
  as committed, the agent's own ROLLBACK.

## 0.16.0 – 2026-12-22

### New

- **Chats get a name that says what was done.** A chat used to be listed under the first words of its first message –
  "/review" or "why does this fail?" said little about it. Now, after the first request, the model gives the chat a
  short name from the request, the tools it used and its answer, in the language of the request (e.g. "Fix ORA-00904
  in EMP_API.GET_SALARY"). This happens once: later questions in the chat do not rename it. The call runs after the
  request, never alongside one (a local server that answers one request at a time would make the agent wait); a new
  request cuts it short and it is made again afterwards. Until the name arrives, or if the model gives none, the first
  words stay. With the chat history off the model is not asked.
- **The name in the title bar.** The open chat's name shows at the top, between "PL/Pilot" and the connection; the
  connection keeps its full width and the name gets the room that is left.
- **Rename a chat.** Click the name in the title bar, or use the pencil (or F2) in the list of saved chats; Enter saves,
  Esc keeps the old name. A name you give is never replaced by the model, and a chat renamed in the list keeps its
  date and its place.

### Improved

- **The task list in later requests.** The agent planned the first request of a chat with a task list and later ones
  hardly ever: the rule is far back in the system prompt, and the finished list ("All tasks are completed") looked
  like the end of it. Now a new request after a finished list is told to plan with a new list if it takes 3 or more
  steps, and a request that takes several steps without a list of its own gets one reminder in the newest tool result
  (no extra model turn; not in Plan mode, where the list is the plan at the end). The system prompt says that each
  later request gets its own list.

### Tested

- Harness: the name while the first request runs and after it (one model call, saved with the chat), no new name after
  the next request, renaming in the title bar (real click, Esc, Enter) and in the list (F2, pencil, Esc keeps the list
  open, date and place stay), a name given while the first request runs, a naming call cut short by a new request and
  made again, the connection not cut by a long name, and the clean-up of the model's answer (label, quotes, Markdown,
  final period). Task list: the note for the request after a finished list (not in a chat without one), one reminder
  after three steps without a list, none in Plan mode.

## 0.15.0 – 2026-12-21

### New

- **An arrow back to the end of the chat.** While you have scrolled up, a round arrow shows in the middle above the
  input box; a click jumps to the end and the chat follows new output again. It disappears at the end of the chat,
  and the focus stays where it was (e.g. in the input box).

### Fixed

- **The chat stopped following new output.** At some point during a request the chat stayed at one height while new
  lines kept coming in below, and it did not follow again until the chat was opened again. The browser moves the view
  by itself – it keeps the visible lines in place when something above them gets shorter (a tool line, a card) and
  pulls the view up when the end gets shorter – and the chat took such a move for the user scrolling up. With the
  110 % zoom of 0.13.0 a change of 2–3 pixels was enough. Now only the user's own scrolling (mouse wheel, keys,
  dragging the scrollbar, a finger) stops following; a move of the browser's own goes back to the end. Home or ↑
  typed into a text field of a card (the feedback of an approval, another answer to a question) also stopped it –
  they move the cursor in that field now and nothing else.
- **The empty input box showed a scrollbar.** Its hint ("Ask PL/Pilot – / for commands and skills, …", and the longer
  ones while the agent works and in Plan mode) wrapped into a second line in a narrow window or with the larger zoom,
  and the one-line box got a scrollbar for it. The empty box now stays one line high without a scrollbar and shows the
  hint's first line; with text it grows up to 40 % of the window as before and only then scrolls. It also adjusts
  when the window is resized.

### Tested

- Harness: new checks with real mouse wheel input (DevTools input events instead of setting the scroll position from
  script, which the page now ignores like any scroll the user did not make), the view moved by scroll anchoring, keys
  in a card's text field, the input box with every hint in a narrow window, and the arrow to the end (shown only when
  scrolled up, centered above the input box, a real click jumps to the end and following resumes).

## 0.14.0 – 2026-12-19

A review of PL/Pilot against Claude Code, aimed at long tasks that run on their own and at keeping the developer in the
picture.

### New

- **Every change says why.** The tools that change something (editor edits, compiles, statements, file writes, unit
  tests, restores) take a short reason from the agent, shown on the approval card as *Why: …* above the diff or
  statement – also on the cards of changes allowed without asking. It replaces the optional "purpose" that only
  statements had.
- **A list of what a request changed.** A request with two or more changes ends with one card listing them: compiled or
  dropped objects, uncommitted data changes, edited editor windows, executed statements and files (with *Open* for
  files that are not open in PL/SQL Developer, as before).
- **Continue.** After a Stop, an error or a request that ended with open tasks, *Continue* under the answer lets the
  agent go on from where it stopped, with the whole conversation so far – *Retry* would throw the request's steps away.
- **Explain as you work** (*Settings → Agent*, off by default): the agent adds a short "Why" to its decisions that are
  not obvious and ends with a few points worth knowing about Oracle from the task, for developers who want to
  understand the changes, not only get them.
- **Long tasks compact their own steps.** When a single long request fills the context window, the agent's earlier
  steps of that request are summarized (the request text and the task list stay); before, only earlier requests were,
  and a long task could grow past the window – where a server like Ollama silently drops the start of the
  conversation, system prompt included.

### Changed

- **The model server is asked again when it is busy or the connection drops.** 408, 429 and 5xx answers (following a
  `Retry-After`) and refused or dropped connections are retried up to four times (after 2, 5, 10 and 20 s) with a
  notice in the chat, as long as nothing of the answer has arrived. Before, one overloaded moment of the server ended
  a long request. Errors that do not pass (wrong API key, unknown model, certificate problems) are shown at once.
- **A tool call the server cannot read is sent again, not the request.** When a model writes a tool call with broken
  JSON, Ollama answers HTTP 500 ("invalid arguments in call to tool …"; seen with gemma4:12b and a large
  `edit_object_source`). That is not an outage – the same request produces the same call – so it is not retried: the
  model is told that its call was not executed and how to write it (escaping, smaller edits), up to twice per request.
- **An answer that breaks off is no longer taken as complete.** A stream that ends without its end marker, a server
  that reports an error in the middle of an answer, or one that sends nothing for the *Request Timeout* (before: the
  agent waited until Stop) – the part that arrived stays in the chat, a tool call being written is not run, and the
  agent is asked to continue.
- **Always Allow covers one object.** It used to allow every statement of the chat after a single click (allowing a
  compile also allowed `ALTER TABLE`, `INSERT` and `COMMIT`). Now it covers the same kind of change of the same object:
  compiling `EMP_API` again, `INSERT`/`UPDATE`/`MERGE` on `EMP`, `CREATE`/`ALTER`/`COMMENT` of `EMP`, anonymous
  blocks; the button's tooltip says exactly what.
- **`COMMIT` and `ROLLBACK` always ask**, also with *Auto Approve SQL* (not `ON COMMIT` of temporary tables, not
  `ROLLBACK TO SAVEPOINT`): the agent's changes stay uncommitted until you decide, and can be rewound until then.
- **Size limits shrink with small context windows.** The settings were minimums, so a 32k model got 40,000-character
  tool results (almost half its window) and a 300,000-character conversation budget (three times its window). The
  limits now stay within 15 % (tool result), 65 % (conversation) and 25 % (dossier) of the window; a 128k model keeps
  40,000 characters per result. Long texts in older tool calls (a whole package written to the editor or a file) are
  shortened like older tool results.
- **Clearer instructions for the model.** The default base prompt no longer tells the agent to compile with the
  complete source (it now uses `compile_plsql from_editor=true` and `edit_object_source`, as the tools say); the
  rule is also in the fixed tool rules, so it applies with an own base prompt. "Prove it with measure_sql and
  compare_sql" read like a tool named compare_sql: now "one measure_sql call whose parameter compare_sql holds the
  rewrite". The final report also says why and what the user should check or decide next.
- Helper agents (`run_subtask`) handle a tool call written as plain text and thinking cut off at the output limit
  like the agent does, instead of returning that as their report.

### Fixed

- **Open tasks of an earlier request took over the next one.** After a Stop (or a plan you did not execute), a quick
  question about something else was answered – and then the agent was driven back to the old tasks. Now the agent is
  told about them, and goes on with them only when the message asks for it ("continue", *Continue*, *Execute plan*).
- **Retry** kept the task list of the discarded attempt and did not tell the agent what that attempt had already
  changed (an uncommitted `INSERT` could be run twice). The task list goes back to before the request, and the agent
  gets the list of changes still in place.
- A note of PL/Pilot to the model inside a request (a tool call to send again, a switch to Plan mode) counted as the
  user's request: *Retry* after it sent the note instead of the request.

### Tested

- Harness 23 new checks; in-IDE self test 208/0. New self-test mode `REVIEW-LLM` (the changes with a real model):
  with gemma4:12b it found the Ollama 500 above, a compaction of a few small steps whose summary was larger than they
  were (now only steps of at least 8,000 characters are summarized), and that the model ignored the "Worth knowing" part
  of *Explain as you work* (now also a short note with every request while the setting is on).

## 0.13.0 – 2026-12-17

### New

- **Long MCP tool lists fold away.** In the settings, the tools of an MCP server are folded behind an arrow; the line
  next to it counts them and their modes (e.g. "23 tools · 5 read, 3 change data, 15 off"), and a click shows the
  list. After *Test* of a server you just added, the list opens by itself, because all its tools still have to be
  switched on.
- **The website and the README show the current version.** The website's feature list was from 0.8.0: it now also
  covers the project files, steering the agent while it works and its questions, the memory, the choice of MCP tools,
  approvals bound to their connection, the read-only mode without an own session and the SBOM; the screenshots are new
  (logo, step buttons, the compile card's diff against the database).
- **Changes allowed without asking stay visible.** After *Always Allow* – or with one of the *Auto Approve* settings –
  a step's change used to run without a card, so the chat only showed the tool line and what each step changed was
  hard to follow. Now such a change still gets its card with the diff (or the statement, or the new file), without
  buttons and marked "Allowed automatically" with the reason (*Always Allow* in this chat, or the setting). Long diffs
  scroll inside the card; *Revert …* and *Undo from here* work as before. Saved chats show the cards again.
- **A larger chat window.** *Settings → Appearance → Size* zooms the whole window (100, 110, 125 or 150 %); the
  default is now 110 %, and the buttons at the top are a little larger as well. Ctrl + mouse wheel still zooms until
  the window is opened again.
- **Settings you can find your way around in.** The settings were one long page of nearly 60 entries, where a single
  one was easy to miss. They now open on an overview: one line per section – Model, Approvals & Safety, Database,
  Instructions & Rules, Agent, Memory, External Tools, Local Data, Appearance, Team Settings – with what is set there
  (e.g. "Every change asks first · protected: \*PROD\*"). A section shows the settings most people change; the rest
  are folded under *Advanced*, whose line counts the changed ones inside. Long descriptions are one sentence, with the
  rest behind *More*. Settings that only matter while another one is on sit indented under it and are greyed out
  while it is off. A search box finds a setting in every section, also under *Advanced* and in the texts behind
  *More*. A blue bar marks every setting that differs from its default – the built-in one, or the team's
  `settings.json` – and *Reset* next to its name puts the default back. The database settings now have their own
  section, and the three *Auto Approve* settings are together at the top of *Approvals & Safety*.
- **Skip a step that takes too long.** A tool call that runs for more than a few seconds gets a *Skip* button on its
  line. It ends only that call – the request goes on: the model is told the user skipped it and continues without its
  result (or finds a cheaper way). An approval card of that step is withdrawn. A database statement cannot be
  interrupted from a plug-in, so a skipped query keeps running in the agent's session until Oracle finishes it; a
  notice says so, and the agent's next database access waits for it. Questions of the agent cannot be skipped – answer
  them, or press Stop.
- **Stopping a statement that keeps running.** When a skipped, timed-out or stopped statement goes on in the agent's
  session, the notice names that session and the statement to copy: a user with the ALTER SYSTEM privilege can stop it
  with `ALTER SYSTEM CANCEL SQL '<sid>, <serial#>';` – only the statement ends, the agent's session stays usable
  (before Oracle 18c the notice shows `KILL SESSION`, which also ends the session). PL/Pilot reads the session's SID
  and SERIAL# once when the session starts (`DBMS_DEBUG_JDWP`, executable by everyone; else `V$SESSION`).
- **Search inside one object.** `search_source` has a new parameter `name`: one object or several (`OWNER.NAME`
  allowed, a package means spec and body), and only their source is searched. Before, the agent could narrow a search
  only by schema and object type, so finding where a large package uses a variable meant searching the whole schema
  (other objects' hits filled the result and the row limit could cut off the ones it needed) or reading the package
  in parts. The tool line shows the scope (`"v_total" in pkg_orders`), and a named object that has no match is
  reported – as "no matches in …", or as "no such object" when the name is wrong. The agent's instructions say to use
  it inside a unit it already knows.

### Changed

- **Automatic continuation has no limit by default.** The agent continues by itself while tasks are open (or its
  answer was cut off) as long as it makes progress; you watch it and can stop it at any time. The old limit of 5
  continuations per request is now *Settings → Agent → Advanced → Limit Automatic Continuations* (off by default),
  with *Max Auto Continues* under it. The notices count the continuations ("continuing automatically (3)") and show
  the limit only when it is on ("(3/5)").
- **"/" in the input hints.** The input box and the empty chat say that `/` starts commands *and skills*.

### Fixed

- **The "/" button keeps its list open.** A click on the "/" (or "@") button below the input box showed the list of
  commands for a moment and closed it again: the button took the focus from the input box, whose "focus lost" closed
  the list just after the click had opened it. The buttons now leave the focus in the input box.
- **"Shall I run this?" is nudged once.** An answer that ends by asking permission for its change gets one reminder
  that every change is shown for approval anyway – as documented since 0.8.0. The code repeated the reminder each time
  the model did some work and asked again, up to the auto-continue limit (seen in the scripted demo: five rounds of the
  same work). Asked again after the reminder, the question now stands and the request ends.

## 0.12.0 – 2026-12-16

### New

- **The PL/Pilot logo.** The wide logo is in the empty chat, in *About* and at the top of the README and the website;
  the square one is the agent's avatar in the chat, the icon of the chat window's title bar, the favicon of the website
  and the image of the *Chat* button in PL/SQL Developer's toolbar and ribbon. It has PL/Pilot's blue – the blue of
  the buttons in the chat window and on the website – in light and dark mode alike (only the README uses a lighter
  blue on GitHub's dark page); the toolbar button takes PL/SQL Developer's icon colour, so the IDE's themes recolour it
  like its own icons.
  All files are made from the two originals in `docs/images/logo/source` by `tools\New-LogoAssets.ps1`, with the
  colours as SVG attributes (a strict Content-Security-Policy, like the website's, blocks style attributes).
- **The checksum on the download page.** The website shows the version of the newest release and the SHA-256 of its
  `PLPilot.zip` under the download button and in the install steps, where the check command now contains the checksum
  (one line to copy). The site reads them when it is built – GitHub's own checksum of the uploaded zip, else the
  release's `PLPilot.zip.sha256` – and is built again whenever a release is published.

### Fixed

- **Diffs that scroll sideways keep their colours.** In an approval card with long lines (e.g. a change of a package
  in a narrow chat window) the red and green backgrounds ended at the edge of the visible part; they now reach the end
  of every line.
- **Buttons under a step stay compact.** A long label – a file path in *Revert …*, an object name in *Restore previous
  …* – made its button as wide as the whole line and pushed *Undo from here* onto a line of its own. Labels are now
  shortened (the tooltip shows them in full) and the buttons stay at most 340 pixels wide.
- **Answers cut off while the model was still thinking.** The *Max Tokens* limit also counts the model's thinking.
  When it was reached during long thinking, the agent asked the model to "continue where it stopped" – but the cut-off
  thinking is not sent back, so the model often thought the same again and was cut off again. Now it is told that its
  thinking was lost and asked to decide and act. The notices name the setting and its value, and the settings explain
  the limit (raise it if your server allows, or 0 to let the server decide).

### Build

- The loader (`PlsqlDevAgent.dll`) changed for the first time since the first release: it shows the logo on the
  *Chat* button (`PlsqlDevAgent\plpilot-toolbar.svg`). `build.ps1 -ShimFrom` with an older loader still works; the
  button then keeps the compass.

## 0.11.0 – 2026-12-15

### Changed

- **The theme really follows PL/SQL Developer.** *Theme: Same as PL/SQL Developer* followed the Windows app mode: the
  IDE's style callback reports no theme in version 17, so the plug-in fell back to Windows. It now reads PL/SQL
  Developer's own setting (*Preferences → User Interface → Appearance → Color theme mode*, kept in the registry under
  `Options`): *Light* and *Dark* are used as chosen, and in *Auto* – the IDE's default – the Windows app mode, like the
  IDE itself. The IDE applies a change after a restart, and so does the plug-in.
- **The status line says what the plug-in is doing.** Before the model's first turn the plug-in prepares the request –
  external tools (MCP), the editor and the connection, the objects you mentioned with `@` (a dossier: several dictionary
  queries per object) and, after a connection change, the database version. All of that was shown as *Waiting for the
  model*, so a slow database looked like a slow model. Now the status line shows each step, e.g. *Reading the
  @-mentioned objects from the database – SCOTT.EMP, SCOTT.DEPT · foreign keys*; when the model then reads large
  attachments, *Waiting for the model* says so (*it first reads the attachments, about 12,000 tokens*).
- **MCP: access token without "Bearer".** An MCP server card has an *Access token* field: enter only the token, it is
  sent as `Authorization: Bearer <token>`. Other headers go into the field below it. Saved settings and team files are
  unchanged (the token is stored as that header line), and a pasted `Bearer …` or whole header line is accepted too.
- **A larger memory, read on demand.** *Settings → Memory → Memory Size* sets how much the memory holds (2,000–100,000
  characters, now 20,000 by default instead of a fixed 8,000). Up to 8,000 characters everything goes into the system
  prompt as before. In a larger memory only the entries about how you want things done (*workflow*, up to 4,000
  characters) stay there in full – they apply to every task – and all others go there only as an index, one title per
  entry, like Claude Code's `MEMORY.md`:
  - PL/Pilot attaches the entries that match your message in full (words of the message and the `@`-mentioned objects,
    rare words such as table names count most; at most 5 entries). This needs no extra model turn; the chip *Memory ·
    n entries* under your message shows it, its tooltip the titles.
  - The agent reads further entries with the new tool `read_memory` (by id, or searched by words; a search without hits
    lists the titles to choose from) when a title suggests they matter. Helper agents get the same.
  - `save_memory` takes a `title` that names what the entry answers; older entries without one are listed with their
    first sentence. The settings show the titles.
  - Tested with real models (local Ollama): a formatting rule (workflow) was followed, an entry matching the question
    was attached and answered without a lookup; a German question about an English entry was answered by qwen3.8 through
    the index (`read_memory` by title), while gemma4:12b searched the database instead – the index works as well as
    the model uses it.
- **Tool timeout 60 s by default** (was 300 s): a tool call the agent sets no `timeout_seconds` for waits at most a
  minute. The agent still chooses longer timeouts for calls it expects to take long (up to *Longest Tool Timeout*,
  1,800 s), and helper agents keep the longest timeout. A value you set yourself is kept. MCP servers keep their own
  timeout (300 s).
- **German guide removed.** `ANLEITUNG.md` is no longer part of the repository and the zip; the README is the one
  documentation.

### Build

- `build.ps1` also writes `dist\PLPilot.zip.sha256`, the SHA-256 checksum of the zip (`<hash>  PLPilot.zip`). Publish it
  next to the zip; the download page links it and shows how to check a download:
  `(Get-FileHash .\PLPilot.zip).Hash -eq (Get-Content .\PLPilot.zip.sha256).Split()[0]`.

## 0.10.0 – 2026-12-12

Findings of a company security review, three points from daily use, a build that needs only the .NET SDK, and an SBOM.

### Security

- **Approvals belong to the connection they were shown for.** Before, an approval card showed the current connection,
  but after *Allow* the statement ran without checking it again – a card shown for one database could run in another
  after a connection change, even on a protected connection. Now:
  - a connection change withdraws open database approval cards; the agent is told and asks you how to go on;
  - every tool call that changes something is pinned to the session it was checked for: after a connection change none
    of its statements runs, also not one that was approved and still waited for the agent's session;
  - after *Allow* the production guard and the mode are checked again (a connection you locked or a protected one you
    switched to, or a switch to Plan mode, stops the change).
- **No database changes without a session of the agent's own.** When PL/SQL Developer gives the agent no session of its
  own (session mode *Single session*, or the setting *Separate session* off), its statements run in your session: a DDL
  statement of the agent would commit your open changes. The agent now only reads the database there – no
  `execute_sql`, `compile_plsql`, `edit_object_source`, `recompile_invalid`, `run_unit_tests`, `restore_backup`, and no
  `measure_sql` of DML (it rolls back afterwards, which in your session could also undo your own uncommitted work).
  Editor and file edits work as before. The chat explains it once, the header badge shows *No DB changes*, and the new
  setting *Database changes in the main session* (Safety, off by default) allows it anyway.
- **MCP servers you add start with every tool off.** You switch on the tools the agent may use (*Read* or *Changes
  data*); the server's own hint is shown next to each tool. Team servers (`mcp.json`) and servers configured before
  keep following the server's hints for tools without a mode.
- **The file tools do not follow links.** A path through a junction or symbolic link inside the project folder is
  refused, and listing, searching and the object index skip links – so the file tools cannot reach folders outside the
  project folder. Other reparse points (OneDrive placeholders) are ordinary files.

### Changed

- **Switching Agent / Plan while the agent works takes effect.** Before, the switch only applied to the next message: a
  request started in Agent mode kept changing things after you switched to Plan. Now the running request follows from
  its next step: in Plan mode the changing tools are gone, open approval cards for changes are withdrawn and the model
  is told to finish with a plan; switched to Agent mode it may carry out the changes. *Execute plan* is offered at the end.
- **No more "shall I carry out the plan?" in Plan mode.** The plan mode rule told the model to ask you to approve the
  plan, and an answer to that question could not switch the mode. The rule now says the *Execute plan* button does
  that; an `ask_user` question whether to carry out the plan is not shown (the model is told to end with the plan).
  Real decisions the plan depends on are still asked.
- **Typed answers to "database or local files?"** Typing into the question's answer box made the question come back with
  every change. Now a short answer ("lokal", "Datenbank", "beide", "db") counts as that option, and a longer one is kept
  as your instruction for the rest of the chat: shown above the input (*Changes: as you said: "…"*), noted for the
  model in every request, and not asked again until you click the chip.

### Build

- **`build.ps1 -ShimFrom`** reuses a prebuilt native loader (`PlsqlDevAgent.dll` from a release zip, an installed
  plug-in or a file), so a build needs only the .NET SDK – no Visual Studio Build Tools. The loader's C++ code has not
  changed since the first release. Without the C++ tools and without `-ShimFrom` the build says how to go on.
- **SBOM:** every build writes a CycloneDX 1.5 SBOM, `dist\PLPilot.cdx.json` (also in the zip), for OWASP
  Dependency-Track: PL/Pilot's DLLs with SHA-256 hashes, the NuGet packages with package URLs, SHA-512 hashes and
  licenses, and .NET Framework 4.8 / WebView2 runtime as platform components. `tools\New-Sbom.ps1` writes it on its own.

## 0.9.0 – 2026-12-07

The open points from daily use: timeouts, the editor selection in the chat, where the agent writes, and a memory that
fills itself.

### New

- **Timeouts for tool calls, chosen by the agent.** Every tool call now waits a limited time. Calls that can take long
  – queries and statements, compiling, `explore_objects` / `search_source` over large schemas, unit tests, helper
  agents – have a new argument `timeout_seconds` that the agent sets per call from the runtime it expects (table
  sizes from the dossiers and statistics, Oracle's estimate, run times of earlier calls in the chat). Without it the
  new setting *Tool Timeout (s)* applies (default 300 s); *Longest Tool Timeout (s)* (default 1,800 s) is the most the
  agent may choose and the default of a helper agent (`run_subtask`), which makes several slow model requests.
  Before, a statement could keep the agent waiting for up to 10 minutes.
  - A call that timed out (and may still go on in the background) can no longer ask you for an approval or a decision.
  - Waiting for your approval or for your answer to a question does not count.
  - A query Oracle estimates to take longer than its timeout is not started; the agent is told to narrow it or to
    allow more time.
  - After a timeout the agent stops waiting and is told not to repeat the call unchanged. A database statement
    cannot be interrupted from a plug-in: it keeps running in the agent's session until Oracle finishes it, the
    agent's next database access waits for it, and the chat says so.
- **The selection in the editor goes with your message.** Select lines in the active editor window and the chip
  *Lines 12–30 selected* appears above the input box; the selected text is sent with your next message (with its
  window and line numbers), so "explain this" or "make this faster" refer to it. The message shows the attachment
  like an `@` mention. Click the chip to leave the selection out; after sending, the chip hides until you select
  something else. Nothing is sent from a window you excluded from the chat.
- **Where the agent writes.** While the model is still writing a tool call, the status line shows its target:
  *Writing → sql\orders.pkb*, *Writing → Program window (PACKAGE BODY SCOTT.EMP_API)*, *Writing → UPDATE SCOTT.EMP*,
  with the size written so far – useful for long edits that take the model a while. Plain answer text is shown as
  *Writing the answer*. The tool lines of the editor tools name the window they work on.
- **Changed files at the end of a request.** When the agent created or changed files in the project folder that are
  not open in PL/SQL Developer, the end of its answer lists them (new ones marked *new*) with *Open* and *Open all*.
  Undone changes are not listed; only files inside the project folder can be opened this way.

### Changed

- **The memory fills itself.** The agent saved memories practically only when asked. The rules now make it part of
  the job: save right away when you correct the agent or say how you want things done ("bei uns immer …", "never …",
  "from now on …"), and at the end of a larger task – in the same response as the final answer – what took several
  look-ups to find out. A message that states a preference reminds the agent in its context, and once per larger
  request (five tool calls or more) the end of its task list reminds it to check what is worth keeping. Neither costs
  an extra model turn.
- **Questions of the agent** (`ask_user`) list their options one below the other, numbered, and keep the line breaks
  and lists of the question. The agent is told to ask one decision per question.
- **Settings → Memory:** the saved entries are collapsed (*Show 12 entries*) and scroll inside a box when opened.

### Fixed

- **Deleting the open chat** from the chat list left it open: the conversation stayed in the view and in the agent's
  context, and was saved again under a new name with the next answer. It is now closed like *New Chat* (a running
  request is stopped after asking).
- **The status line with a long text** (a tool with a long summary, a long thought) pushed the step, the times and
  *Esc to stop* out of the window. The text is now cut with "…" (the whole text is in its tooltip), the step and the
  times always stay visible.

### For developers

- `Agent/Tools/ToolTimeouts.cs`: `ToolTimeouts` (which tools offer `timeout_seconds`, limits, schema, prompt rule,
  message) and `ToolTimer` (linked cancellation token, paused while waiting for the user, stops waiting also for a
  tool that blocks without looking at the token). `IdeCancellation.WaitLimit` replaces the SQL thread's fixed
  10-minute wait inside a timed call; `ToolContext.TimeoutSeconds`. Settings `ToolTimeoutSeconds`,
  `MaxToolTimeoutSeconds`.
- `Agent/Tools/WriteTargets.cs` reads the target from incomplete JSON arguments; `IStreamSink.OnToolCallArguments`,
  `IAgentUi.ToolCallWriting` (page message `tool_writing`, not saved with the chat).
- `IIde.GetOpenFiles()` and `IIde.GetSelection()` (`EditorSelection`; the real IDE reads the whole editor text only
  when the selection or the cursor changed), `EditorText.LocateSelection`; the chat window polls the selection every
  0.7 s (page message `selection`, `send` with `selection: true`), `Mentions.AttachSelection` adds it as an attachment
  of kind `selection`. `IAgentUi.FilesChanged` (page message `files_changed`, saved with the chat), host message
  `open_file`.
- `MemoryStore.StatesPreference`, `PreferenceNote`, `EndOfTaskNote`; `AgentSession.MemoryNoteMinToolCalls`.
- Harness: new group `Release090Checks` (20 checks); `MemoryChecks` checks the collapsed list; the mock IDE has a
  query that hangs (`PDA_HANG`), records opened files and simulates the selection like PL/SQL Developer (selected
  text + cursor).

### Tested

- Harness (simulated IDE, scripted model): 362 checks passed (20 new in `Release090Checks`, 1 new in `MemoryChecks`);
  German run 21 checks passed.
- Not tested yet in PL/SQL Developer and not with a real model: the selection polling and the line numbers in the
  real editor, `IDE_Filename` for all window types, whether DeepSeek / gemma choose sensible `timeout_seconds` and
  save memories on their own.

## 0.8.0 – 2026-12-02

Steer the agent while it works, and let it remember what it learned.

### New

- **Memory across chats.** The agent remembers what makes daily work faster – how you work, facts about your
  environment (which schema holds what, how you deploy and test, special database settings) and techniques it
  worked out with effort – and uses it in every later chat. There is one memory for all chats and projects on this
  PC, since what belongs to a "project" is hard to say when everything is connected.
  - The agent saves entries itself with the new tool `save_memory`, usually once at the end of a task; say
    "remember …" or "forget …" to control it yourself.
  - **It stays tidy:** one topic per entry, each at most 800 characters. A new entry on a known topic is merged with
    the old one, which it replaces (`replaces`). If a new entry looks like an existing one, the agent is asked right
    away to merge them. Outdated entries are removed (`remove`). A full memory (8,000 characters) takes nothing new
    until the agent has consolidated it.
  - Entries that look like passwords or connect strings (`user/password@db`) are refused; personal data and table
    contents must not be saved.
  - The entries go into the system prompt as notes, not instructions: the request, the rules and what the agent
    sees in the database come first. Helper agents (`run_subtask`) get them too, read-only. A change rebuilds the
    system prompt once, at the next request.
  - **Settings → Memory:** switch it off (it is then neither used nor changed; the entries are kept), *Keep Entries
    (days)* deletes entries not saved or updated within that time (0 = keep), and the list shows every entry with
    its kind and date and lets you delete it, plus *Delete All Memories*. The file is
    `%LOCALAPPDATA%\PlsqlDevAgent\memories.json`; several PL/SQL Developer instances can use it at the same time.
  - A final answer sent together with `save_memory` (and the last task update) ends the request, like a final answer
    with the last task update did before, unless saving asks for a merge.

- **Messages while the agent works.** The input box stays usable during a request: type a message and press
  Enter (or the send button next to Stop). It waits in a queue above the input box, and the agent reads it after its
  current step – when the tool calls it is running have finished – before it decides on the next one. Use it to add
  information you forgot, correct a wrong assumption or tell the agent to leave something alone, without stopping
  the request and losing its work so far.
  - The message appears in the chat where the agent read it, marked *during the run*. It belongs to the request it
    was sent in: *Retry* and rewinding go back to the request before it.
  - Sent while the model writes its final answer (no step left to read it after), it becomes the next request as
    soon as the answer is complete. In that case PL/Pilot does not continue on its own with open tasks; your message
    comes first.
  - Several messages sent during one step reach the agent together. `@mentions` in them are attached as usual.
  - Click a waiting message (or press ↑ in the empty input box) to take it back into the input box and edit it; ×
    removes it. *Esc* stops the agent as before; waiting messages then go back into the input box instead of being
    sent, and the same happens after an error.
  - A slash command (`/review`, a skill, an MCP prompt) waits until the request has finished and then runs as a
    request of its own, in the order you sent it.

- **`/skill`.** `/skill name text` starts a skill like `/name text`. If there is no such skill (yet), PL/Pilot reads
  the skill folders again and downloads the skills of the configured web addresses again, then starts it – a skill
  the team just published on its share or server is usable at once, without waiting for the 15-minute refresh. If
  it still cannot be found, the message names similar skills and the ones that exist (and web addresses that could
  not be reached); a switched-off or broken skill says so. `/skill <address>` installs the skills found at a web
  address (zip, `skills.json` index or `SKILL.md`), in a folder, a zip file or a single `SKILL.md` into your personal
  skills folder, with their other files; a skill of the same name there is updated, broken ones are listed with the
  reason. The same limits and path checks as for web skills apply. `/skill` alone lists your skills. Listing and
  installing work while the agent is busy; starting a skill waits in the queue like any other command.

### Fixed

- **The agent now asks you to decide instead of deciding itself.** `ask_user` (a question card with answer buttons)
  existed since 0.5.0 but was never used: in 589 model turns of a test log it was called 0 times, and 28 of 122 final
  answers ended with a question in plain text. The rules told the model to "say what you need" and stop, and the base
  prompt to "ask a short clarifying question". With duplicate customers the model kept the lowest id on its own
  (losing the rows with a phone number) and then asked in text whether to run the DELETE; asked to change "the order
  mail procedure" with two candidates, it changed both without asking.
  - The rules now say: decisions that only the user can make – which way, which of several objects, which data to
    keep, whether related code changes too – are asked with `ask_user` and 2–4 options (recommendation first), and
    the request goes on with the answer; never as a question at the end of the text, never decided silently. The base
    prompt and the tool description say the same.
  - A question written at the end of an answer while tasks are still open no longer gets the generic "tasks are
    still open" nudge: the model is asked to put a real decision into `ask_user` or to continue without asking.
  - An answer that ends by asking permission for the change it proposes ("Soll ich diese Löschung durchführen?",
    "Shall I run this?") gets one nudge: no permission is needed (every change is shown for approval), but a choice
    hidden in the proposal – such as which of differing duplicates to keep – is to be asked with `ask_user` first;
    then the change is carried out if the user asked for it, otherwise the agent ends. Offers of something extra
    ("Soll ich auch einen Index anlegen?") are left alone.
  - While a question card is open, text typed into the input box answers it (the placeholder says so); before, it
    would have waited in the new queue for a step that cannot end without the answer.

### Notes

- A message is read after the current step, not in the middle of it: while the agent waits for your approval or a
  long statement runs, the message waits too (the approval card's feedback field still answers the agent directly).

### For developers

- `AgentSession`: `Enqueue` / `RemoveQueued` / `TakeQueued`, `LastOutcome`; queued messages go into the conversation
  as a user message starting with `[Message from the user, sent while you were working`, which `LastUserIndex`
  skips like the auto-continue prompts. `IAgentUi.QueuedDelivered`; page messages `queue`, `user_queued`,
  `user_retract`, `queue_remove`.
- Harness: new group `QueueChecks` (13 checks: order of commands and messages, placeholder and queue button, the
  message after the tool result of the step, its place in the chat, Retry without it, a message during the final
  answer as the next request, × and ↑, Stop puts it back); mock model flows `QUEUETEST`, `QUEUEFINAL`/`QUEUEFOLLOW`,
  `QUEUESTOP` and the delay marker `SLOWQUEUE`.
- In-IDE self test mode `QUEUE-LLM`: the configured model in PL/SQL Developer with a message queued during a lookup
  (its own table `PDA_QUEUE_STAFF`, dropped afterwards), one queued during an answer without tools, and Stop.
- Memory: `Agent/Memory.cs` (`MemoryStore`: file, named mutex, atomic writes, retention, prompt sections, similarity
  check) and `Agent/Tools/MemoryTools.cs` (`save_memory`); settings `MemoryEnabled` (default on) and
  `MemoryRetentionDays` (default 0), also in the team settings. Harness group `MemoryChecks` (20 checks) with mock flows
  `MEMSAVE`, `MEMSIMILAR`, `MEMFINAL`, `MEMFORGET`, `MEMUSE`. In-IDE self test mode `MEMORY-LLM` (remember, merge, use
  in a new chat, forget); it refuses to run unless `PLSQLDEVAGENT_DATA` points to a test folder.
- `/skill`: `Agent/SkillCommand.cs` (resolve and pull, list, install; `CommandException` ends a request with a plain
  message); `RemoteSkills.Fetch` downloads into any folder. Harness groups `SkillCommandChecks` (11 checks) and
  `AskUserChecks` (5 checks: the rules, an answer typed into the input box, the nudge after a question in the text;
  mock flow `ASKTEXT`). In-IDE self test mode `ASK-LLM`: duplicate customers and two matching procedures, question
  cards answered with their first option.

### Tested

- Harness (simulated IDE, scripted model): 341 checks passed; German run 21 checks passed.
- PL/SQL Developer 17 with gemma4:31b (Ollama) and Oracle 23ai Free:
  - the regular in-IDE self test: 204 tool tests passed;
  - `QUEUE-LLM`: 8 checks passed. The first run showed that the model treated "Also tell me …" as the new task and
    dropped the original question from its answer; the note in front of a queued message now says that the original
    request still applies, and the model answered both;
  - `MEMORY-LLM`: 5 checks passed – two facts saved as two entries, an addition merged into the existing entry with
    `replaces`, the convention used unasked in a new chat, one entry forgotten on request;
  - `ASK-LLM`: before the fix 0 of 2 scenarios asked (the model kept the lowest id silently and changed both
    procedures); after it 2 of 2 asked with `ask_user` – the procedures from the rules alone, the duplicates after the
    permission nudge.
- Not tested with DeepSeek.

## 0.7.0 – 2026-11-26

Two things that make PL/Pilot a team tool: skills, and one configuration for everybody.

### New

- **Skills.** Instructions for one kind of task – a release script, a review against your checklist, tests the way
  your team writes them – as a folder with a `SKILL.md` (name and description at the top, then the instructions;
  examples or references may sit next to it). It is the format other AI coding tools use, so existing skills work.
  The system prompt lists only the names and descriptions; the agent loads a skill with the new tool `load_skill`
  when a request matches it, and reads the skill's other files the same way (only inside the skill's folder).
  Start a skill yourself with `/name` (`/release-script ticket 4711`): its instructions go with your message, the
  chat shows what you typed.
  - Read from `PlugIns\PlsqlDevAgent\skills` (shipped with the plug-in), the folders under *Settings → Skills*
    (several separated by `;`, e.g. a network share), `%APPDATA%\PlsqlDevAgent\skills` and `.plsqlagent\skills` in
    the project folder (also `.claude\skills`, `.opencode\skill(s)`, `.agents\skills`).
  - The settings list every skill with its source and a checkbox to switch it off; *Use skills* switches all of
    them off. *New Skill…* creates one from a template (English or German) in the first skills folder or your
    personal one; *Edit* and *Folder* open an existing one. Skills with a broken header are shown with the reason.
  - **Skills from an internal web server:** an entry under *Skills* may be an `http(s)://` address of a zip file
    with skill folders (e.g. a zipped repository), of an index `skills.json` listing the files, or of a single
    `SKILL.md`. PL/Pilot keeps a local copy (`%APPDATA%\PlsqlDevAgent\skills-cache`), refreshes it every 15 minutes
    and when the settings open, and uses the last copy while the server is down; the settings show the state of
    each address. Optional *Send Windows login to skill servers*; paths leaving the skills are refused. With the
    address in the team `settings.json`, every colleague gets the team's skills.
- **Company rules can be switched off** with *Use company rules* (also the ones in the plug-in's rules folder).
- **Share your settings with the team** (*Settings → Team Settings*):
  - *Export…* saves the settings shown in the page as a JSON file: only the values that differ from the built-in
    defaults, never the API key, MCP headers, project folder, window position or developer tools.
  - *Import…* fills the page from such a file; *Save* keeps it.
  - Shipped as `PlugIns\PlsqlDevAgent\settings.json`, the file sets the **defaults of everyone** who uses that
    installation: `install.ps1` copies a `settings.json` lying next to it (or `-Settings <file>`). Users keep their
    own changes, and every value they did not change follows the file, also when it is updated later. A user
    whose model is set by the team file is not sent to the settings on the first start.
  - The section shows which team file is in use and which values it sets.

### Changed

- `config.json` now stores only your own changes (the values that differ from the built-in defaults and the team
  settings). An existing file is read as before; its values that equal the built-in defaults count as "not
  changed" from now on, so a team file applies to them.

### For developers

- Harness: 290 checks; new groups `SkillsAndTeamSettingsChecks` (30 checks: skills in the settings and the system
  prompt, `load_skill` including a path outside the skill, `/name`, switching skills and rules off, New Skill,
  export, import, team defaults, an old `config.json`) and `RemoteSkillsChecks` (15 checks against a small web
  server, `MockSkillsServer`: zip, index and single `SKILL.md`, the copy while the server is down, refused paths in
  an index and a zip, HTTP 401 and 404); test hooks `PLSQLDEVAGENT_TEAM_SETTINGS` and `ChatForm.FileDialogPathForTest`.

### Tested

- Harness (simulated IDE, scripted model): 290 checks passed; German run 21 checks passed (new: skills, rules
  switch and team settings in German).
- Not tested against a real web server with Windows authentication (IIS/NTLM).
- Not tested yet in PL/SQL Developer and not with a real model: whether DeepSeek or gemma load a matching skill
  on their own.

## 0.6.1 – 2026-11-25

Fixes in how the agent works through a request, found while recording a demo with a local model.

### Fixed

- **The task list follows the work.** Models tended to tick off every task only at the very end. After a change – or
  three steps without an update – PL/Pilot now reminds the model in the newest tool result to update the list together
  with its next step (no extra model turn).
- **No repeated final answer.** When the model writes its summary and ticks off the last task in the same response,
  the request ends there. Before, the model was asked once more and repeated the whole summary.
- **"I'll start by reading the ticket." – and nothing happened.** A short answer that only announces the next step,
  without a tool call, is now continued automatically (setting *Auto Continue*, with a notice in the chat).
- **No loop after a cut-off tool call.** A tool call cut off by *Max tokens* is not executed and no longer counts as
  progress, so "I will do X" after it is continued at most once instead of up to five times.
- **Compiling a local file no longer asks where changes go.** `compile_plsql` from the editor window of a project file
  (or with `file`) puts exactly that file into the database, so the question "database, local files or both?" is not
  asked (unless you chose *Local files* in this chat). If the window has unsaved changes, the agent tells you to save
  it, so that the file matches the database.
- **Clearer context window notice:** "Context window for gemma4:31b-32k set to 32,768 tokens (was 262,144). Source:
  Ollama, model loaded." It used to read as if Ollama were the model.

### For developers

- Self-test mode `PLAY:<prompt>` for screen recordings of a demo: closes restored windows, runs a SQL file in a SQL
  window (`PLSQLDEVAGENT_AUTOTEST_PLAY_SQL`; PL/SQL Developer's error dialog is shown and answered with *No*),
  optionally opens a file (`…_PLAY_OPEN`), types the prompt visibly, approves each card after a pause
  (`…_PLAY_PAUSE_MS`, default 3000), answers questions (`…_PLAY_ANSWER`), runs the SQL file again and leaves PL/SQL
  Developer open.
- MCP test server: `MCP_DATA` loads more tickets and commits from a JSON file.
- Harness: 245 checks (new: announced steps, task list note, final answer with the completed task list, no loop after
  a cut-off call, compiling a local file without the question).

### Tested

- Harness (simulated IDE, scripted model): 245 checks passed.
- In PL/SQL Developer 17 against Oracle 23ai, with gemma4:31b (Ollama, 32k context), company rules and an MCP ticket
  server, a demo request (read the ticket over MCP, change the package, compile, test, comment on the ticket):
  - Earlier runs found the problems: tasks ticked off only at the end, a repeated summary (in two runs), and one run that
    stopped after "Ich beginne damit, das Ticket AUF-4711 zu lesen" without a tool call.
  - Three runs with all fixes: the task list was updated step by step (e.g. 0/6 → 1/6 → 2/6 → 3/6 → 4/6 → 5/6 → 6/6), the final
    answer appeared once, and the fixed package was correct in the database (checked after the first and the last run).
  - Two of them with the project folder: the agent found and opened the local file itself, changed it in the editor and
    compiled it without the "where do changes go?" question. In one run the model then wrote the file itself, which
    asked that question after all; the note to the model now says not to do that.
- The new wording of that note was not run with a model again.

## 0.6.0 – 2026-11-25

This release fixes what got in the way in daily work: large packages that could not be changed, a frozen PL/SQL
Developer while helper agents ran, and an agent that lost track when you switched windows. It also adds a switch your
DBA will like: no parallel execution on the database.

### Highlights

- **Packages of any size:** the agent changes a 4,000-line package by sending only the changed lines, and compiles
  code straight from the editor window – it no longer has to write whole packages into its answer.
- **Keep working while the agent works:** switch to another window – the agent stays with the window of your request
  and changes it in the background; your window stays in front.
- **No more frozen IDE:** PL/SQL Developer keeps reacting while helper agents run, even when the agent shares your
  database session.
- **No parallel execution** (new setting, on by default): the agent's SQL runs serially and takes no parallel
  execution servers from the database.
- **Shorter approval cards:** a compile of an existing unit shows only what changes, not the complete code.

---

### New: changing large packages

Until now, changing a 4,000-line package failed. To compile it, the model had to write the complete package into a
single tool call – far more than its output limit (*Max tokens*, 8,192 by default). The call was cut off and not
executed, and the complete code could end up in the chat.

- **`edit_object_source`** (new tool): changes a package, package body, procedure, function, trigger, type or type
  body in the database by exact replacements – the model sends only the changed lines. PL/Pilot reads the current
  source from the database, applies the changes, shows the diff for your approval and compiles the result like
  before: previous version backed up, compiler settings kept, errors and warnings reported. Without an object type a
  package or type is changed where the edits match (specification or body). Changing one line in a 4,002-line
  package body takes about half a second including compilation.
- **`compile_plsql`** now takes the code in one of three ways: from the editor window of the request
  (`from_editor`, e.g. after `edit_editor`), from a file of the project folder (`file`), or as text (`source`, for new
  or short units).
- **Approval cards show a diff:** compiling a unit that already exists shows the changes against the database version
  (*Open Diff* shows both versions in PL/SQL Developer). The card used to show the complete code, so a large package
  filled the chat. New units are still shown in full.
- **Cut-off tool calls** are no longer executed. The chat shows only their beginning together with a notice, and the
  model is told to use the tools above. If the model server returns a cut-off call as plain text (DeepSeek's template
  tokens such as `<｜tool▁calls▁begin｜>`), that text is hidden instead of appearing as the answer.

### New: the agent keeps its editor window

The agent now works on the window that was active when you sent your request – or on the window it opened itself
(`open_object`, `open_new_window`, `open_file_in_ide`). If you switch to another window while the agent is still
planning or editing, it carries on with its window in the background and your window stays in front. The window is
found again by its editor and, if needed, by the object or file it shows. If you close it, the agent says so instead
of writing into another window. In its answers the agent names the window by its object or file ("the package body
EMP_API"), not as "the active window".

This applies to reading and editing the editor text, the selection, the result grid and `compile_plsql` from the
editor.

### New: setting "No parallel execution"

On a shared development database with few CPU cores, one parallel query takes CPU from everybody. With
*Settings → Safety → No Parallel Execution* (on by default):

- the agent's own database session runs `ALTER SESSION DISABLE PARALLEL QUERY / DML / DDL`; switching the setting off
  restores Oracle's defaults;
- every query and DML statement of the agent gets a `NO_PARALLEL` hint, and `PARALLEL` hints the model writes are
  removed (also in subqueries, never inside string literals) – including the statements `measure_sql`,
  `explain_plan` and the runtime estimate run;
- `ALTER SESSION ENABLE/FORCE PARALLEL` is refused, and the model knows that parallel execution is off.

If the agent shares your own session (*Separate session* off), PL/Pilot does not change your session; the hints
still apply.

### Fixed: PL/SQL Developer froze while helper agents ran

The freeze happens when the agent has **no database session of its own** – the PL/Pilot setting *Separate session*
is off, or PL/SQL Developer runs in *Single session* mode. Then every statement of the agent runs on PL/SQL
Developer's main thread, and helper agents send statements almost without pause. PL/SQL Developer handled the
agent's queued work before keyboard, mouse and screen updates, so it could not react at all.

- PL/SQL Developer now handles input and screen updates between the agent's statements. Measured with three
  helper-like loops for 12 seconds: before, the IDE could not react for the whole 12 seconds; now the longest pause was
  0.2 seconds.
- A notice in the chat says once that the agent has no session of its own, and how to change that.
- While the agent works, `agent.log` records every time PL/SQL Developer does not respond for more than 2 seconds,
  together with what kept it busy.

With its own session (the default), the agent's SQL runs in the background and helper agents do not slow down
PL/SQL Developer at all (measured: longest wait 1 ms).

### Fixed: the progress spinner kept restarting

The spinner under the input jumped back to its start with every update. It now turns smoothly for the whole request.

### Upgrade notes

- **Version 0.6.0.** Install as before; settings and chats are kept.
- **No parallel execution is on after the update.** Switch it off under *Settings → Safety* if you want the agent's
  queries to use parallel execution.
- **If PL/SQL Developer becomes unresponsive while the agent works,** turn on *Separate session* (*Settings → Safety*)
  and set PL/SQL Developer's session mode to *Multi session* or *Dual session* (*Preferences → Oracle →
  Connection*). PL/Pilot shows a notice in the chat when this applies.
- You do not need to raise *Max tokens* for large packages.

### Known limitations

- Without a session of its own the agent's SQL still runs on PL/SQL Developer's main thread: a single long statement
  blocks the IDE for as long as it runs. Only the separate session avoids that.
- `edit_object_source` needs the changed lines exactly as stored in the database; the model reads them with
  `get_object_source` first. Wrapped (encrypted) units cannot be changed.
- Unsaved SQL windows without a file are told apart only by their editor; the agent describes all of them as
  "SQL window".
- In one of three test runs with a real model, the agent's program window came to the front after an edit. A second
  window of the same package was open from an earlier step. This did not happen again, and the direct tests always
  pass.
- Parallel execution could only be checked on Oracle 23ai Free, which has no parallel servers: the tests confirm
  the statements Oracle received (all with `NO_PARALLEL`), not prevented parallel execution itself. On your database:
  `v$session.pq_status` of the agent's session shows `DISABLED`.

### Tested

- Harness (simulated IDE, scripted model): 239 checks passed, including the new ones for switching windows during a
  request, compiling from the editor, `edit_object_source`, cut-off tool calls and "No parallel execution".
- In PL/SQL Developer 17 against Oracle 23ai:
  - SQL-ONLY: 48 checks passed.
  - ANALYSIS-ONLY: 80 checks passed.
  - Editor windows and large units: 15 checks passed (reading and writing a window in the background, including a
    4,002-line package body).
  - No parallel execution: 8 checks passed.
  - Freeze measurement: the numbers above.
- Real model (gemma4:12b via Ollama): it changed one procedure of a 4,002-line package body without sending the
  package, with a 4-line diff in the approval card, and edited its program window while another window was in front.
  All three checks passed in the final run.
- New self-test modes for developers: `FREEZE-MEASURE`, `WINDOW-ONLY`, `BIGUNIT-LLM`, `PARALLEL-ONLY`; the harness
  runs a single group of checks with `HARNESS_ONLY=<group>`.

## 0.5.0 – 2026-11-23

This release is about working in large, complex databases with many schemas and tens of thousands of objects.
The agent should get the picture in fewer, larger steps, stay focused on the task, show what it is doing, and know
about your local source files.

### Highlights

- **Object dossiers:** one tool call (or one `@mention`) gives the model an object together with its neighbourhood.
- **Size limits follow the context window:** models with a large context window (e.g. 1M tokens) can finally use it.
- **Active window chip:** the window you have open no longer confuses the agent, and you can cross it out.
- **Live progress:** a status line with what the agent is doing and for how long, durations per tool call, and a
  summary per answer.
- **Local source files:** the project folder (with sub folders per schema) is indexed; PL/Pilot asks whether a change
  goes to the database, the local files or both.
- **Working method:** fixed rules for goal-oriented work in few, large steps, a strategy for large databases, and a
  reminder when the agent only keeps looking things up.

---

### New: object dossiers (`explore_objects`)

A new tool returns a large, structured dossier of several objects in **one call**, instead of a dozen slow
look-up round trips:

- **PL/SQL units:** the complete specification and body.
- **Tables:** columns with comments, keys, indexes, size, triggers (with source) and the tables that reference
  them (incoming foreign keys).
- **Views:** columns and query.
- **Uses:** the tables and views an object uses (described compactly with columns, keys and comments) and the
  specifications of the packages it calls.
- **Used by:** the objects that use it, with the source lines that name it; lines that write a table are marked
  `(writes)`.
- **Data model:** with `depth` 2–3 the dossier follows foreign keys further.
- **Local files:** the object's files in the project folder and whether they are identical to the database version.

Dictionary queries are batched, so a dossier costs a few dozen small queries however many neighbours there are.
No table data is read. Whatever does not fit the size limit is listed by name at the end.

**`@mentions`** of database objects now attach one combined dossier of all mentioned objects (shared size limit,
related objects described once) instead of only source or a table description.

### New: size limits follow the context window

The old fixed limits (40,000 characters per tool result, 300,000 characters before older results were shortened)
were sized for a 128k model. With a 1M model, large packages needed several reads and earlier results were deleted
with "call the tool again if needed", which made the model read the same things again.

| Limit | 128k model | 1M model |
|---|---|---|
| One tool result | 40,000 characters (as before) | ~147,000 characters |
| Conversation before old results are shortened | 300,000 characters (as before) | ~1.9M characters |
| One object dossier | ~73,000 characters | 400,000 characters |

New settings (Settings → Server): **Limits Follow Context Window** (on by default), **Max Tool Result**,
**Conversation Budget**, **Object Dossier** (0 = automatic). The configured values are the minimum; the settings page
shows the limits in effect.

### New: the active window, and how to exclude it

- The window you have open in PL/SQL Developer is shown above the input.
- The agent is told it **may be unrelated** to the request and reads it only when the request is about it. The default
  prompt no longer tells the agent to read the active editor for every request.
- **Click the window to cross it out:** the agent then does not see it, and the editor tools refuse to read or change
  it. This is remembered per window (also in new chats) until you click it again.

### New: live progress and timers

- **Status line under the input** while the agent works: what it is doing right now (waiting for the model,
  thinking – with its latest thought –, writing, running a tool – with the steps of helper agents –, waiting for your
  approval or answer) and for how long, plus the step, the total time of the request and the tokens generated so far.
- **Every tool call** shows its duration.
- **Every answer** ends with a summary, e.g. *Worked 1:23 · 5 model turns · 7 tool calls*.
- Before tool calls the agent is asked to write one sentence saying what it does next and why.

### New: local source files in the project folder

Point **Settings → Project folder** at the folder with your local source files (the ones you commit to version
control). Sub folders – for example one per schema – are included.

- **Index:** PL/Pilot records which file contains which database object and in which lines, from the `CREATE`
  statements. The schema comes from the statement, or else from the nearest folder named like a schema. Files are read
  again only when they change.
- **`find_object_files`:** lists every local file of an object (e.g. specification and body file) and whether it is
  identical to the database version or how many lines differ; without names it gives an overview per folder.
- **Database, local files or both?** The first time in a chat the agent changes an object that also has local files
  (compiling it, editing its database window, or editing one of its files), PL/Pilot asks you:
  - **Database** – as before.
  - **Local files** – database changes are refused; the agent gets the list of every affected file and changes them
    with `edit_file` (on disk, with diff approval and undo).
  - **Both** – the database change goes through, and the agent is told which files to change as well.

  The choice holds for the chat and is shown above the input (*Changes: Local files*); click it to be asked again.
- **`ask_user`:** a new general tool for questions only you can decide, shown as a card with answer buttons and a
  text field. Your click goes straight back to the running request.

### New: working method and strategy for large databases

New fixed rules (they apply also when you replaced the base prompt):

- **Goal first:** define what "done" means and stop investigating as soon as the task can be completed reliably.
- **Few, large, purposeful steps:** request everything the next decision needs in one response; one broad read instead
  of several narrow ones; complete changes compiled once; one verification per task.
- **Efficient thinking:** short reasoning aimed at the next decision; no re-deriving known facts; a different approach
  after two failures.
- **Large databases:** start from the named objects and follow real references; locate with one targeted search before
  reading; learn the naming conventions; qualify other schemas and restrict queries; hand broad questions to parallel
  helper agents; keep track of what is established; explore only as far as the task needs; mind dynamic SQL.
- **Focus reminder:** after 10 model turns in a row that only looked things up, the agent is reminded to check what is
  still missing and act. A notice in the chat shows when this happens (at most twice per request).

### Other changes

- When a request involves objects the agent has not seen yet, its first database call is `explore_objects` with all of
  them; a pasted error stack still goes to `resolve_error_stack` first, a column impact question to
  `find_dependencies` with `column`.
- Helper agents (`run_subtask`) get the new rules in short form; with their own model they get dossiers within the
  normal tool result limit.
- `list_objects` and `search_source` over all schemas leave out the same list of Oracle's own schemas.

### Upgrade notes

- **Version 0.5.0.** Install as before; settings and chats are kept.
- Existing `config.json` values for the limits stay valid; with *Limits Follow Context Window* on they are the minimum.
- If you **replaced the base system prompt**, remove a sentence like "Read the active editor (get_editor_text)" from it –
  the fixed rules now say the opposite.
- If your model server supports a reasoning setting (e.g. `{"reasoning_effort": "low"}`), you can add it under
  *Settings → Extra request JSON* to shorten thinking further.

### Known limitations

- On a database with cold dictionary statistics, the first query on `ALL_CONSTRAINTS` / `DBA_CONSTRAINTS` takes about
  0.5 s to parse (the plug-in interface has no bind variables). A table dossier then needs a few seconds; the time is
  logged in `agent.log` (`Dossier of …: … ms`).
- Unsaved SQL windows without a file count as one window when crossed out.
- The index reads common SQL/PL/SQL extensions (`.sql`, `.pks`, `.pkb`, `.pck`, `.spc`, `.bdy`, `.prc`, `.fnc`, `.trg`,
  `.typ`, `.tps`, `.tpb`, `.vw` and a few more) up to 5 MB per file; a unit ends at its `/` line, the next `CREATE` or
  the end of the file. The comparison with the database covers PL/SQL units, not table or view DDL.
- Local files are changed on disk only; a file that is open in PL/SQL Developer is not reloaded there.
- Small local models follow some rules only partly (e.g. gemma4:12b does not write the sentence before tool calls and
  sometimes picks `explore_objects` instead of `find_dependencies`); the plug-in-side features (asking about local
  files, the focus reminder, the limits) do not depend on the model.

### Tested

- Harness (simulated IDE, scripted model): 224 checks passed.
- Full in-IDE self test against Oracle 23ai on the final build (including the new dossier checks): 204 checks passed.
- Real model (gemma4:12b via Ollama): 14 of 15 tool-choice checks passed, including "first call is `explore_objects`"
  and the local-files scenario (asked, body file changed, database unchanged); the failing check (column impact
  → `find_dependencies`) fails with this model on 0.4.1 as well.
