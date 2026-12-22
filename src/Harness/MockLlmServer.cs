using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace PlsqlDevAgent.Harness
{
    /// <summary>
    /// Tiny scripted OpenAI-compatible server (raw TCP, so no URL ACL / admin rights needed).
    /// Script: user message -> get_editor_text -> edit_editor -> run_query -> final markdown answer.
    /// </summary>
    internal sealed class MockLlmServer
    {
        private readonly TcpListener _listener;
        public int Port { get; }
        public int Requests;
        /// <summary>0.14.0 failure scenarios: how often each was requested (reset by the checks).</summary>
        public static int Err503Count, Err401Count, DropEarlyCount, DropMidCount, ErrToolJsonCount;
        /// <summary>The user message of the last request to summarize the steps of a request (compaction inside a request).</summary>
        public static string LastProgressSummaryInput = "";
        /// <summary>Requests that announced "Expect: 100-continue" (the client then waits before sending the body).</summary>
        public static int ExpectContinueRequests;
        /// <summary>0.16.0: requests to name a chat, and the material of the last one.</summary>
        public static int TitleRequests;
        public static string LastTitleMaterial = "";

        public MockLlmServer(int port)
        {
            Port = port;
            _listener = new TcpListener(IPAddress.Loopback, port);
        }

        public void Start()
        {
            _listener.Start();
            Task.Run(async () =>
            {
                while (true)
                {
                    var client = await _listener.AcceptTcpClientAsync();
                    _ = Task.Run(() => Handle(client));
                }
            });
        }

        private async Task Handle(TcpClient client)
        {
            using (client)
            using (var stream = client.GetStream())
            {
                // Read the header bytes up to CRLFCRLF, then exactly Content-Length body bytes.
                var header = new MemoryStream();
                var one = new byte[1];
                while (true)
                {
                    if (await stream.ReadAsync(one, 0, 1) == 0) return;
                    header.WriteByte(one[0]);
                    var h = header.GetBuffer();
                    long len = header.Length;
                    if (len >= 4 && h[len - 4] == '\r' && h[len - 3] == '\n' && h[len - 2] == '\r' && h[len - 1] == '\n') break;
                }
                var headerLines = Encoding.ASCII.GetString(header.ToArray()).Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
                var requestLine = headerLines[0];
                int contentLength = headerLines
                    .Where(l => l.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                    .Select(l => int.Parse(l.Substring(15).Trim())).FirstOrDefault();
                var buf = new byte[contentLength];
                int read = 0;
                while (read < contentLength) { int n = await stream.ReadAsync(buf, read, contentLength - read); if (n == 0) break; read += n; }
                var body = Encoding.UTF8.GetString(buf, 0, read);
                Interlocked.Increment(ref Requests);

                if (requestLine.StartsWith("GET") && requestLine.Contains("/models"))
                {
                    await WriteAll(stream, "HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nConnection: close\r\n\r\n" +
                        "{\"data\":[{\"id\":\"mock-deepseek\",\"max_model_len\":65536},{\"id\":\"mock-other\",\"max_model_len\":32768}]}");
                    return;
                }

                if (headerLines.Any(l => l.StartsWith("Expect:", StringComparison.OrdinalIgnoreCase))) Interlocked.Increment(ref ExpectContinueRequests);

                // 0.16.0: the plug-in asks for a name after a chat's first request. Answered before everything below: its
                // material quotes the request, which may carry their markers, and it is not recorded as the last request.
                // The answer has the extras models add (a label, quotes, bold, a final period, a second line).
                if (body.Contains("You name a chat between a user and PL/Pilot"))
                {
                    Interlocked.Increment(ref TitleRequests);
                    var material = (string)JObject.Parse(body)["messages"][1]["content"] ?? "";
                    LastTitleMaterial = material;
                    if (material.Contains("SLOWTITLE")) await Task.Delay(4000); // time for the next request to cut it short
                    var request = System.Text.RegularExpressions.Regex.Match(material, @"The user's request:\n(.*)").Groups[1].Value;
                    var words = string.Join(" ", request.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Take(4));
                    await WriteAll(stream, "HTTP/1.1 200 OK\r\nContent-Type: text/event-stream\r\nCache-Control: no-cache\r\nConnection: close\r\n\r\n");
                    foreach (var chunk in Final("Title: \"**Named – " + words + ".**\"\nA second line that is no part of the name"))
                        await WriteAll(stream, "data: " + chunk.ToString(Formatting.None) + "\n\n");
                    await WriteAll(stream, "data: [DONE]\n\n");
                    return;
                }

                // 0.14.0 – a server that fails: busy twice (503, then fine), rejects the request (400), drops the connection
                // before anything arrived (DROPEARLY) or in the middle of the answer (DROPMID); each only on the first attempts
                if (body.Contains("ERR503") && Interlocked.Increment(ref Err503Count) <= 2)
                {
                    await WriteAll(stream, "HTTP/1.1 503 Service Unavailable\r\nContent-Type: application/json\r\nRetry-After: 1\r\nConnection: close\r\n\r\n" +
                                           "{\"error\":{\"message\":\"model is overloaded\"}}");
                    return;
                }
                // (401, not 400: a 400 makes the client try once more without stream_options and stop asking for usage data)
                if (body.Contains("ERR401"))
                {
                    Interlocked.Increment(ref Err401Count);
                    await WriteAll(stream, "HTTP/1.1 401 Unauthorized\r\nContent-Type: application/json\r\nConnection: close\r\n\r\n{\"error\":{\"message\":\"invalid API key ERR401\"}}");
                    return;
                }
                // Ollama, when the model wrote a tool call with broken JSON arguments (seen with gemma4:12b)
                if (body.Contains("ERRTOOLJSON") && Interlocked.Increment(ref ErrToolJsonCount) == 1)
                {
                    await WriteAll(stream, "HTTP/1.1 500 Internal Server Error\r\nContent-Type: application/json\r\nConnection: close\r\n\r\n" +
                        "{\"error\":{\"message\":\"invalid arguments in call to tool \\\"edit_object_source\\\": invalid character ']' looking for beginning of value\\nrepair failed to produce valid JSON arguments\"}}");
                    return;
                }
                if (body.Contains("DROPEARLY") && Interlocked.Increment(ref DropEarlyCount) == 1)
                {
                    await WriteAll(stream, "HTTP/1.1 200 OK\r\nContent-Type: text/event-stream\r\nConnection: close\r\n\r\n");
                    return;
                }
                if (body.Contains("DROPMID") && Interlocked.Increment(ref DropMidCount) == 1)
                {
                    await WriteAll(stream, "HTTP/1.1 200 OK\r\nContent-Type: text/event-stream\r\nConnection: close\r\n\r\n");
                    foreach (var chunk in Text("FIRST-PART of the answer"))
                        await WriteAll(stream, "data: " + chunk.ToString(Formatting.None) + "\n\n");
                    return;
                }
                // the second step of STALE1 is slow: time to press Stop while the request has open tasks
                // (a request the client gave up on meanwhile is not answered: recorded this late, it would look like the newest one)
                if (body.Contains("STALE1") && !body.Contains("STALE2") && body.Contains("tool_call_id"))
                {
                    await Task.Delay(10000);
                    try { if (client.Client.Poll(0, SelectMode.SelectRead) && client.Client.Available == 0) return; }
                    catch (Exception) { return; }
                }
                if (body.Contains("Task: PARALLEL research")) await Task.Delay(1500); // a slow model answer for the helpers
                if (body.Contains("SLOWAFTERTOOL") && body.Contains("tool_call_id")) await Task.Delay(5000); // time to press Stop after a tool call
                if (body.Contains("SLOWMODEL")) await Task.Delay(1500); // time to switch windows while the request runs
                if (body.Contains("SLOWQUEUE") && !body.Contains("tool_call_id")) await Task.Delay(3000); // time to queue messages during the first step

                await WriteAll(stream, "HTTP/1.1 200 OK\r\nContent-Type: text/event-stream\r\nCache-Control: no-cache\r\nConnection: close\r\n\r\n");
                foreach (var chunk in Script(JObject.Parse(body)))
                {
                    await WriteAll(stream, "data: " + chunk.ToString(Formatting.None) + "\n\n");
                    await Task.Delay(25);
                }
                await WriteAll(stream, "data: [DONE]\n\n");
            }
        }

        private static System.Collections.Generic.IEnumerable<JObject> Final(string text)
        {
            foreach (var c in Text(text)) yield return c;
            yield return Delta(new JObject(), "stop");
        }

        private static JObject Tasks(params string[] statusAndContent)
        {
            var arr = new JArray();
            foreach (var s in statusAndContent) { var p = s.Split('|'); arr.Add(new JObject { ["content"] = p[1], ["status"] = p[0] }); }
            return new JObject { ["tasks"] = arr };
        }

        /// <summary>Scripted flows for long tasks, sub-tasks and plan mode (null = default script).</summary>
        private static System.Collections.Generic.IEnumerable<JObject> Flow(JArray messages, string system, string request, JObject last)
        {
            string role = (string)last["role"];
            var calls = messages.OfType<JObject>().Where(m => m["tool_calls"] != null).SelectMany(m => m["tool_calls"]).Select(c => (string)c["function"]["name"]).ToList();
            int taskUpdates = calls.Count(c => c == "update_tasks");

            // the steps of the current request are compacted (0.14.0)
            if (system.StartsWith("You summarize the progress"))
            {
                LastProgressSummaryInput = (string)messages[1]["content"] ?? "";
                return Final("PROGRESS-SUMMARY: the agent read the IDE context several times; nothing is changed yet.");
            }
            if (system.StartsWith("You summarize")) return null;
            if (system.StartsWith("You are a research helper"))
            {
                var task = (string)messages[1]["content"] ?? "";
                // helpers that run exactly the same (slow) query at the same time
                if (task.Contains("SAMEQUERY"))
                    return role == "user"
                        ? ToolCall("sq_1", "run_query", new JObject { ["sql"] = "select owner, count(*) from pda_slow_objects group by owner" })
                        : Final("Findings: " + ((string)last["content"] ?? "").Replace("\n", " "));
                int p = task.IndexOf("PARALLEL research ", StringComparison.Ordinal);
                var label = p >= 0 ? " for " + task.Substring(p + 18, 1) : "";
                return role == "user"
                    ? ToolCall("sub_1", "search_source", new JObject { ["text"] = "EMP" })
                    : Final($"Findings{label}: table EMP is used in EMP_API.list_emps (line 4).");
            }

            // 0.14.0: failures of the server (see Handle), open tasks of an earlier request, compaction inside a request
            var lastContent = (string)last["content"] ?? "";
            if (request.Contains("DROPMID"))
                return role == "user" && lastContent.StartsWith("[auto-continue] The connection to the model broke off") ? Final("REST-OF-ANSWER") : Final("Answer complete.");
            if (request.Contains("DROPEARLY")) return Final("RECOVERED-EARLY");
            if (request.Contains("ERR503")) return Final("ANSWER-AFTER-RETRY");
            if (request.Contains("STALE1"))
                return role == "user" ? ToolCall("stale_1", "update_tasks", Tasks("in_progress|Old step 1", "pending|Old step 2")) : Final("Old work done.");
            if (request.Contains("STALE2"))
                return role == "user" && lastContent.StartsWith("[auto-continue]") ? Final("RESUMED-OLD-TASKS") : Final("2 + 2 = 4.");
            if (request.Contains("STALE3"))
            {
                if (role == "user" && lastContent.StartsWith("[auto-continue]"))
                    return ToolCall("stale_3", "update_tasks", Tasks("completed|Old step 1", "completed|Old step 2"));
                return role == "tool" ? Final("All old steps done.") : Final("Working on the old steps.");
            }
            if (request.Contains("COMPACTSTEPS"))
                return request.Contains("<compacted_progress>") ? Final("FINISHED-AFTER-COMPACTION")
                    : ToolCall("cs_" + messages.Count, "get_editor_text", new JObject()); // the check fills the editor: large steps
            // (the note is a user message of its own, so the "request" seen here is the note)
            if (role == "user" && lastContent.StartsWith("[Note from PL/Pilot: the server could not parse the arguments")) return Final("RESENT-OK");

            // two read-only MCP lookups in one answer (they must run in parallel)
            if (request.Contains("MCPPARALLEL"))
                return calls.Contains("tickets__slow_lookup")
                    ? Final("Both lookups done.")
                    : ToolCalls(("mp_1", "tickets__slow_lookup", new JObject { ["key"] = "A" }), ("mp_2", "tickets__slow_lookup", new JObject { ["key"] = "B" }));

            // "TOOL: <name> <json>" lines: calls exactly these tools, one per answer in the given order, then answers "Done."
            var toolLines = System.Text.RegularExpressions.Regex.Matches(request, @"^TOOL: (\S+)[ \t]*(.*?)\s*$", System.Text.RegularExpressions.RegexOptions.Multiline);
            if (toolLines.Count > 0)
            {
                int called = messages.OfType<JObject>().Reverse().TakeWhile(m => (string)m["role"] != "user").Count(m => m["tool_calls"] != null);
                if (called >= toolLines.Count) return Final("Done.");
                var json = toolLines[called].Groups[2].Value;
                return ToolCall("tl_" + messages.Count, toolLines[called].Groups[1].Value, json.Length == 0 ? new JObject() : JObject.Parse(json));
            }

            // "EXECSQL: <statement>": runs exactly that statement with execute_sql
            var exec =System.Text.RegularExpressions.Regex.Match(request, @"EXECSQL: (.+?)\s*$", System.Text.RegularExpressions.RegexOptions.Multiline);
            if (exec.Success)
            {
                bool done = messages.OfType<JObject>().Reverse().TakeWhile(m => (string)m["role"] != "user").Any(m => m["tool_calls"] != null);
                return done ? Final("Done.") : ToolCall("es_" + messages.Count, "execute_sql", new JObject { ["sql"] = exec.Groups[1].Value });
            }

            // CUTTHINK: the output limit is reached while the model still thinks (no answer, no call); after the note to think
            // less it answers
            if (role == "user" && ((string)last["content"] ?? "").StartsWith("[auto-continue] Your thinking reached the output limit"))
                return Final("Decided without thinking it all through again: THINK-DONE.");
            if (request.Contains("CUTTHINK"))
                return Text("Let me consider every possible index for this query, one by one, very thoroughly. ", "reasoning_content")
                    .Concat(new[] { Delta(new JObject(), "length") });

            // the output limit cuts off a large tool call: as a broken tool call (CUTOFFCALL) or, like DeepSeek's server when it
            // cannot parse the cut-off call, as template text in the answer (CUTOFFTEXT); the second answer is normal
            if (role == "user" && request.StartsWith("[Note from PL/Pilot: your output reached the max_tokens limit"))
                return Final("I will change the package with edit_object_source instead.");
            if (request.Contains("CUTOFFCALL") || request.Contains("CUTOFFTEXT"))
            {
                if (role == "tool") return Final("I will change the package with edit_object_source instead.");
                var big = "create or replace package body emp_api is\\n" + string.Concat(Enumerable.Repeat("  procedure p is begin null; end;\\n", 300));
                if (request.Contains("CUTOFFCALL"))
                    return new[]
                    {
                        Delta(new JObject { ["tool_calls"] = new JArray { new JObject { ["index"] = 0, ["id"] = "cut_1", ["type"] = "function",
                            ["function"] = new JObject { ["name"] = "compile_plsql", ["arguments"] = "{\"source\":\"" + big } } } }),
                        Delta(new JObject(), "length"),
                    };
                return Text("I will compile the package now.").Concat(new[]
                {
                    Delta(new JObject { ["content"] = "<｜tool▁calls▁begin｜><｜tool▁call▁begin｜>compile_plsql<｜tool▁sep｜>{\"source\":\"" + big }),
                    Delta(new JObject(), "length"),
                });
            }

            // messages typed while the agent works: read after the step (QUEUETEST), the next request after a final answer
            // (QUEUEFINAL, then QUEUEFOLLOW), back in the input box after Stop (QUEUESTOP)
            if (request.Contains("TITLETEST")) return Final("TITLE-ANSWER: department 10 has 3 employees."); // 0.16.0 chat names
            // 0.16.0: a request that takes several steps without a task list – four lookups, then the answer
            if (request.Contains("PLANLATER"))
            {
                int lookups = calls.Count(c => c == "get_ide_context");
                return lookups < 4 ? ToolCall("pl_" + (lookups + 1), "get_ide_context", new JObject()) : Final("PLANLATER finished after four lookups.");
            }
            if (request.Contains("QUEUEFOLLOW")) return Final("Follow-up answered.");
            if (request.Contains("QUEUEFINAL")) return Final("First answer.");
            if (request.Contains("QUEUETEST") || request.Contains("QUEUESTOP"))
            {
                var lastText = (string)last["content"] ?? "";
                if (role == "user" && lastText.StartsWith("[Message from the user"))
                    return Final("Understood: " + (lastText.Contains("DEPT") ? "I checked DEPT as well." : "noted."));
                return role == "tool" ? Final("Checked EMP.") : ToolCall("qt_" + messages.Count, "run_query", new JObject { ["sql"] = "select count(*) from emp" });
            }

            // the model decides which rows to keep and asks permission in its text: the nudge makes it ask the choice instead
            if (request.Contains("ASKPERM"))
            {
                if (role == "user" && ((string)last["content"] ?? "").StartsWith("[auto-continue] You ended by asking whether"))
                    return ToolCall("ap_q", "ask_user", new JObject { ["question"] = "Welche Zeilen sollen bleiben?", ["options"] = new JArray("Die vollständigsten (empfohlen)", "Die ältesten") });
                if (role == "tool") return Final("Erledigt mit der gewählten Regel.");
                return Final("Ich lösche die Duplikate und behalte jeweils die kleinste ID.\n\n```sql\ndelete from t where id not in (select min(id) from t group by email)\n```\n\nSoll ich diese Löschung durchführen?");
            }

            // a model that answers every nudge by doing its look-up again and asking again: nudged once, then the request ends
            if (request.Contains("PERMREPEAT"))
            {
                if (role == "tool") return Final("Die Abfrage ist vorbereitet.\n\nSoll ich diese Löschung durchführen?");
                return ToolCall("pr_" + messages.Count, "get_ide_context", new JObject());
            }

            // a question written into the answer while tasks are open: the nudge asks for ask_user; the answer completes the tasks
            if (request.Contains("ASKTEXT"))
            {
                if (role == "user" && ((string)last["content"] ?? "").StartsWith("[auto-continue] You ended with a question"))
                    return ToolCall("ak_q", "ask_user", new JObject { ["question"] = "Variante A oder B?", ["options"] = new JArray("A (empfohlen)", "B") });
                if (taskUpdates >= 2) return Final("Fertig mit der gewählten Variante.");
                if (calls.Contains("ask_user")) return ToolCall("ak_t2", "update_tasks", Tasks("completed|Variante wählen", "completed|Umsetzen"));
                if (taskUpdates == 0) return ToolCall("ak_t1", "update_tasks", Tasks("in_progress|Variante wählen", "pending|Umsetzen"));
                return Final("Ich habe beide Varianten vorbereitet. Soll ich Variante A oder B nehmen?");
            }

            // memory across chats: MEMSAVE saves an entry; MEMSIMILAR saves a similar one and merges both when the result
            // points them out; MEMFORGET removes the first entry of the system prompt; MEMFINAL sends the final answer and
            // save_memory in one response (the request must end there); MEMUSE answers from the system prompt
            if (request.Contains("MEMUSE")) return Final(system.Contains("deploy.sql") ? "From memory: deploy.sql" : "Nothing in memory.");
            if (request.Contains("MEMSAVE") || request.Contains("MEMSIMILAR") || request.Contains("MEMFORGET") || request.Contains("MEMFINAL"))
            {
                var result = role == "tool" ? (string)last["content"] ?? "" : "";
                if (request.Contains("MEMSAVE"))
                    return role == "tool" ? Final("Saved.") : ToolCall("mem_" + messages.Count, "save_memory",
                        new JObject { ["memory"] = "Deployments: run deploy.sql from the share \\\\fs\\deploy, always in TEST first.", ["kind"] = "workflow" });
                if (request.Contains("MEMSIMILAR"))
                {
                    if (role != "tool")
                        return ToolCall("mem_" + messages.Count, "save_memory",
                            new JObject { ["memory"] = "Deployments run deploy.sql from the share, first in TEST, then in PROD with the release ticket.", ["kind"] = "workflow" });
                    if (!result.Contains("look like the same topic")) return Final("Merged.");
                    var ids = System.Text.RegularExpressions.Regex.Matches(result, @"\bm[0-9a-f]{6}\b").Cast<System.Text.RegularExpressions.Match>().Select(m => m.Value).Distinct();
                    return ToolCall("mem_" + messages.Count, "save_memory", new JObject
                    {
                        ["memory"] = "Deployments: run deploy.sql from \\\\fs\\deploy, first in TEST, then in PROD with the release ticket.",
                        ["kind"] = "workflow", ["replaces"] = new JArray(ids),
                    });
                }
                if (request.Contains("MEMFORGET"))
                    return role == "tool" ? Final("Forgotten.") : ToolCall("mem_" + messages.Count, "save_memory",
                        new JObject { ["remove"] = new JArray(System.Text.RegularExpressions.Regex.Match(system, @"\[(m[0-9a-f]{6}) ·").Groups[1].Value) });
                return role == "tool" ? Final("REPEATED SUMMARY MEMFINAL") : Text("Summary MEMFINAL-UNIQUE: the order test data is complete. " +
                        "ORDERS has 120 rows, ORDER_ITEMS 480, every order has at least one item and all prices are positive. The foreign keys " +
                        "are enabled and validated, the sequences start above the highest ids, and the test package ORD_TEST_API compiles " +
                        "without warnings. Next time the data can be reset with ORD_TEST_API.reset.")
                    .Concat(ToolCall("mem_" + messages.Count, "save_memory", new JObject { ["memory"] = "Test data for orders lives in schema ORD_TEST.", ["kind"] = "environment" }));
            }

            // a small model stuck in a loop, with a leaked template token (gemma: "<channel|>")
            if (request.Contains("LOOPTEST"))
                return Final("Let me check the packages.<channel|>\n" + string.Concat(Enumerable.Repeat("I will now recreate the packages.\n", 200)));

            // README demo: a realistic task from reading the editor to compiling
            if (request.Contains("list_emps is slow"))
            {
                var lastCallId = role == "tool" ? (string)last["tool_call_id"] : null;
                var lastName = messages.OfType<JObject>().Where(m => m["tool_calls"] != null).SelectMany(m => m["tool_calls"])
                    .Where(c => (string)c["id"] == lastCallId).Select(c => (string)c["function"]["name"]).FirstOrDefault();
                switch (lastName)
                {
                    case null:
                        return Text("The user wants list_emps to be faster. I will read the package body in the editor first.", "reasoning_content")
                            .Concat(ToolCall("demo_1", "get_editor_text", new JObject { ["with_line_numbers"] = true }));
                    case "get_editor_text":
                        return Text("list_emps selects every column of EMP but only prints ENAME. Let me check the table.", "reasoning_content")
                            .Concat(ToolCall("demo_2", "describe_object", new JObject { ["name"] = "EMP" }));
                    case "describe_object":
                        return Text("`list_emps` fetches all columns of `EMP` but only uses `ENAME`. I'll read just that column and sort the result.")
                            .Concat(ToolCall("demo_3", "edit_editor", new JObject
                            {
                                ["old_string"] = "    for r in (select * from emp e where e.deptno = p_deptno) loop",
                                ["new_string"] = "    for r in (select e.ename\n                from emp e\n               where e.deptno = p_deptno\n               order by e.ename) loop",
                            }));
                    case "edit_editor":
                        return ToolCall("demo_4", "compile_plsql", new JObject
                        {
                            ["source"] = "create or replace package body emp_api is\n  procedure list_emps(p_deptno in number) is\n  begin\n" +
                                         "    for r in (select e.ename\n                from emp e\n               where e.deptno = p_deptno\n               order by e.ename) loop\n" +
                                         "      dbms_output.put_line(r.ename);\n    end loop;\n  end list_emps;\nend emp_api;",
                        });
                    default:
                        return Final("**Done.** `list_emps` now reads only the column it prints, in a stable order:\n\n" +
                                     "```sql\nfor r in (select e.ename\n            from emp e\n           where e.deptno = p_deptno\n           order by e.ename) loop\n```\n\n" +
                                     "The package body **compiled without errors**. Once the table grows, an index on `EMP(DEPTNO)` would help as well.");
                }
            }

            if (request.Contains("Raise the salaries"))
            {
                bool done = messages.OfType<JObject>().Reverse().TakeWhile(m => (string)m["role"] != "user").Any(m => m["tool_calls"] != null);
                return done ? Final("Raised the salaries of department 10 by 10 %. The change is not committed yet.")
                    : Text("I'll update the salaries of department 10 in a single statement.")
                        .Concat(ToolCall("raise_1", "execute_sql", new JObject { ["sql"] = "update emp\n   set sal = round(sal * 1.1, 2)\n where deptno = 10", ["reason"] = "Raises the salaries of department 10 by 10 %, rounded to cents." }));
            }

            if (request.Contains("DMLTEST"))
            {
                bool done = messages.OfType<JObject>().Reverse().TakeWhile(m => (string)m["role"] != "user").Any(m => m["tool_calls"] != null);
                return done ? Final("Raised the salaries of department 10. The change is not committed yet.")
                    : ToolCall("dml_" + messages.Count, "execute_sql", new JObject { ["sql"] = "update emp set sal = sal * 1.1 where deptno = 10", ["purpose"] = "Raise salaries" });
            }

            if (request.Contains("REWINDTEST"))
            {
                var sinceUser = messages.OfType<JObject>().Reverse().TakeWhile(m => (string)m["role"] != "user").ToList();
                bool edited = sinceUser.Any(m => m["tool_calls"] != null);
                if (request.Contains("REWINDTEST one"))
                    return edited ? Final("Step one done.") : ToolCall("rw_one", "edit_editor", new JObject { ["old_string"] = "select *", ["new_string"] = "select e.empno" });
                return edited ? Final("Step two done.")
                    : ToolCall("rw_two", "edit_editor", new JObject { ["old_string"] = "where e.deptno = p_deptno", ["new_string"] = "where e.deptno = p_deptno and e.sal > 0" });
            }

            if (request.Contains("SAMEQUERY"))
                return calls.Contains("run_subtask")
                    ? Final("The helpers reported.")
                    : ToolCalls(new[] { "A", "B", "C" }.Select((x, i) => ("sq_" + i, "run_subtask", new JObject { ["task"] = "SAMEQUERY research " + x })).ToArray());

            if (request.Contains("PARALLEL"))
            {
                if (!calls.Contains("run_subtask"))
                    return ToolCalls(new[] { "A", "B", "C" }.Select((x, i) => ("pa_" + i, "run_subtask", new JObject { ["task"] = "PARALLEL research " + x })).ToArray());
                var order = messages.OfType<JObject>().Where(m => (string)m["role"] == "tool")
                    .Select(m => System.Text.RegularExpressions.Regex.Match((string)m["content"] ?? "", @"Findings for (\w)").Groups[1].Value);
                return Final("Parallel reports in order: " + string.Join(",", order) + ". " + string.Join(" ", Enumerable.Repeat("More text to stream.", 40)));
            }

            // needs seven automatic continuations: after each nudge one step (a tool call, so progress), then it stops with
            // open tasks again; after the seventh it ticks the tasks off and finishes
            if (request.Contains("MANYCONTINUES"))
            {
                int nudges = messages.OfType<JObject>().SkipWhile(m => !((string)m["content"] ?? "").Contains("MANYCONTINUES"))
                    .Count(m => (string)m["role"] == "user" && ((string)m["content"] ?? "").StartsWith("[auto-continue]"));
                if (role == "tool") return nudges >= 7 ? Final("All steps finished.") : Final("Step " + nudges + " done, more to do.");
                if (nudges == 0) return ToolCall("mc_0", "update_tasks", Tasks("in_progress|Step 1", "pending|Step 2"));
                return nudges >= 7 ? ToolCall("mc_" + nudges, "update_tasks", Tasks("completed|Step 1", "completed|Step 2"))
                    : ToolCall("mc_" + nudges, "get_ide_context", new JObject());
            }

            if (request.Contains("LONGTASK"))
            {
                if (role == "user" && last["content"].ToString().StartsWith("[auto-continue]"))
                    return ToolCall("lt_3", "update_tasks", Tasks("completed|Task A", "completed|Task B"));
                if (taskUpdates == 0) return ToolCall("lt_1", "update_tasks", Tasks("in_progress|Task A", "pending|Task B"));
                if (taskUpdates == 1) return ToolCall("lt_2", "update_tasks", Tasks("completed|Task A", "pending|Task B"));
                if (taskUpdates == 2) return Final("Task A is done. Should I continue with Task B?");
                return Final("All done: Task A and Task B are finished.");
            }

            // the model announces its next step and forgets the tool call; after the nudge it makes the call
            if (request.Contains("ANNOUNCETEST"))
            {
                if (role == "tool") return Final("Die Tabelle EMP hat 14 Zeilen.");
                return role == "user" && last["content"].ToString().StartsWith("[auto-continue]")
                    ? ToolCall("an_1", "run_query", new JObject { ["sql"] = "select count(*) from emp" })
                    : Final("Ich lese zuerst die Tabelle EMP.");
            }

            // task list, then a change without ticking off a task (the result carries the task note), then the final answer
            // together with the completed list in ONE response (the request must end there, without another model turn)
            if (request.Contains("TASKNOTETEST"))
            {
                if (taskUpdates == 0) return ToolCall("tn_1", "update_tasks", Tasks("in_progress|Change A", "pending|Check B"));
                if (!calls.Contains("execute_sql")) return ToolCall("tn_2", "execute_sql", new JObject { ["sql"] = "begin null; end;" });
                return Text("Zusammenfassung TASKNOTE-UNIQUE: Ich habe A geändert und B geprüft. " +
                            string.Join(" ", Enumerable.Repeat("Alles ist erledigt und überprüft.", 8)))
                    .Concat(ToolCall("tn_3", "update_tasks", Tasks("completed|Change A", "completed|Check B")));
            }

            if (request.Contains("SUBTASK"))
                return calls.Contains("run_subtask")
                    ? Final("Summary: the helper found EMP in EMP_API.list_emps.")
                    : ToolCall("st_1", "run_subtask", new JObject { ["task"] = "Find all usages of table EMP and report object and line." });

            if (request.Contains("PLANTEST"))
                return taskUpdates == 0
                    ? ToolCall("pl_1", "update_tasks", Tasks("pending|Replace SELECT * in list_emps"))
                    : Final("Plan:\n1. Replace `SELECT *` in list_emps with an explicit column list.\n\nApprove to execute.");

            if (request.Contains("Execute the plan"))
            {
                int executes = messages.OfType<JObject>().Count(m => (string)m["role"] == "user" && ((string)m["content"] ?? "").Contains("Execute the plan"));
                var sinceExecute = messages.OfType<JObject>().SkipWhile(m => !((string)m["content"] ?? "").Contains("Execute the plan")).ToList();
                var callsSince = sinceExecute.Where(m => m["tool_calls"] != null).SelectMany(m => m["tool_calls"]).Select(c => (string)c["function"]["name"]).ToList();
                if (!callsSince.Contains("edit_editor"))
                    return ToolCall("ex_1", "edit_editor", new JObject { ["old_string"] = "select *", ["new_string"] = "select e.empno, e.ename" });
                if (!callsSince.Contains("update_tasks"))
                    return ToolCall("ex_2", "update_tasks", Tasks("completed|Replace SELECT * in list_emps"));
                return Final("Plan executed.");
            }
            return null;
        }

        private static Task WriteAll(Stream s, string text)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            return s.WriteAsync(bytes, 0, bytes.Length);
        }

        private static JObject Delta(JObject delta, string finish = null) => new JObject
        {
            ["id"] = "chatcmpl-mock",
            ["object"] = "chat.completion.chunk",
            ["choices"] = new JArray { new JObject { ["index"] = 0, ["delta"] = delta, ["finish_reason"] = finish } },
        };

        private static System.Collections.Generic.IEnumerable<JObject> Text(string text, string field = "content")
        {
            foreach (var piece in text.Split(' '))
                yield return Delta(new JObject { [field] = piece + " " });
        }

        private static System.Collections.Generic.IEnumerable<JObject> ToolCall(string id, string name, JObject args)
        {
            var json = args.ToString(Formatting.None);
            int half = json.Length / 2;
            yield return Delta(new JObject { ["tool_calls"] = new JArray { new JObject { ["index"] = 0, ["id"] = id, ["type"] = "function", ["function"] = new JObject { ["name"] = name, ["arguments"] = json.Substring(0, half) } } } });
            yield return Delta(new JObject { ["tool_calls"] = new JArray { new JObject { ["index"] = 0, ["function"] = new JObject { ["arguments"] = json.Substring(half) } } } });
            yield return Delta(new JObject(), "tool_calls");
        }

        /// <summary>Several tool calls in one answer (index 0, 1, 2 …).</summary>
        private static System.Collections.Generic.IEnumerable<JObject> ToolCalls(params (string Id, string Name, JObject Args)[] calls)
        {
            for (int i = 0; i < calls.Length; i++)
            {
                var c = calls[i];
                yield return Delta(new JObject { ["tool_calls"] = new JArray { new JObject { ["index"] = i, ["id"] = c.Id, ["type"] = "function",
                    ["function"] = new JObject { ["name"] = c.Name, ["arguments"] = c.Args.ToString(Formatting.None) } } } });
            }
            yield return Delta(new JObject(), "tool_calls");
        }

        /// <summary>Tool names offered in the most recent main-agent request (to verify plan mode).</summary>
        public static System.Collections.Generic.List<string> LastTools = new System.Collections.Generic.List<string>();

        /// <summary>System prompt of the most recent main-agent request (to verify prompt customization).</summary>
        public static string LastSystemPrompt = "";
        public static string LastUserContent = "";
        /// <summary>The tool schemas of the most recent main-agent request (every request, not only scripted flows).</summary>
        public static string LastRequestToolsJson = "";
        /// <summary>All messages of the most recent main-agent request.</summary>
        public static string LastMessagesJson = "";
        /// <summary>The messages of every main-agent request (to see whether earlier messages stayed unchanged).</summary>
        public static readonly System.Collections.Generic.List<JArray> MainRequests = new System.Collections.Generic.List<JArray>();

        private static System.Collections.Generic.IEnumerable<JObject> Script(JObject request)
        {
            var messages = (JArray)request["messages"];
            var last = (JObject)messages.Last;
            var system = (string)messages.First["content"] ?? "";
            if (!system.StartsWith("You are a research helper") && !system.StartsWith("You summarize"))
            {
                LastSystemPrompt = system;
                LastMessagesJson = messages.ToString(Formatting.None);
                LastRequestToolsJson = (request["tools"] as JArray)?.ToString(Formatting.None) ?? "";
                lock (MainRequests) MainRequests.Add((JArray)messages.DeepClone());
                var lastUserMsg = messages.OfType<JObject>().LastOrDefault(m => (string)m["role"] == "user");
                if (lastUserMsg != null) LastUserContent = (string)lastUserMsg["content"] ?? "";
            }
            // the request: self-prompts and messages queued during the request belong to the request before them
            var firstUser = messages.OfType<JObject>().LastOrDefault(m => (string)m["role"] == "user" && !((string)m["content"] ?? "").StartsWith("[auto-continue]")
                && !((string)m["content"] ?? "").StartsWith("[Message from the user"));
            var request_ = (string)firstUser?["content"] ?? "";
            var flow = Flow(messages, system, request_, last);
            if (flow != null)
            {
                if (!system.StartsWith("You are a research helper") && !system.StartsWith("You summarize"))
                    LastTools = (request["tools"] as JArray ?? new JArray()).Select(t => (string)t["function"]["name"]).ToList();
                foreach (var c in flow) yield return c;
                yield break;
            }
            string lastTool = null;
            if ((string)last["role"] == "tool")
            {
                var id = (string)last["tool_call_id"];
                lastTool = messages.OfType<JObject>()
                    .Where(m => m["tool_calls"] != null)
                    .SelectMany(m => m["tool_calls"])
                    .Where(c => (string)c["id"] == id)
                    .Select(c => (string)c["function"]["name"])
                    .FirstOrDefault();
            }

            if (((string)messages.First["content"] ?? "").StartsWith("You summarize a conversation"))
            {
                foreach (var c in Text("The user asked to improve the query in EMP_API.list_emps; SELECT * was replaced by an explicit column list.")) yield return c;
                yield return Delta(new JObject(), "stop");
            }
            else if ((string)last["role"] == "user" && ((string)last["content"] ?? "").Contains("Answer briefly"))
            {
                foreach (var c in Text("Short answer: the package lists employees.")) yield return c;
                yield return Delta(new JObject(), "stop");
            }
            else if ((string)last["role"] == "user")
            {
                foreach (var c in Text("The user wants the query improved. I should read the editor first.", "reasoning_content")) yield return c;
                foreach (var c in Text("Let me look at the code in the editor first.")) yield return c;
                foreach (var c in ToolCall("call_1", "get_editor_text", new JObject { ["with_line_numbers"] = false })) yield return c;
            }
            else if (lastTool == "get_editor_text")
            {
                foreach (var c in Text("I'll replace `SELECT *` with an explicit column list.")) yield return c;
                foreach (var c in ToolCall("call_2", "edit_editor", new JObject { ["old_string"] = "select *", ["new_string"] = "select e.empno, e.ename, e.sal" })) yield return c;
            }
            else if (lastTool == "edit_editor")
            {
                foreach (var c in ToolCall("call_3", "run_query", new JObject { ["sql"] = "select count(*) from emp", ["max_rows"] = 5 })) yield return c;
            }
            else
            {
                var answer = "## Done\n\nI replaced `SELECT *` with an **explicit column list** and verified the table has rows.\n\n" +
                             "```sql\nselect e.empno, e.ename, e.sal\n  from emp e\n where e.deptno = p_deptno; -- comment\n```\n\n" +
                             "| Check | Result |\n|---|---|\n| Rows in EMP | 14 |\n| Compiled | yes |\n\n- point one\n- point two\n";
                foreach (var c in Text(answer)) yield return c;
                yield return Delta(new JObject(), "stop");
            }
            // usage chunk as sent with stream_options.include_usage
            yield return new JObject
            {
                ["id"] = "chatcmpl-mock", ["object"] = "chat.completion.chunk", ["choices"] = new JArray(),
                ["usage"] = new JObject
                {
                    ["prompt_tokens"] = 9000 + messages.ToString().Length / 4, ["completion_tokens"] = 120, ["total_tokens"] = 9120,
                    ["prompt_tokens_details"] = new JObject { ["cached_tokens"] = 8000 },
                },
            };
        }
    }
}
