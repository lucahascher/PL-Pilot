using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PlsqlDevAgent.Util;

namespace PlsqlDevAgent.Agent
{
    public sealed class ToolCall
    {
        public string Id;
        public string Name;
        public string Arguments = "";
    }

    public sealed class AssistantTurn
    {
        public string Content = "";
        public string Reasoning = "";
        public List<ToolCall> ToolCalls = new List<ToolCall>();
        public string FinishReason;
        public JObject Usage;
        /// <summary>
        /// Index in <see cref="Content"/> where the model started writing a tool call as plain text (template tokens the
        /// server did not turn into a tool call, e.g. because the output limit cut it off); -1 if none. That text is not shown.
        /// </summary>
        public int RawToolCallAt = -1;
        /// <summary>With <see cref="OpenAiClient.Interrupted"/>: why the answer broke off (for the user).</summary>
        public string InterruptReason;
    }

    public interface IStreamSink
    {
        void OnContent(string delta);
        void OnReasoning(string delta);
        void OnToolCallStarted(int index, string name);
        /// <summary>More arguments of a tool call arrived (<paramref name="arguments"/>: all so far, possibly incomplete JSON).</summary>
        void OnToolCallArguments(int index, string name, string arguments);
    }

    /// <summary>Minimal streaming client for OpenAI compatible /chat/completions endpoints.</summary>
    public sealed class OpenAiClient : IDisposable
    {
        private HttpClient _http;
        private string _httpKey;

        static OpenAiClient() => UseModernTls();

        private static int _tlsConfigured;

        /// <summary>
        /// Inside PL/SQL Developer the CLR is hosted by a native program without a target framework, so .NET runs in its
        /// legacy TLS mode (SSL 3 + TLS 1.0 only, verified with version 17; "system default" is rejected when connecting).
        /// This turns the legacy mode off – it must run before anything reads the .NET network settings (Bootstrap does
        /// it first) – and lets Windows choose the version like a normal .NET 4.8 program: TLS 1.2, TLS 1.3 on Windows 11.
        /// If the legacy mode was already fixed by then, TLS 1.2 is used.
        /// </summary>
        public static void UseModernTls()
        {
            if (Interlocked.Exchange(ref _tlsConfigured, 1) != 0) return;
            try
            {
                AppContext.SetSwitch("Switch.System.Net.DontEnableSystemDefaultTlsVersions", false);
                AppContext.SetSwitch("Switch.System.Net.DontEnableSchUseStrongCrypto", false);
                var switches = typeof(ServicePointManager).Assembly.GetType("System.LocalAppContextSwitches");
                var legacy = switches?.GetProperty("DontEnableSystemDefaultTlsVersions", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                bool systemDefaultWorks = legacy != null && !(bool)legacy.GetValue(null);
                ServicePointManager.SecurityProtocol = systemDefaultWorks ? SecurityProtocolType.SystemDefault : SecurityProtocolType.Tls12;
                Util.Log.Info("TLS: " + (systemDefaultWorks ? "versions chosen by Windows" : "TLS 1.2 (the .NET legacy TLS mode could not be turned off)"));
            }
            catch (Exception ex)
            {
                ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
                Util.Log.Warn("TLS setup: " + ex.Message + "; using TLS 1.2");
            }
        }

        private readonly object _httpLock = new object();

        private HttpClient Http(AgentConfig cfg)
        {
            lock (_httpLock) // helper agents send requests in parallel
            {
                var key = cfg.UseSystemProxy + "|" + cfg.RequestTimeoutSeconds + "|" + cfg.TrustedCertificates;
                if (_http != null && _httpKey == key) return _http;
                // not disposed: a parallel request may still use the previous client; it is released by the GC
                // The LLM server uses the API key: the Windows login only goes to the company proxy (HttpFactory).
                var handler = HttpFactory.Handler(cfg.UseSystemProxy, cfg.TrustedCertificates);
                _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(Math.Max(30, cfg.RequestTimeoutSeconds)) };
                _httpKey = key;
                return _http;
            }
        }

        /// <summary>A readable message for connection errors (certificate and TLS problems instead of .NET's generic text).</summary>
        private static LlmException ConnectionError(string url, HttpRequestException ex) =>
            new LlmException(HttpFactory.DescribeConnectionError(url, ex));

        private static void AllowParallelRequests(string url) => HttpFactory.AllowParallelRequests(url);

        /// <summary>
        /// <see cref="AssistantTurn.FinishReason"/> of an answer whose stream broke off after part of it had arrived (and been
        /// shown): the connection closed, the server reported an error mid-stream or sent nothing for the request timeout.
        /// </summary>
        public const string Interrupted = "interrupted";

        /// <summary>
        /// Waits before the 2nd, 3rd … attempt of a model request that failed for a passing reason: the server is overloaded
        /// or restarting (408, 429, 5xx), the connection failed, or the answer broke off before any of it arrived. A
        /// Retry-After of the server is followed up to <see cref="MaxRetryWaitMs"/>. Public for tests (shorter waits).
        /// </summary>
        public static int[] RetryDelaysMs = { 2000, 5000, 10000, 20000 };

        /// <summary>Longest wait before another attempt, also when the server asks for a longer one (Retry-After).</summary>
        public const int MaxRetryWaitMs = 60000;

        /// <param name="onRetry">Told before each further attempt (a notice for the user: what failed, how long it waits).</param>
        public async Task<AssistantTurn> StreamChatAsync(AgentConfig cfg, JArray messages, JArray tools, IStreamSink sink, CancellationToken ct,
                                                         Action<string> onRetry = null)
        {
            var body = new JObject
            {
                ["model"] = cfg.Model,
                ["messages"] = messages,
                ["stream"] = true,
                ["temperature"] = cfg.Temperature,
            };
            if (cfg.MaxTokens > 0) body["max_tokens"] = cfg.MaxTokens;
            if (tools != null && tools.Count > 0)
            {
                body["tools"] = tools;
                body["tool_choice"] = "auto";
            }
            if (cfg.RequestUsage && !UsageUnsupported.ContainsKey(cfg.ChatCompletionsUrl))
                body["stream_options"] = new JObject { ["include_usage"] = true };
            if (!string.IsNullOrWhiteSpace(cfg.ExtraBodyJson))
            {
                try { body.Merge(JObject.Parse(cfg.ExtraBodyJson), new JsonMergeSettings { MergeArrayHandling = MergeArrayHandling.Replace }); }
                catch (Exception ex) { throw new LlmException("ExtraBodyJson in the settings is not valid JSON: " + ex.Message); }
            }

            // a passing failure (busy server, dropped connection) is retried – but only while nothing of the answer was shown:
            // an answer that broke off later comes back as Interrupted and the agent continues it
            int attempts = RetryDelaysMs.Length + 1;
            for (int attempt = 1; ; attempt++)
            {
                var tracked = new TrackingSink(sink);
                try
                {
                    return await StreamOnceAsync(cfg, body, tracked, ct).ConfigureAwait(false);
                }
                catch (LlmException ex) when (ex.Retryable && !tracked.Emitted && attempt < attempts && !ct.IsCancellationRequested)
                {
                    int wait = Math.Min(MaxRetryWaitMs, Math.Max(ex.RetryAfterMs ?? 0, RetryDelaysMs[attempt - 1]));
                    Util.Log.Warn($"Model request failed (attempt {attempt} of {attempts}): {ex.Message}; trying again in {wait} ms");
                    try { onRetry?.Invoke(L.T("The model request failed ({0}). Trying again in {1} s (attempt {2} of {3}).", ex.RetryReason ?? ex.Message, (wait + 999) / 1000, attempt + 1, attempts)); }
                    catch (Exception notifyEx) { Util.Log.Warn("Retry notice: " + notifyEx.Message); }
                    await Task.Delay(wait, ct).ConfigureAwait(false);
                }
            }
        }

        /// <summary>One attempt of <see cref="StreamChatAsync"/>.</summary>
        private async Task<AssistantTurn> StreamOnceAsync(AgentConfig cfg, JObject body, TrackingSink sink, CancellationToken ct)
        {
            var response = await SendAsync(cfg, body, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode && body["stream_options"] != null && ((int)response.StatusCode == 400 || (int)response.StatusCode == 422))
            {
                // Some servers reject unknown fields: retry once without the usage request.
                var err = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                // … but a tool call of the model the server could not parse is no unknown field
                if (InvalidToolCallError.IsMatch(ExtractError(err) ?? ""))
                    using (response) throw ErrorFor(response, ExtractError(err));
                response.Dispose();
                Util.Log.Warn("Server rejected stream_options, retrying without: " + Truncate(ExtractError(err), 300));
                UsageUnsupported[cfg.ChatCompletionsUrl] = true;
                body.Remove("stream_options");
                response = await SendAsync(cfg, body, ct).ConfigureAwait(false);
            }

            using (response)
            {
                if (!response.IsSuccessStatusCode)
                    throw ErrorFor(response, ExtractError(await response.Content.ReadAsStringAsync().ConfigureAwait(false)));

                var mediaType = response.Content.Headers.ContentType?.MediaType ?? "";
                if (mediaType.Contains("json"))
                {
                    // Server ignored "stream": parse a normal completion.
                    var json = JObject.Parse(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
                    return ParseCompletion(json, sink);
                }

                return await ReadStreamAsync(response, sink, Math.Max(30, cfg.RequestTimeoutSeconds), ct).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// An error of the server about a tool call the model wrote that it could not parse – Ollama: "invalid arguments in call
        /// to tool \"edit_object_source\": invalid character … repair failed to produce valid JSON arguments" (HTTP 500), others
        /// "error parsing tool call" / "failed to parse tool call".
        /// </summary>
        private static readonly Regex InvalidToolCallError = new Regex(
            @"invalid arguments in call to tool\s*""?(?<tool>[\w.-]+)?|error parsing tool call|failed to parse (?:the )?tool call|valid JSON arguments",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>
        /// The error for an unsuccessful response. A tool call of the model the server could not parse (Ollama answers 500
        /// "invalid arguments in call to tool …") is not an outage: the same request would produce the same call, so it is not
        /// retried – the agent tells the model instead.
        /// </summary>
        private static LlmException ErrorFor(HttpResponseMessage response, string error)
        {
            int status = (int)response.StatusCode;
            var badCall = InvalidToolCallError.Match(error ?? "");
            return new LlmException(L.T("LLM server returned {0} {1}: {2}", status, response.ReasonPhrase, Truncate(error, 2000)))
            {
                Retryable = IsRetryableStatus(status) && !badCall.Success,
                RetryReason = $"{status} {response.ReasonPhrase}".Trim(),
                RetryAfterMs = RetryAfterMs(response),
                InvalidToolCall = badCall.Success,
                ToolName = badCall.Success && badCall.Groups["tool"].Success ? badCall.Groups["tool"].Value : null,
                ServerError = Truncate(error, 500),
            };
        }

        /// <summary>Statuses of a server that is overloaded, restarting or behind a gateway that timed out: worth another attempt.</summary>
        internal static bool IsRetryableStatus(int status) =>
            status == 408 || status == 425 || status == 429 || status == 500 || status == 502 || status == 503 || status == 504
            || (status >= 520 && status <= 524) || status == 529;

        /// <summary>The server's Retry-After (seconds or a date) in milliseconds, or null.</summary>
        private static int? RetryAfterMs(HttpResponseMessage response)
        {
            var ra = response.Headers.RetryAfter;
            if (ra == null) return null;
            var delta = ra.Delta ?? (ra.Date.HasValue ? ra.Date.Value - DateTimeOffset.UtcNow : (TimeSpan?)null);
            if (delta == null || delta.Value <= TimeSpan.Zero) return null;
            return (int)Math.Min(int.MaxValue, delta.Value.TotalMilliseconds);
        }

        /// <summary>
        /// An error message the server sent in the middle of a stream that sounds passing (overloaded, rate limit, timeout):
        /// worth another attempt as long as nothing of the answer was shown.
        /// </summary>
        private static readonly Regex PassingError = new Regex(@"overload|busy|capacity|rate.?limit|too many requests|try again|timed? ?out|unavailable|internal (?:server )?error",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>Passes everything on to the real sink and remembers whether anything of the answer was shown.</summary>
        private sealed class TrackingSink : IStreamSink
        {
            private readonly IStreamSink _inner;
            public volatile bool Emitted;
            public TrackingSink(IStreamSink inner) { _inner = inner; }
            public void OnContent(string delta) { Emitted = true; _inner?.OnContent(delta); }
            public void OnReasoning(string delta) { Emitted = true; _inner?.OnReasoning(delta); }
            public void OnToolCallStarted(int index, string name) { Emitted = true; _inner?.OnToolCallStarted(index, name); }
            public void OnToolCallArguments(int index, string name, string arguments) { Emitted = true; _inner?.OnToolCallArguments(index, name, arguments); }
        }

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> UsageUnsupported =
            new System.Collections.Concurrent.ConcurrentDictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        private async Task<HttpResponseMessage> SendAsync(AgentConfig cfg, JObject body, CancellationToken ct)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, cfg.ChatCompletionsUrl)
            {
                Content = new StringContent(body.ToString(Formatting.None), Encoding.UTF8, "application/json"),
            };
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
            // .NET Framework would otherwise send "Expect: 100-continue" and wait (up to 350 ms) before sending the body
            request.Headers.ExpectContinue = false;
            AllowParallelRequests(cfg.ChatCompletionsUrl);
            if (!string.IsNullOrEmpty(cfg.ApiKey))
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", cfg.ApiKey);
            try
            {
                return await Http(cfg).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new LlmException(L.T("The request to {0} timed out.", cfg.ChatCompletionsUrl));
            }
            catch (HttpRequestException ex)
            {
                var error = ConnectionError(cfg.ChatCompletionsUrl, ex);
                // a refused or dropped connection passes (server restarting); certificate, TLS and name problems do not
                error.Retryable = IsPassingConnectionError(cfg.ChatCompletionsUrl, ex);
                error.RetryReason = ex.GetBaseException().Message;
                throw error;
            }
        }

        private static bool IsPassingConnectionError(string url, HttpRequestException ex)
        {
            var host = Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host : "";
            if (Certificates.LastProblem(host) != null) return false;
            if (ex.InnerException is WebException we)
                return we.Status != WebExceptionStatus.SecureChannelFailure && we.Status != WebExceptionStatus.TrustFailure
                    && we.Status != WebExceptionStatus.NameResolutionFailure && we.Status != WebExceptionStatus.ProxyNameResolutionFailure;
            return true;
        }

        /// <param name="idleSeconds">Longest silence of the server while it streams; then the answer counts as broken off.</param>
        private static async Task<AssistantTurn> ReadStreamAsync(HttpResponseMessage response, TrackingSink sink, int idleSeconds, CancellationToken ct)
        {
            var turn = new AssistantTurn();
            var calls = new SortedDictionary<int, ToolCall>();
            var content = new StringBuilder();
            var reasoning = new StringBuilder();
            bool inThinkTag = false;
            var repetition = new RepetitionDetector();
            bool done = false, passing = true;
            var stalled = new StrongBox<bool>(); // set by the idle timer (another thread)
            string brokeOff = null; // why the stream ended early (null: it ended normally or with only the connection closing)

            using (var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
            using (ct.Register(() => { try { stream.Dispose(); } catch { } }))
            // HttpClient's timeout ends with the response headers: a server that stops sending in the middle of an answer would
            // otherwise be waited for until the user presses Stop. One timer for the whole answer, moved on with every line:
            // when it runs out, the stream is closed and the pending read ends
            using (var idle = new CancellationTokenSource())
            using (idle.Token.Register(() => { Volatile.Write(ref stalled.Value, true); try { stream.Dispose(); } catch { } }))
            using (var reader = new StreamReader(stream, Encoding.UTF8))
            {
                string line;
                while (true)
                {
                    try
                    {
                        idle.CancelAfter(TimeSpan.FromSeconds(idleSeconds));
                        line = await reader.ReadLineAsync().ConfigureAwait(false);
                    }
                    catch (Exception) when (ct.IsCancellationRequested) { throw new OperationCanceledException(ct); }
                    catch (Exception ex) when (Volatile.Read(ref stalled.Value) || ex is IOException || ex is HttpRequestException || ex is WebException || ex is ObjectDisposedException)
                    {
                        brokeOff = Volatile.Read(ref stalled.Value) ? L.T("the server sent nothing for {0} s", idleSeconds) : ex.GetBaseException().Message;
                        break;
                    }
                    if (line == null)
                    {
                        if (Volatile.Read(ref stalled.Value)) brokeOff = L.T("the server sent nothing for {0} s", idleSeconds);
                        break;
                    }
                    ct.ThrowIfCancellationRequested();
                    if (!line.StartsWith("data:")) continue;
                    var data = line.Substring(5).Trim();
                    if (data.Length == 0) continue;
                    if (data == "[DONE]") { done = true; break; }

                    JObject chunk;
                    try { chunk = JObject.Parse(data); }
                    catch { continue; }

                    if (chunk["error"] != null)
                    {
                        var error = ExtractError(chunk.ToString());
                        // a tool call the server could not parse: the agent tells the model (also after part of the answer was shown)
                        if (InvalidToolCallError.Match(error ?? "") is Match badCall && badCall.Success)
                            throw new LlmException("LLM server error: " + error)
                            {
                                InvalidToolCall = true, ServerError = Truncate(error, 500),
                                ToolName = badCall.Groups["tool"].Success ? badCall.Groups["tool"].Value : null,
                            };
                        // nothing shown yet: an error that sounds passing is worth another attempt; otherwise it ends the request
                        if (!sink.Emitted) throw new LlmException("LLM server error: " + error) { Retryable = PassingError.IsMatch(error), RetryReason = Truncate(error, 200) };
                        brokeOff = L.T("the server reported an error: {0}", Truncate(error, 300));
                        passing = PassingError.IsMatch(error);
                        break;
                    }
                    if (chunk["usage"] is JObject usage) turn.Usage = usage;

                    var choice = (chunk["choices"] as JArray)?.FirstOrDefault() as JObject;
                    if (choice == null) continue;
                    var finish = (string)choice["finish_reason"];
                    if (!string.IsNullOrEmpty(finish)) turn.FinishReason = finish;

                    var delta = choice["delta"] as JObject;
                    if (delta == null) continue;

                    var r = (string)delta["reasoning_content"] ?? (string)delta["reasoning"];
                    if (!string.IsNullOrEmpty(r)) { reasoning.Append(r); sink?.OnReasoning(r); }

                    var c = (string)delta["content"];
                    if (!string.IsNullOrEmpty(c))
                    {
                        // Some servers inline the chain of thought as <think>...</think>.
                        SplitThink(c, ref inThinkTag, out var visible, out var thought);
                        if (thought.Length > 0) { reasoning.Append(thought); sink?.OnReasoning(thought); }
                        visible = StripControlTokens(visible);
                        if (visible.Length > 0)
                        {
                            content.Append(visible);
                            // a tool call in the model's template syntax is not an answer: stop showing the text from there
                            if (turn.RawToolCallAt < 0) turn.RawToolCallAt = RawToolCallStart(content, visible.Length);
                            if (turn.RawToolCallAt < 0) sink?.OnContent(visible);
                            else if (turn.RawToolCallAt > content.Length - visible.Length)
                                sink?.OnContent(visible.Substring(0, turn.RawToolCallAt - (content.Length - visible.Length)));
                        }
                        // code inside a tool call written as text repeats itself legitimately (and is not shown)
                        if (turn.RawToolCallAt < 0 && repetition.IsLooping(content))
                        {
                            // stop reading: closing the response makes the server stop generating
                            turn.FinishReason = "repetition";
                            content.Length = repetition.CutAt;
                            break;
                        }
                    }

                    if (delta["tool_calls"] is JArray tcs)
                    {
                        foreach (var tcToken in tcs)
                        {
                            var tc = (JObject)tcToken;
                            int index = (int?)tc["index"] ?? calls.Count;
                            if (!calls.TryGetValue(index, out var call))
                            {
                                call = new ToolCall();
                                calls[index] = call;
                            }
                            var id = (string)tc["id"];
                            if (!string.IsNullOrEmpty(id)) call.Id = id;
                            var fn = tc["function"] as JObject;
                            if (fn != null)
                            {
                                var name = (string)fn["name"];
                                if (!string.IsNullOrEmpty(name) && string.IsNullOrEmpty(call.Name))
                                {
                                    call.Name = name;
                                    sink?.OnToolCallStarted(index, name);
                                }
                                var args = fn["arguments"];
                                if (args != null)
                                {
                                    call.Arguments += args.Type == JTokenType.String ? (string)args : args.ToString(Formatting.None);
                                    // the status line shows where a long call writes to while the model is still writing it
                                    if (!string.IsNullOrEmpty(call.Name)) sink?.OnToolCallArguments(index, call.Name, call.Arguments);
                                }
                            }
                        }
                    }
                }
            }

            // a control token split across two chunks only shows up in the whole text
            turn.Content = StripControlTokens(content.ToString());
            turn.Reasoning = reasoning.ToString();
            turn.ToolCalls = calls.Values.Where(c => !string.IsNullOrEmpty(c.Name)).ToList();

            // every server ends a complete answer with a finish_reason and/or [DONE]: without either the connection broke off
            if (!done && string.IsNullOrEmpty(turn.FinishReason))
            {
                var reason = brokeOff ?? L.T("the connection closed before the answer was complete");
                // nothing shown yet: the request can simply be sent again (not after waiting the whole timeout once already)
                if (!sink.Emitted)
                    throw new LlmException(L.T("The model's answer broke off before any of it arrived ({0}).", reason)) { Retryable = !Volatile.Read(ref stalled.Value) && passing, RetryReason = reason };
                Util.Log.Warn($"The model's answer broke off after {turn.Content.Length} chars, {turn.Reasoning.Length} reasoning chars, {turn.ToolCalls.Count} tool call(s): {reason}");
                turn.FinishReason = Interrupted;
                turn.InterruptReason = reason;
            }
            return turn;
        }

        /// <summary>Start tokens of tool calls in model templates (DeepSeek "&lt;｜tool▁calls▁begin｜&gt;", Qwen/Hermes "&lt;tool_call&gt;").</summary>
        private static readonly Regex RawToolCallToken = new Regex(@"<[｜|]tool[▁_]call|<tool_call>|<\|tool_call", RegexOptions.Compiled);

        /// <summary>Position of the first tool call start token in <paramref name="text"/>, or -1.</summary>
        internal static int RawToolCallIndex(string text)
        {
            var m = RawToolCallToken.Match(text ?? "");
            return m.Success ? m.Index : -1;
        }

        /// <summary>Position of a tool call start token that ends in the last <paramref name="newChars"/> characters, or -1.</summary>
        internal static int RawToolCallStart(StringBuilder content, int newChars)
        {
            int from = Math.Max(0, content.Length - newChars - 16); // a token may be split across chunks
            var m = RawToolCallToken.Match(content.ToString(from, content.Length - from));
            return m.Success ? from + m.Index : -1;
        }

        /// <summary>
        /// Template tokens some models leak into the answer (e.g. gemma's "&lt;channel|&gt;", "&lt;|im_end|&gt;"): not shown,
        /// and not sent back to the model, where they can derail it further. Only tags with a "|" are matched.
        /// </summary>
        private static readonly Regex ControlToken = new Regex(
            @"<\|(?:channel|message|start|end|constrain|return|call|im_start|im_end|im_sep|eot_id|eom_id|start_header_id|end_header_id|start_of_turn|end_of_turn|endoftext|turn)\|?>" +
            @"|<(?:channel|message|start_of_turn|end_of_turn|turn)\|>", RegexOptions.Compiled);

        internal static string StripControlTokens(string text) =>
            string.IsNullOrEmpty(text) || text.IndexOf('|') < 0 ? text : ControlToken.Replace(text, "");

        /// <summary>
        /// Recognizes a model that is stuck repeating itself (small local models do: hundreds of times the same sentence)
        /// so the answer can be stopped instead of streaming until the token limit.
        /// </summary>
        internal sealed class RepetitionDetector
        {
            private const int SameLines = 8, MinLineLength = 10, Periods = 8, MinPeriod = 20, MaxPeriod = 300;
            private int _checkedAt;

            /// <summary>Length to keep: the text up to and including the first repetition.</summary>
            public int CutAt { get; private set; }

            public bool IsLooping(StringBuilder text)
            {
                if (text.Length - _checkedAt < 120) return false; // checked every ~120 new characters
                _checkedAt = text.Length;
                var tail = text.ToString(Math.Max(0, text.Length - 4000), Math.Min(4000, text.Length));
                int offset = text.Length - tail.Length;

                // the same line again and again (blank lines in between do not count); the last element after the
                // final line break may be incomplete and is not looked at
                var lines = tail.Split('\n');
                string key = null;
                int count = 0, first = -1;
                for (int i = lines.Length - 2; i >= 0; i--)
                {
                    var line = lines[i].Trim();
                    if (line.Length == 0) continue;
                    if (key == null)
                    {
                        if (line.Length < MinLineLength || !Words(line)) break;
                        key = line;
                    }
                    else if (line != key) break;
                    count++;
                    first = i;
                }
                if (count >= SameLines)
                {
                    int end = 0; // end of the first of the repeated lines, including its line break
                    for (int i = 0; i <= first; i++) end += lines[i].Length + 1;
                    CutAt = offset + end;
                    return true;
                }

                // the same piece of text without line breaks
                for (int p = MinPeriod; p <= MaxPeriod && p * Periods <= tail.Length; p++)
                {
                    int from = tail.Length - p * Periods;
                    bool periodic = true;
                    for (int k = from + p; k < tail.Length; k++)
                        if (tail[k] != tail[k - p]) { periodic = false; break; }
                    if (periodic && Words(tail.Substring(tail.Length - p)))
                    {
                        CutAt = offset + from + p; // one copy of the repeated piece stays
                        return true;
                    }
                }
                return false;
            }

            /// <summary>Real text, not a separator line like "-----" or "| --- |".</summary>
            private static bool Words(string s) => s.Count(char.IsLetter) >= 6 && s.Where(char.IsLetter).Select(char.ToLowerInvariant).Distinct().Count() >= 4;
        }

        private static AssistantTurn ParseCompletion(JObject json, IStreamSink sink)
        {
            if (json["error"] != null) throw new LlmException("LLM server error: " + ExtractError(json.ToString()));
            var turn = new AssistantTurn { Usage = json["usage"] as JObject };
            var choice = (json["choices"] as JArray)?.FirstOrDefault() as JObject;
            var msg = choice?["message"] as JObject;
            if (msg == null) throw new LlmException("Unexpected response from LLM server: " + Truncate(json.ToString(), 500));
            turn.FinishReason = (string)choice["finish_reason"];
            turn.Reasoning = (string)msg["reasoning_content"] ?? (string)msg["reasoning"] ?? "";
            bool inThink = false;
            SplitThink((string)msg["content"] ?? "", ref inThink, out var visible, out var thought);
            turn.Content = StripControlTokens(visible);
            turn.Reasoning += thought;
            if (turn.Reasoning.Length > 0) sink?.OnReasoning(turn.Reasoning);
            if (turn.Content.Length > 0) sink?.OnContent(turn.Content);
            if (msg["tool_calls"] is JArray tcs)
            {
                foreach (JObject tc in tcs.OfType<JObject>())
                {
                    var fn = tc["function"] as JObject;
                    var args = fn?["arguments"];
                    turn.ToolCalls.Add(new ToolCall
                    {
                        Id = (string)tc["id"],
                        Name = (string)fn?["name"],
                        Arguments = args == null ? "{}" : args.Type == JTokenType.String ? (string)args : args.ToString(Formatting.None),
                    });
                }
            }
            return turn;
        }

        private static void SplitThink(string text, ref bool inThink, out string visible, out string thought)
        {
            var v = new StringBuilder();
            var t = new StringBuilder();
            int pos = 0;
            while (pos < text.Length)
            {
                if (inThink)
                {
                    int end = text.IndexOf("</think>", pos, StringComparison.Ordinal);
                    if (end < 0) { t.Append(text, pos, text.Length - pos); break; }
                    t.Append(text, pos, end - pos);
                    pos = end + 8;
                    inThink = false;
                }
                else
                {
                    int start = text.IndexOf("<think>", pos, StringComparison.Ordinal);
                    if (start < 0) { v.Append(text, pos, text.Length - pos); break; }
                    v.Append(text, pos, start - pos);
                    pos = start + 7;
                    inThink = true;
                }
            }
            visible = v.ToString();
            thought = t.ToString();
        }

        /// <summary>GET /models — used by the settings dialog's "Test connection".</summary>
        public async Task<List<string>> ListModelsAsync(AgentConfig cfg, CancellationToken ct)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, cfg.ModelsUrl);
            if (!string.IsNullOrEmpty(cfg.ApiKey))
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", cfg.ApiKey);
            try
            {
                using (var response = await Http(cfg).SendAsync(request, ct).ConfigureAwait(false))
                {
                    var text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    if (!response.IsSuccessStatusCode)
                        throw new LlmException($"{(int)response.StatusCode} {response.ReasonPhrase}: {Truncate(ExtractError(text), 500)}");
                    var json = JObject.Parse(text);
                    return (json["data"] as JArray ?? json["models"] as JArray ?? new JArray())
                        .Select(m => m.Type == JTokenType.String ? (string)m : (string)m["id"] ?? (string)m["name"])
                        .Where(s => !string.IsNullOrEmpty(s))
                        .ToList();
                }
            }
            catch (HttpRequestException ex)
            {
                throw ConnectionError(cfg.ModelsUrl, ex);
            }
        }

        /// <summary>
        /// A JSON request to a server-specific endpoint (e.g. Ollama's /api/ps) with the same TLS, proxy and API key
        /// handling as the chat requests; null if it fails in any way (other server type, 404, timeout).
        /// </summary>
        internal async Task<JToken> TryJsonAsync(AgentConfig cfg, HttpMethod method, string url, JObject body, TimeSpan timeout, CancellationToken ct)
        {
            try
            {
                using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    cts.CancelAfter(timeout);
                    var request = new HttpRequestMessage(method, url);
                    if (!string.IsNullOrEmpty(cfg.ApiKey))
                        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", cfg.ApiKey);
                    if (body != null) request.Content = new StringContent(body.ToString(Formatting.None), Encoding.UTF8, "application/json");
                    using (var response = await Http(cfg).SendAsync(request, cts.Token).ConfigureAwait(false))
                    {
                        if (!response.IsSuccessStatusCode) return null;
                        var text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                        return JToken.Parse(text);
                    }
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; } // timeout of this request
            catch (Exception ex) when (ex is HttpRequestException || ex is JsonException || ex is InvalidOperationException)
            {
                return null;
            }
        }

        private static string ExtractError(string body)
        {
            try
            {
                var j = JObject.Parse(body);
                var e = j["error"];
                if (e is JObject eo) return (string)eo["message"] ?? eo.ToString(Formatting.None);
                if (e != null) return e.ToString();
                return (string)j["message"] ?? (string)j["detail"] ?? body;
            }
            catch
            {
                return body;
            }
        }

        private static string Truncate(string s, int max) => s == null || s.Length <= max ? s : s.Substring(0, max) + "...";

        public void Dispose() => _http?.Dispose();
    }

    public sealed class LlmException : Exception
    {
        public LlmException(string message) : base(message) { }

        /// <summary>A passing failure (busy server, dropped connection): the request is sent again (<see cref="OpenAiClient.RetryDelaysMs"/>).</summary>
        public bool Retryable { get; set; }

        /// <summary>Short reason for the retry notice (e.g. "503 Service Unavailable").</summary>
        public string RetryReason { get; set; }

        /// <summary>The wait the server asked for (Retry-After), in milliseconds.</summary>
        public int? RetryAfterMs { get; set; }

        /// <summary>The server rejected a tool call of the model it could not parse (not retried: the model is told instead).</summary>
        public bool InvalidToolCall { get; set; }

        /// <summary>With <see cref="InvalidToolCall"/>: the tool, if the server named it.</summary>
        public string ToolName { get; set; }

        /// <summary>The server's error text (shortened).</summary>
        public string ServerError { get; set; }
    }
}
