# Security

PL/Pilot lets a language model act inside PL/SQL Developer with your database privileges. Please read
the safety model in the [README](README.md#safety-model) before you use it on databases that matter.

## Reporting a vulnerability

Please **do not open a public issue** for security problems. Use GitHub's private
[*Report a vulnerability*](https://github.com/lucahascher/PL-Pilot/security/advisories/new) form instead.
Include the PL/Pilot version (*Settings → About*), the PL/SQL Developer and Oracle versions and the steps
to reproduce. You will get an answer as soon as possible; fixes are released as a new version.

Especially welcome: ways to make the agent change data, code or files **without** an approval card,
to get around the production guard or the read-only modes, to run script in the chat window, or to leak
data or credentials.

## Security model in short

- Every change (editor, files, compile, DML/DDL) needs the user's approval. Destructive and hard-to-review
  statements (DROP/TRUNCATE/DELETE also inside PL/SQL, COMMIT and ROLLBACK, dynamic SQL, privileges, jobs,
  UPDATE without WHERE, PL/SQL in queries, logon triggers) and writes to git/IDE/agent configuration always
  ask, even with the auto-approve settings. *Always Allow* covers only the same kind of change of the same
  object (e.g. UPDATE of EMP, compiling EMP_API) for the rest of the chat.
- Connections matching configurable patterns (connection text or the database's own names) are read-only
  for the agent; Plan mode and the read-only setting remove all changing tools.
- Approvals belong to the connection they were shown for: a connection change withdraws open database approvals, and
  a change is pinned to the session it was checked for (its statements are refused after a connection change, also
  one that was approved and still waited). After an approval the guard and the mode are checked again.
- The agent uses a separate database session; uncommitted changes are shown with Commit / Rollback. Without a session
  of its own (PL/SQL Developer's single session mode, or *Separate session* off) it does not change the database,
  because its DDL would commit the user's open transaction – unless *Database changes in the main session* is on.
- The file tools stay inside the project folder: paths through junctions or symbolic links in it are refused, and
  listings and searches skip links.
- The connection password is never read. The API key is stored encrypted with Windows DPAPI.
- The chat page runs only its own script (Content-Security-Policy with a per-load nonce); everything the
  model or the database returns is escaped.
- PL/Pilot sends data only to the LLM endpoint you configure and has no telemetry. MCP servers you add
  receive the arguments of the tool calls the agent makes there.
- MCP servers are reached over HTTP only; the plug-in starts no processes. On a server the user adds, every tool
  is off until the user switches it on (as *Read* or *Changes data*). MCP tools that change data ask
  first and are removed in plan mode, read-only mode and on protected connections; tools marked destructive
  always ask. A tool set to *Read* runs without asking, so its arguments go to the server unasked: switch on only
  tools of servers you trust, and enforce permissions on the server. Their headers (tokens) are stored with DPAPI, and the Windows login is only sent to a server
  when that is enabled for it. A team `mcp.json` should not contain secrets (use `${env:NAME}` or per-user
  headers); the settings page never shows the header values of the team file. Resources attached with
  `@server:…` are marked as external data like tool results; prompts of a server (`/server:prompt`) become the
  user's own message, so only run prompts of servers you trust.
- Skills and company rules are instructions the model follows, like your own messages: only use skill and rule
  folders your team controls (anyone who can write to a shared skills folder can steer the agent of everyone who
  uses it). Scripts in a skill folder are never run, and `load_skill` reads only files inside the skill's folder.
  Skills from a web server are downloaded with the same certificate check and proxy settings as the LLM
  connection (use HTTPS), the Windows login is only sent when *Send Windows login to skill servers* is on, and
  paths in a zip file or index that would leave the local copy are refused.
- Exported settings and the team `settings.json` never contain the API key or MCP headers, and personal values
  in a team file (API key, window position, project folder) are ignored. A team file can still change safety
  settings (e.g. *Protected Connections*, auto-approve) for everyone who has not changed them, so keep it where
  only the team's administrators can write — like the plug-in folder itself.

## Known limitations

- **Read-only is not a hard guarantee.** It means the agent issues no changing statements. A query can
  still call existing functions that have side effects (autonomous transactions, network packages). On
  production use a database account with read-only privileges.
- **Prompt injection.** Text from the database, files, the editor or an external system (tickets, commit
  messages via MCP) can contain instructions for the model. MCP results are marked as external data and the
  model is told not to follow instructions in them, but that is not a guarantee. The approvals are the
  safety net: read what you approve, and keep the auto-approve settings off on important databases —
  especially with MCP servers connected (the settings warn about that combination).
- Statements that already run in the database cannot be interrupted by a plug-in; *Stop* only stops
  waiting for them.
