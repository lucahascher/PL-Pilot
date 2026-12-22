using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PlsqlDevAgent.Agent;
using PlsqlDevAgent.Agent.Mcp;
using PlsqlDevAgent.Agent.Tools;
using PlsqlDevAgent.Ide;
using PlsqlDevAgent.Native;
using PlsqlDevAgent.Util;

namespace PlsqlDevAgent.UI
{
    /// <summary>
    /// The chat window: a WinForms form (owned by the IDE main window, running on the IDE main thread)
    /// that hosts a WebView2 with the HTML chat UI. Implements IAgentUi for the agent session.
    /// </summary>
    public sealed class ChatForm : Form, IAgentUi
    {
        private readonly IIde _ide;
        private readonly GuardedWebView _web;
        private readonly Label _fallback;
        private readonly AgentSession _session;
        private readonly OpenAiClient _testClient = new OpenAiClient();
        private readonly List<string> _pending = new List<string>();
        private readonly ConcurrentDictionary<string, PendingApproval> _approvals = new ConcurrentDictionary<string, PendingApproval>();
        private AgentConfig _config;
        private bool _ready;
        private bool _positioned;
        private bool _shuttingDown;
        private bool _lastDark;
        private JObject _lastUsage = new JObject { ["type"] = "usage", ["tokens"] = 0, ["window"] = 0, ["estimated"] = true };

        // saved chat (history) state
        private readonly object _eventsLock = new object();
        private JArray _events = new JArray();
        private readonly Dictionary<string, JObject> _assistantEvents = new Dictionary<string, JObject>();
        private string _chatId = NewChatId();
        private DateTime _chatCreated = DateTime.Now;
        /// <summary>The chat's name once the model or the user gave it one (null: the beginning of the first message).</summary>
        private string _chatTitle;
        /// <summary>"model", "user" or null – see <see cref="ChatHeader.TitleSource"/>.</summary>
        private string _titleSource;
        /// <summary>The model was asked for a name in this chat already (once; again only if a new request cut the call short).</summary>
        private bool _titleTried;
        /// <summary>The model's naming call while it runs.</summary>
        private CancellationTokenSource _titleCts;

        // prompt history (arrow-up in the input box)

        public bool IsBusy => _session.IsBusy;

        public ChatForm(IIde ide)
        {
            _ide = ide;
            _config = AgentConfig.Load();
            ApplyIdeSettings();
            _session = new AgentSession(ide, this, _config);
            _session.Journal = ChangeJournal.For(_chatId);
            _session.Mcp.Changed += OnMcpChanged;
            _ide.TransactionChanged += OnTransactionChanged;
            _ide.DatabaseIdentityChanged += OnDatabaseIdentityChanged;

            Text = "PL/Pilot";
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            MinimumSize = new Size(360, 300);
            KeyPreview = false;
            _fallback = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, Padding = new Padding(20), Visible = false };
            _lastDark = IsDark();
            // the PL/Pilot logo (before: PL/SQL Developer's icon)
            try { Icon = WindowIcon() ?? Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            _web = new GuardedWebView { Dock = DockStyle.Fill, DefaultBackgroundColor = BackgroundFor(_lastDark) };
            Controls.Add(_web);
            Controls.Add(_fallback);

            Load += async (s, e) => await InitWebViewAsync();

            // the text selected in the active editor: shown above the input box ("Lines 12–30 selected"), sent with the next message
            _selectionTimer = new System.Windows.Forms.Timer { Interval = 700 };
            _selectionTimer.Tick += (s, e) => PollSelection();
            _selectionTimer.Start();
        }

        // ------------------------------------------------------------------ selection in the editor

        private readonly System.Windows.Forms.Timer _selectionTimer;
        private string _selectionPosted = "";
        private bool _selectionWarned;

        /// <summary>Posts the selection of the active editor window to the page when it changed (main thread, timer).</summary>
        private void PollSelection()
        {
            if (!_ready || !Visible || _shuttingDown) return;
            EditorSelection sel = null;
            try { sel = CurrentSelection(); }
            catch (Exception ex)
            {
                if (!_selectionWarned) Log.Warn("Reading the selection of the editor failed: " + ex.Message);
                _selectionWarned = true;
            }
            var key = sel == null ? "" : SelectionKey(sel);
            if (key == _selectionPosted) return;
            _selectionPosted = key;
            Post(new JObject
            {
                ["type"] = "selection",
                ["sel"] = sel == null ? JValue.CreateNull() : (JToken)new JObject
                {
                    ["key"] = key, ["start"] = sel.StartLine, ["end"] = sel.EndLine, ["lines"] = sel.LineCount, ["window"] = sel.WindowNameUi,
                },
            }, false);
        }

        /// <summary>The selection in the active editor window, unless the user excluded that window from the chat.</summary>
        private EditorSelection CurrentSelection()
        {
            var sel = _ide.GetSelection();
            if (sel == null) return null;
            return _session.IsWindowExcluded(_ide.GetContext()) ? null : sel;
        }

        private static string SelectionKey(EditorSelection s) => $"{s.WindowKey}|{s.StartLine}|{s.EndLine}|{s.Text.Length}|{s.Text.GetHashCode()}";

        // ------------------------------------------------------------------ window handling

        public void ShowNear()
        {
            if (!_positioned) { PlaceInitially(); _positioned = true; }
            if (!Visible)
            {
                var owner = _config.StayOnTopOfIde && _ide.MainWindowHandle != IntPtr.Zero ? new Win32Owner(_ide.MainWindowHandle) : null;
                if (owner != null) Show(owner); else Show();
            }
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
            _web.Focus();
            UpdateContext();
        }

        private void PlaceInitially()
        {
            float scale = DeviceDpi / 96f;
            int w = _config.WindowWidth > 0 ? _config.WindowWidth : (int)(500 * scale);
            int h = _config.WindowHeight > 0 ? _config.WindowHeight : (int)(720 * scale);
            var saved = new Rectangle(_config.WindowX, _config.WindowY, w, h);
            if (_config.WindowX != -1 && Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(saved)) || _config.WindowX < -1000)
            {
                Bounds = saved;
                return;
            }
            var ideRect = Rectangle.Empty;
            if (_ide.MainWindowHandle != IntPtr.Zero && GetWindowRect(_ide.MainWindowHandle, out var r))
                ideRect = Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
            var area = ideRect.Width > 200 ? ideRect : Screen.PrimaryScreen.WorkingArea;
            h = Math.Min(h, area.Height - (int)(160 * scale));
            Bounds = new Rectangle(area.Right - w - (int)(24 * scale), area.Top + (int)(120 * scale), w, Math.Max(h, 300));
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            SaveBounds();
            if (e.CloseReason == CloseReason.UserClosing && !_shuttingDown)
            {
                e.Cancel = true;
                Hide();
                return;
            }
            base.OnFormClosing(e);
        }

        private void SaveBounds()
        {
            if (WindowState != FormWindowState.Normal || !Visible || Left < -1000) return;
            _config.WindowX = Left; _config.WindowY = Top; _config.WindowWidth = Width; _config.WindowHeight = Height;
            try { _config.Save(); } catch (Exception ex) { Log.Warn("Could not save window position: " + ex.Message); }
        }

        public void Shutdown()
        {
            _shuttingDown = true;
            try { _selectionTimer.Stop(); _selectionTimer.Dispose(); } catch { }
            try { SaveBounds(); } catch { }
            try { SaveChat(); } catch { }
            try { _ide.TransactionChanged -= OnTransactionChanged; } catch { }
            try { _ide.DatabaseIdentityChanged -= OnDatabaseIdentityChanged; } catch { }
            try { _session.Dispose(); } catch { }
            try { Close(); Dispose(); } catch { }
        }

        protected override void WndProc(ref Message m)
        {
            using (Fpu.Mask()) base.WndProc(ref m);
        }

        protected override void OnActivated(EventArgs e)
        {
            base.OnActivated(e);
            UpdateContext();
            ApplyTheme(false); // the IDE theme may have been changed in the meantime
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ApplyTitleBarTheme(_lastDark);
        }

        // ------------------------------------------------------------------ theme

        private bool IsDark()
        {
            switch ((_config.Theme ?? "auto").Trim().ToLowerInvariant())
            {
                case "dark": return true;
                case "light": return false;
            }
            try { return _ide.DarkMode; } catch { return false; }
        }

        private void ApplyTheme(bool force)
        {
            bool dark = IsDark();
            if (dark == _lastDark && !force) return;
            _lastDark = dark;
            ApplyTitleBarTheme(dark);
            _web.DefaultBackgroundColor = BackgroundFor(dark);
            Post(new JObject { ["type"] = "theme", ["dark"] = dark }, false);
        }

        private void ApplyTitleBarTheme(bool dark)
        {
            if (!IsHandleCreated) return;
            try
            {
                int value = dark ? 1 : 0;
                DwmSetWindowAttribute(Handle, 20 /* DWMWA_USE_IMMERSIVE_DARK_MODE */, ref value, sizeof(int));
            }
            catch { /* older Windows */ }
        }

        // VS Code "Dark Modern" / "Light Modern" side bar background
        private static Color BackgroundFor(bool dark) => dark ? Color.FromArgb(24, 24, 24) : Color.FromArgb(248, 248, 248);

        // ------------------------------------------------------------------ WebView2

        private async Task InitWebViewAsync()
        {
            try
            {
                var managedDir = Path.GetDirectoryName(typeof(ChatForm).Assembly.Location);
                try { CoreWebView2Environment.SetLoaderDllFolderPath(managedDir); } catch (Exception ex) { Log.Warn("SetLoaderDllFolderPath: " + ex.Message); }
                var dataDir = Path.Combine(Log.Directory, "WebView2");
                Directory.CreateDirectory(dataDir);
                var env = await CoreWebView2Environment.CreateAsync(null, dataDir, new CoreWebView2EnvironmentOptions());
                await _web.EnsureCoreWebView2Async(env);
                var core = _web.CoreWebView2;
                core.Settings.AreDevToolsEnabled = _config.DevTools;
                core.Settings.AreDefaultContextMenusEnabled = true;
                core.Settings.IsStatusBarEnabled = false;
                core.Settings.AreBrowserAcceleratorKeysEnabled = _config.DevTools;
                core.Settings.IsZoomControlEnabled = true;
                ApplyZoom();
                core.WebMessageReceived += OnWebMessage;
                core.NewWindowRequested += (s, e) => e.Handled = true;
                core.NavigationStarting += (s, e) => { if (_ready) e.Cancel = true; };
                core.NavigateToString(LoadHtml());
                Log.Info("WebView2 initialized, runtime " + env.BrowserVersionString);
            }
            catch (WebView2RuntimeNotFoundException)
            {
                ShowFallback(L.T("The Microsoft Edge WebView2 Runtime is not installed.\n\nIt is part of current Windows 10/11 installations; ask IT to install the \"Evergreen WebView2 Runtime\"."));
            }
            catch (Exception ex)
            {
                Log.Error("WebView2 init failed", ex);
                ShowFallback(L.T("Could not start the chat view:\n{0}\n\nSee {1}", ex.Message, Log.FilePath));
            }
        }

        /// <summary>
        /// The Size setting: the zoom of the whole chat page (like Ctrl + mouse wheel, which still works for the moment).
        /// CSS pixels stay CSS pixels, so the page's layout needs no changes.
        /// </summary>
        private void ApplyZoom()
        {
            int percent = _config.UiScale > 0 ? _config.UiScale : AgentConfig.DefaultUiScale;
            try { _web.ZoomFactor = Math.Max(50, Math.Min(300, percent)) / 100.0; } catch (Exception ex) { Log.Warn("Zoom: " + ex.Message); }
        }

        private void ShowFallback(string text)
        {
            _web.Visible = false;
            _fallback.Text = text;
            _fallback.Visible = true;
        }

        /// <summary>
        /// The page with a fresh Content-Security-Policy nonce (only its own script tag may run) and the logos put in
        /// (UI/Web/logo-*.svg, made by tools/New-LogoAssets.ps1).
        /// </summary>
        private static string LoadHtml()
        {
            var html = ReadResource("web/index.html")
                .Replace("<!--LOGO_FULL-->", ReadResource("web/logo-full.svg") ?? "")
                .Replace("<!--LOGO_SMALL-->", ReadResource("web/logo-small.svg") ?? "");
            var nonce = new byte[18];
            using (var rng = System.Security.Cryptography.RandomNumberGenerator.Create()) rng.GetBytes(nonce);
            return html.Replace("__CSP_NONCE__", Convert.ToBase64String(nonce));
        }

        private static string ReadResource(string name)
        {
            using (var s = typeof(ChatForm).Assembly.GetManifestResourceStream(name))
            {
                if (s == null) return null;
                using (var r = new StreamReader(s)) return r.ReadToEnd();
            }
        }

        private static readonly object WindowIconLock = new object();
        private static Icon _windowIcon;
        private static bool _windowIconLoaded;

        /// <summary>
        /// The PL/Pilot logo for the title bar and the taskbar, in PL/Pilot's blue (#005fb8) on light and dark title bars
        /// alike – the blue of the website (the user's choice).
        /// </summary>
        public static Icon WindowIcon()
        {
            lock (WindowIconLock)
            {
                if (_windowIconLoaded) return _windowIcon;
                _windowIconLoaded = true;
                try
                {
                    using (var s = typeof(ChatForm).Assembly.GetManifestResourceStream("icons/plpilot.ico"))
                        _windowIcon = s != null ? new Icon(s) : null;
                }
                catch (Exception ex) { Log.Warn("Window icon: " + ex.Message); }
                return _windowIcon;
            }
        }

        /// <summary>Address of our page; messages from anything else (it cannot navigate, but to be sure) are ignored.</summary>
        private string _pageSource;

        /// <summary>Sends a message to the page; record = keep it for the saved chat.</summary>
        private void Post(JObject message, bool record = true)
        {
            if (record) Record(message);
            var json = message.ToString(Formatting.None);
            if (MainThread.IsMainThread) PostCore(json);
            else MainThread.Post(() => PostCore(json));
        }

        private void PostCore(string json)
        {
            if (IsDisposed) return;
            if (!_ready || _web.CoreWebView2 == null) { _pending.Add(json); return; }
            try { _web.CoreWebView2.PostWebMessageAsJson(json); }
            catch (Exception ex) { Log.Warn("PostWebMessage failed: " + ex.Message); }
        }

        private void OnWebMessage(object sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            using (Fpu.Mask())
            {
                if (_pageSource == null) _pageSource = e.Source;
                else if (e.Source != _pageSource) { Log.Warn("Ignored a web message from " + e.Source); return; }
                JObject msg;
                try { msg = JObject.Parse(e.WebMessageAsJson); }
                catch { return; }
                try { HandleWebMessage(msg); }
                catch (Exception ex)
                {
                    Log.Error("Handling web message " + msg["type"] + " failed", ex);
                    Post(new JObject { ["type"] = "error", ["text"] = ex.Message });
                }
            }
        }

        private void HandleWebMessage(JObject msg)
        {
            switch ((string)msg["type"])
            {
                case "ready":
                    _ready = true;
                    Post(new JObject
                    {
                        ["type"] = "init",
                        ["dark"] = _lastDark,
                        ["context"] = ContextText(),
                        ["model"] = _config.Model,
                        ["lang"] = L.Lang,
                        ["version"] = typeof(ChatForm).Assembly.GetName().Version.ToString(3),
                        ["defaultPrompt"] = SystemPrompt.DefaultBasePrompt,
                        // the team settings may already name the server and the model
                        ["needsSetup"] = !File.Exists(AgentConfig.FilePath) && string.IsNullOrWhiteSpace(_config.Model),
                        ["config"] = _config.ToUiJson(),
                        ["defaults"] = SettingsDefaults(),
                        ["commands"] = CommandsJson(),
                        ["prompts"] = new JArray(PromptHistory.Texts(_config)),
                        ["guard"] = GuardJson(),
                        ["usage"] = _lastUsage,
                    }, false);
                    foreach (var p in _pending) _web.CoreWebView2.PostWebMessageAsJson(p);
                    _pending.Clear();
                    Post(TransactionJson(), false);
                    PostTitle();
                    UpdateContext();
                    RefreshSkillCommands();
                    break;

                case "window_exclude":
                    _session.SetWindowExcluded((string)msg["key"], (bool?)msg["excluded"] ?? false);
                    UpdateContext();
                    break;

                case "txn_commit":
                    EndTransaction(true);
                    break;

                case "txn_rollback":
                    EndTransaction(false);
                    break;

                case "send":
                {
                    // queued = the page knew the agent is busy and did not show the message in the chat
                    // selection = the chip "Lines … selected" was shown and not crossed out: the current selection goes with it
                    EditorSelection selection = null;
                    if ((bool?)msg["selection"] == true)
                        try { selection = CurrentSelection(); } catch (Exception ex) { Log.Warn("Reading the selection to send failed: " + ex.Message); }
                    HandleSend((string)msg["text"] ?? "", (string)msg["mode"] == "plan", pageShown: (bool?)msg["queued"] != true, selection: selection);
                    break;
                }

                case "mode":
                    // Agent / Plan switched while the agent works: the running request follows from its next step
                    _session.SetMode((string)msg["mode"] == "plan");
                    break;

                case "queue_remove":
                {
                    // removed, or taken back into the input box to edit it (null: the agent has read it already)
                    var item = _session.RemoveQueued((string)msg["id"]);
                    PostQueue();
                    if (item != null && (bool?)msg["edit"] == true)
                        Post(new JObject { ["type"] = "prefill", ["text"] = item.Text }, false);
                    break;
                }

                case "command":
                    HandleAction((string)msg["name"]);
                    break;

                case "stop":
                    _session.Cancel();
                    break;

                case "new_chat":
                    NewChat();
                    break;

                case "retry":
                    lock (_eventsLock)
                    {
                        int lastUser = -1;
                        for (int i = 0; i < _events.Count; i++) if ((string)_events[i]["type"] == "user") lastUser = i;
                        while (lastUser >= 0 && _events.Count > lastUser + 1) _events.RemoveAt(_events.Count - 1);
                    }
                    if (!_session.Retry()) Post(new JObject { ["type"] = "notice", ["text"] = L.T("Nothing to retry.") });
                    break;

                case "question_reply":
                    if (_questions.TryRemove((string)msg["id"], out var question))
                    {
                        var answer = ((string)msg["answer"] ?? "").Trim();
                        Record(new JObject { ["type"] = "question_done", ["id"] = (string)msg["id"], ["text"] = answer });
                        question.TrySetResult(answer);
                        // the answer may be the choice for objects with local files: show it above the input
                        Task.Delay(400).ContinueWith(_ => MainThread.Post(UpdateContext), TaskScheduler.Default);
                    }
                    break;

                case "change_target_reset":
                    _session.ResetChangeTarget();
                    UpdateContext();
                    break;

                case "approval_reply":
                    if (_approvals.TryRemove((string)msg["id"], out var pending))
                    {
                        bool approved = (bool?)msg["approved"] ?? false, always = (bool?)msg["always"] ?? false;
                        var feedback = (string)msg["feedback"];
                        Record(new JObject
                        {
                            ["type"] = "approval_done", ["id"] = (string)msg["id"], ["ok"] = approved,
                            ["text"] = approved ? L.T(always ? "Allowed (always for this chat)" : "Allowed") : L.T("Rejected") + (string.IsNullOrEmpty(feedback) ? "" : ": " + feedback),
                        });
                        pending.Tcs.TrySetResult(new ApprovalResult { Approved = approved, AlwaysForSession = always, Feedback = feedback });
                    }
                    break;

                case "skip_tool":
                    // the Skip button on a running step: only that tool call ends (it may have ended meanwhile)
                    _session.SkipTool((string)msg["callId"]);
                    break;

                case "open_diff":
                    if (_approvals.TryGetValue((string)msg["id"], out var pd) && pd.Request.DiffLeftText != null)
                    {
                        var r = pd.Request;
                        MainThread.Post(() => SafeIde(() => _ide.ShowDifferences(r.DiffLeftCaption, r.DiffLeftText, r.DiffRightCaption, r.DiffRightText)));
                    }
                    break;

                case "open_in_window":
                    var code = (string)msg["text"] ?? "";
                    MainThread.Post(() => SafeIde(() => _ide.NewWindow(IdeWindowType.Sql, code)));
                    break;

                case "open_file":
                {
                    // a file the agent created or changed (end of a request): only files in the project folder
                    var path = (string)msg["path"] ?? "";
                    string full = null, root = null;
                    try
                    {
                        full = Path.GetFullPath(path);
                        if (_config.HasWorkspace) root = Path.GetFullPath(_config.WorkspaceDir).TrimEnd('\\') + "\\";
                    }
                    catch { }
                    if (full == null || root == null || !full.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !File.Exists(full))
                    {
                        Post(new JObject { ["type"] = "error", ["text"] = L.T("The file {0} cannot be opened: it no longer exists or is not in the project folder.", path) }, false);
                        break;
                    }
                    MainThread.Post(() => SafeIde(() =>
                    {
                        if (!_ide.OpenFile(full)) Post(new JObject { ["type"] = "error", ["text"] = L.T("PL/SQL Developer could not open {0}.", full) }, false);
                    }));
                    break;
                }

                case "insert_code":
                    var mode = (string)msg["mode"];
                    var insert = (string)msg["text"] ?? "";
                    MainThread.Post(() => InsertCode(mode, insert));
                    break;

                case "revert":
                    var undoId = (string)msg["id"];
                    MainThread.Post(() => Revert(undoId));
                    break;

                case "restore_backup":
                    RestoreBackup((string)msg["id"]);
                    break;

                case "rewind_preview":
                    RewindPreview((string)msg["checkpoint"], (string)msg["callId"]);
                    break;

                case "rewind":
                    Rewind((string)msg["checkpoint"], (string)msg["callId"], (bool?)msg["edit"] ?? false);
                    break;

                case "guard_set":
                    var allow = msg["allow"]?.Type == JTokenType.Boolean ? (bool?)msg["allow"] : null;
                    var ctx = _ide.GetContext();
                    _session.Guard.SetOverride($"{ctx.User}@{ctx.Database}", allow);
                    Log.Info($"Production guard override for {ctx.User}@{ctx.Database}: {(allow == null ? "default" : allow.Value ? "unlocked" : "locked")}");
                    UpdateContext();
                    break;

                case "list_chats":
                    PostChats();
                    break;

                case "open_chat":
                    OpenChat((string)msg["id"]);
                    break;

                case "rename_chat":
                    RenameChat((string)msg["id"], (string)msg["title"]);
                    break;

                case "delete_chat":
                    var delId = (string)msg["id"];
                    ChatStore.Delete(delId);
                    if (delId == _chatId)
                    {
                        // the open chat: gone from the view and from the agent's conversation as well (a running request is
                        // stopped), and not saved again under a new id
                        NewChat(save: false);
                        Post(new JObject { ["type"] = "cleared" }, false);
                        Log.Info("User deleted the open chat");
                    }
                    PostChats();
                    break;

                case "mention_query":
                    var q = (string)msg["q"] ?? "";
                    Task.Run(() =>
                    {
                        var items = Mentions.Suggest(q, _session.UserActionContext());
                        Post(new JObject { ["type"] = "mention_results", ["q"] = q, ["items"] = items }, false);
                    });
                    break;

                case "copy":
                    try { Clipboard.SetText((string)msg["text"] ?? " "); } catch (Exception ex) { Log.Warn("Clipboard: " + ex.Message); }
                    break;

                case "open_url":
                    var url = (string)msg["url"] ?? "";
                    if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                        Process.Start(url);
                    break;

                case "open_log":
                    if (File.Exists(Log.FilePath)) Process.Start("notepad.exe", "\"" + Log.FilePath + "\"");
                    break;

                case "open_backups":
                    Directory.CreateDirectory(BackupStore.Directory);
                    Process.Start("explorer.exe", "\"" + BackupStore.Directory + "\"");
                    break;

                case "delete_history":
                    DeleteHistory();
                    break;

                case "memories_list":
                    PostMemories(null);
                    break;

                case "memory_delete":
                {
                    var id = (string)msg["id"];
                    Task.Run(() =>
                    {
                        try { if (MemoryStore.Delete(_config, id)) Log.Info($"User deleted memory {id}"); }
                        catch (Exception ex) { Log.Warn("Deleting a memory failed: " + ex.Message); }
                        PostMemories(null);
                    });
                    break;
                }

                case "memory_delete_all":
                    Task.Run(() =>
                    {
                        string text;
                        try { text = L.T("Deleted memory entries: {0}.", MemoryStore.DeleteAll()); }
                        catch (Exception ex) { text = ex.Message; }
                        PostMemories(text);
                    });
                    break;

                case "get_settings":
                    PostSettings();
                    break;

                case "rules_info":
                    PostRulesInfo((string)msg["path"]);
                    break;

                case "browse_rules":
                    var currentRules = (string)msg["current"];
                    MainThread.Post(() =>
                    {
                        using (var dlg = new OpenFileDialog
                        {
                            Title = L.T("Company rules file (Markdown)"),
                            Filter = "Markdown (*.md)|*.md|All files (*.*)|*.*",
                            CheckFileExists = false,
                            FileName = RulesLoader.EditableFile(currentRules),
                        })
                        {
                            if (dlg.ShowDialog(this) == DialogResult.OK)
                            {
                                Post(new JObject { ["type"] = "rules_path", ["path"] = dlg.FileName }, false);
                                PostRulesInfo(dlg.FileName);
                            }
                        }
                    });
                    break;

                case "load_rules_file":
                    var editPath = RulesLoader.EditableFile((string)msg["path"]);
                    Task.Run(() =>
                    {
                        try
                        {
                            bool exists = File.Exists(editPath);
                            var template = L.German ? RulesLoader.TemplateDe : RulesLoader.Template;
                            var text = exists ? TextFile.Read(editPath, out _) : template;
                            Post(new JObject { ["type"] = "rules_file", ["path"] = editPath, ["text"] = text, ["exists"] = exists, ["template"] = template }, false);
                        }
                        catch (Exception ex)
                        {
                            Post(new JObject { ["type"] = "rules_saved", ["ok"] = false, ["error"] = $"Could not read {editPath}: {ex.Message}" }, false);
                        }
                    });
                    break;

                case "save_rules_file":
                    var savePath = (string)msg["path"];
                    var rulesText = (string)msg["text"] ?? "";
                    Task.Run(() =>
                    {
                        try
                        {
                            RulesLoader.Save(savePath, rulesText);
                            Log.Info("Company rules saved: " + savePath);
                            _session.UpdateConfig(_config); // rebuild the system prompt with the next message
                            Post(new JObject { ["type"] = "rules_saved", ["ok"] = true, ["path"] = savePath }, false);
                        }
                        catch (Exception ex)
                        {
                            Post(new JObject { ["type"] = "rules_saved", ["ok"] = false, ["error"] = $"Could not save {savePath}: {ex.Message}" }, false);
                        }
                    });
                    break;

                case "preview_prompt":
                    var previewCfg = _config.Clone();
                    previewCfg.UpdateFromUi((JObject)msg["config"]);
                    Task.Run(() =>
                    {
                        DatabaseInfo database = null;
                        try { database = _session.Database(); }
                        catch (Exception ex) { Log.Warn("Prompt preview without database facts: " + ex.Message); }
                        var text = SystemPrompt.Build(previewCfg, previewCfg.HasWorkspace, database, _session.McpPromptSection);
                        Post(new JObject { ["type"] = "prompt_preview", ["text"] = text, ["chars"] = text.Length, ["tokens"] = (int)(text.Length / 3.5) }, false);
                    });
                    break;

                case "save_settings":
                    SaveSettings((JObject)msg["config"]);
                    break;

                case "skills_info":
                    PostSkills((JObject)msg["config"], (int?)msg["seq"] ?? 0);
                    break;

                case "browse_skills":
                    var currentSkills = (string)msg["current"];
                    MainThread.Post(() =>
                    {
                        var first = (currentSkills ?? "").Split(';').Select(RulesLoader.Expand).FirstOrDefault(Directory.Exists);
                        using (var dlg = new FolderBrowserDialog { Description = L.T("Folder with skills (one sub folder with a SKILL.md per skill)"), SelectedPath = first ?? "" })
                        {
                            if (dlg.ShowDialog(this) == DialogResult.OK)
                                Post(new JObject { ["type"] = "skills_path", ["path"] = dlg.SelectedPath }, false);
                        }
                    });
                    break;

                case "new_skill":
                    var newSkillCfg = _config.Clone();
                    if (msg["config"] is JObject newSkillUi) newSkillCfg.UpdateFromUi(newSkillUi);
                    Post(new JObject
                    {
                        ["type"] = "skill_file", ["path"] = null, ["dir"] = SkillsLoader.NewSkillDir(newSkillCfg),
                        ["text"] = L.German ? SkillsLoader.TemplateDe : SkillsLoader.Template,
                    }, false);
                    break;

                case "load_skill_file":
                    var skillPath = (string)msg["path"] ?? "";
                    Task.Run(() =>
                    {
                        try
                        {
                            if (!Path.GetFileName(skillPath).Equals(SkillsLoader.FileName, StringComparison.OrdinalIgnoreCase)) throw new IOException(L.T("Not a skill file."));
                            Post(new JObject { ["type"] = "skill_file", ["path"] = skillPath, ["text"] = TextFile.Read(skillPath, out _) }, false);
                        }
                        catch (Exception ex)
                        {
                            Post(new JObject { ["type"] = "skill_saved", ["ok"] = false, ["error"] = L.T("Could not read {0}: {1}", skillPath, ex.Message) }, false);
                        }
                    });
                    break;

                case "save_skill_file":
                    var saveSkillPath = (string)msg["path"];
                    var saveSkillDir = (string)msg["dir"];
                    var skillText = (string)msg["text"] ?? "";
                    Task.Run(() =>
                    {
                        try
                        {
                            if (saveSkillPath != null && !Path.GetFileName(saveSkillPath).Equals(SkillsLoader.FileName, StringComparison.OrdinalIgnoreCase))
                                throw new IOException(L.T("Not a skill file."));
                            var saved = SkillsLoader.Save(saveSkillPath, saveSkillDir, skillText);
                            Log.Info("Skill saved: " + saved);
                            _session.UpdateConfig(_config); // the skill list of the system prompt is rebuilt with the next message
                            Post(new JObject { ["type"] = "skill_saved", ["ok"] = true, ["path"] = saved }, false);
                            RefreshSkillCommands();
                        }
                        catch (Exception ex)
                        {
                            Post(new JObject { ["type"] = "skill_saved", ["ok"] = false, ["error"] = ex.Message }, false);
                        }
                    });
                    break;

                case "open_skill_folder":
                    var skillDir = (string)msg["path"] ?? "";
                    if (Directory.Exists(skillDir)) Process.Start("explorer.exe", "\"" + skillDir + "\"");
                    break;

                case "export_settings":
                    ExportSettings((JObject)msg["config"]);
                    break;

                case "import_settings":
                    ImportSettings((JObject)msg["config"]);
                    break;

                case "detect_context":
                    DetectContext((JObject)msg["config"]);
                    break;

                case "test_connection":
                    TestConnection((JObject)msg["config"]);
                    break;

                case "mcp_test":
                    TestMcpServer((string)msg["uid"], (JObject)msg["server"], (JObject)msg["config"]);
                    break;

                case "mcp_status":
                    Post(new JObject { ["type"] = "mcp_status", ["servers"] = _session.Mcp.StatusJson() }, false);
                    break;

                case "mcp_team":
                    PostMcpTeam((string)msg["path"]);
                    break;

                case "browse_mcp_config":
                    var currentMcp = (string)msg["current"];
                    MainThread.Post(() =>
                    {
                        var start = McpTeamConfig.ConfiguredFile(currentMcp);
                        using (var dlg = new OpenFileDialog
                        {
                            Title = L.T("Team MCP configuration (mcp.json)"),
                            Filter = "JSON (*.json)|*.json|All files (*.*)|*.*",
                            FileName = start.Length > 0 ? start : McpTeamConfig.FileName,
                        })
                        {
                            if (dlg.ShowDialog(this) == DialogResult.OK)
                            {
                                Post(new JObject { ["type"] = "mcp_config_path", ["path"] = dlg.FileName }, false);
                                PostMcpTeam(dlg.FileName);
                            }
                        }
                    });
                    break;

                case "browse_folder":
                    var current = (string)msg["current"];
                    MainThread.Post(() =>
                    {
                        using (var dlg = new FolderBrowserDialog { Description = L.T("Project folder for the agent (SQL / PL/SQL files, AGENTS.md)"), SelectedPath = current ?? "" })
                        {
                            if (dlg.ShowDialog(this) == DialogResult.OK)
                                Post(new JObject { ["type"] = "folder", ["path"] = dlg.SelectedPath }, false);
                        }
                    });
                    break;
            }
        }

        // ------------------------------------------------------------------ sending, commands

        /// <param name="pageShown">The page already shows the message in the chat (it did not know the agent is busy).</param>
        /// <param name="fromQueue">A queued message sent after the run (already in the prompt history, the queue is not read again).</param>
        private void HandleSend(string text, bool planMode, bool pageShown = true, bool fromQueue = false, EditorSelection selection = null)
        {
            if (string.IsNullOrWhiteSpace(_config.BaseUrl) || string.IsNullOrWhiteSpace(_config.Model))
            {
                Post(new JObject { ["type"] = "error", ["text"] = L.T("Please configure the LLM server and model first (Settings).") });
                return;
            }
            if (!fromQueue) RememberPrompt(text);
            var cmd = Commands.Find(text, _config, out var args, _session.Mcp.PromptCommands());
            if (cmd != null && cmd.Kind == "action") { HandleAction(cmd.Name); return; }

            // the prompt of an MCP server is filled in by the server first (in the background, the agent shows busy);
            // "/server:prompt" of a configured server that is still connecting waits for it
            var mcpCommand = System.Text.RegularExpressions.Regex.Match(text, @"^\s*/(([\w-]+):[\w.-]+)(?:\s+([\s\S]*))?$");
            bool isMcp = (cmd != null && cmd.Kind == "mcp") || (cmd == null && mcpCommand.Success && _session.Mcp.IsServer(mcpCommand.Groups[2].Value));

            // /skill without a name lists the skills, /skill <address> installs skills: no request, also while the agent works
            if (cmd != null && cmd.Kind == "skillcmd" && ((args ?? "").Trim().Length == 0 || SkillCommand.IsAddress(args)))
            {
                if (pageShown) Post(new JObject { ["type"] = "user_retract" }, false); // the answer repeats the command
                RunSkillListOrInstall((args ?? "").Trim());
                return;
            }

            // the agent waits for the answer to its question (ask_user): text typed into the input box is that answer – queued,
            // it would wait for the end of a step that cannot end without the answer
            if (cmd == null && !isMcp && !fromQueue && AnswerPendingQuestion(text))
            {
                if (pageShown) Post(new JObject { ["type"] = "user_retract" }, false);
                return;
            }

            // messages queued during the last run go first (the run has just ended and they are not sent yet)
            if (!fromQueue && !_session.IsBusy && _session.HasQueuedMessages) ProcessQueue();
            if (_session.IsBusy || !StartRequest(text, planMode, cmd, args, isMcp ? mcpCommand : null, pageShown, selection))
            {
                // the agent is working: the message waits until its current step has finished (a command until the request has)
                _session.Enqueue(text, planMode, isCommand: cmd != null || isMcp);
                if (pageShown) Post(new JObject { ["type"] = "user_retract" }, false); // it shows up in the queue instead
                PostQueue();
            }
        }

        /// <summary>Starts a request; false if the agent is busy.</summary>
        private bool StartRequest(string text, bool planMode, ChatCommand cmd, string args, System.Text.RegularExpressions.Match mcpCommand, bool pageShown,
                                  EditorSelection selection = null)
        {
            bool typed = cmd == null && mcpCommand == null; // the user's own words (not a command, skill or server prompt)
            Func<CancellationToken, Task<string>> expand = null;
            if (mcpCommand != null)
            {
                var name = mcpCommand.Groups[1].Value;
                var mcpArgs = mcpCommand.Groups[3].Success ? mcpCommand.Groups[3].Value.Trim() : "";
                expand = ct => _session.Mcp.ExpandPromptCommandAsync(name, mcpArgs, ct);
                cmd = null;
            }
            // /skill name: the skill, pulled from the skill sources first if it is not here yet (in the background, the agent is busy)
            if (cmd != null && cmd.Kind == "skillcmd")
            {
                var (skillName, rest) = SkillCommand.Split(args);
                var cfg = _config;
                expand = async ct =>
                {
                    var message = await SkillCommand.ResolveAsync(cfg, skillName, rest,
                        n => Post(new JObject { ["type"] = "notice", ["text"] = n }), ct).ConfigureAwait(false);
                    RefreshSkillCommands();
                    return message;
                };
                cmd = null;
            }
            // a skill: its instructions are read in the background (the folder may be on a network share)
            if (cmd != null && cmd.Kind == "skill")
            {
                var skillCommand = cmd;
                var skillArgs = args;
                expand = ct => Task.Run(() => Commands.Expand(skillCommand, skillArgs), ct);
                cmd = null;
            }
            var llmText = cmd != null && expand == null ? Commands.Expand(cmd, args) : text;
            var checkpoint = "c" + Guid.NewGuid().ToString("N").Substring(0, 10);
            var userEvent = new JObject { ["type"] = "user", ["text"] = text, ["mode"] = planMode ? "plan" : "agent", ["checkpoint"] = checkpoint };
            Record(userEvent); // before Send: the run starts immediately and records its own events
            if (!_session.Send(llmText, planMode, checkpoint, expand, typed, selection))
            {
                lock (_eventsLock) _events.Remove(_events.LastOrDefault(e => (string)e["type"] == "user" && (string)e["text"] == text));
                return false;
            }
            // the page shows the message itself when it sends it; a queued one is shown now, as the request it has become
            Post(pageShown ? new JObject { ["type"] = "checkpoint", ["id"] = checkpoint } : userEvent, false);
            PostTitle(); // the first message names a new chat until the model has named it
            return true;
        }

        /// <summary>/skill without a name (list) or with an address (install), in the background.</summary>
        private void RunSkillListOrInstall(string address)
        {
            var cfg = _config;
            if (address.Length > 0) Post(new JObject { ["type"] = "notice", ["text"] = L.T("Installing skills from {0}…", address) }, false);
            Task.Run(() =>
            {
                try
                {
                    var markdown = address.Length == 0 ? SkillCommand.ListMarkdown(cfg) : SkillCommand.Install(address, cfg).Markdown();
                    Post(new JObject { ["type"] = "info", ["markdown"] = markdown });
                    if (address.Length > 0) RefreshSkillCommands();
                }
                catch (CommandException ex) { Post(new JObject { ["type"] = "error", ["text"] = ex.Message }); }
                catch (Exception ex)
                {
                    Log.Error("/skill failed", ex);
                    Post(new JObject { ["type"] = "error", ["text"] = ex.GetBaseException().Message });
                }
            });
        }

        /// <summary>The queue above the input box (any thread).</summary>
        private void PostQueue() => Post(new JObject
        {
            ["type"] = "queue",
            ["items"] = new JArray(_session.QueuedMessages().Select(q => new JObject { ["id"] = q.Id, ["text"] = q.Text, ["command"] = q.IsCommand })),
        }, false);

        /// <summary>
        /// After a run (UI thread): messages that are still queued – sent while the model wrote its final answer, or
        /// commands – become the next request(s), one after another. After Stop or an error they go back into the input
        /// box instead: the user decides whether they still fit.
        /// </summary>
        private void ProcessQueue()
        {
            while (!_session.IsBusy && _session.HasQueuedMessages)
            {
                if (_session.LastOutcome != RunOutcome.Completed)
                {
                    var all = _session.TakeAllQueued();
                    PostQueue();
                    Post(new JObject { ["type"] = "prefill", ["text"] = string.Join("\n\n", all.Select(q => q.Text)) }, false);
                    Post(new JObject { ["type"] = "notice", ["text"] = L.T("The request ended before the agent read your queued message(s): they are back in the input box.") }, false);
                    return;
                }
                var next = _session.TakeQueued(commands: true);
                PostQueue();
                if (next.Count == 0) return;
                Log.Info($"{next.Count} queued message(s) sent as the next request");
                HandleSend(string.Join("\n\n", next.Select(q => q.Text.Trim())), next[next.Count - 1].PlanMode, pageShown: false, fromQueue: true);
            }
        }

        private void HandleAction(string name)
        {
            switch (name)
            {
                case "new":
                    NewChat();
                    Post(new JObject { ["type"] = "cleared" }, false);
                    break;
                case "compact":
                    if (!_session.CompactNow()) Post(new JObject { ["type"] = "notice", ["text"] = L.T("The agent is busy.") });
                    break;
                case "help":
                    var sb = new StringBuilder(L.T("**Commands** (type `/` in the input box):") + "\n\n");
                    foreach (var c in AllCommands())
                        sb.Append($"- `/{c.Name}`: {(c.Kind == "mcp" ? c.Description : L.T(c.Description ?? ""))}{(c.Source != "built-in" ? $" _({c.Source})_" : "")}\n");
                    sb.Append("\n").Append(L.T("Own commands: Settings → Custom commands, or `.plsqlagent/commands/<name>.md` in the project folder. Mention objects or files with `@NAME` to attach their source."));
                    if (_session.Mcp.PromptCommands().Count > 0 || _session.Mcp.StatusJson().Any(s => (int?)s["resources"] > 0 || (s["templates"] as JArray)?.Count > 0))
                        sb.Append(" ").Append(L.T("Commands named `/server:prompt` are prompts of your MCP servers; `@server:name` attaches a resource of an MCP server."));
                    Post(new JObject { ["type"] = "info", ["markdown"] = sb.ToString() });
                    break;
            }
        }

        /// <summary>Built-in and own commands plus the prompts of the connected MCP servers.</summary>
        private List<ChatCommand> AllCommands() => Commands.All(_config, _session.Mcp.PromptCommands());

        private JArray CommandsJson() =>
            new JArray(AllCommands().Select(c => new JObject { ["name"] = c.Name, ["description"] = c.Kind == "mcp" ? c.Description : L.T(c.Description ?? ""), ["kind"] = c.Kind }));

        /// <summary>MCP servers connected or lost: new slash commands; the settings page shows the state.</summary>
        private void OnMcpChanged()
        {
            if (!_ready) return;
            Post(new JObject { ["type"] = "commands", ["items"] = CommandsJson() }, false);
            Post(new JObject { ["type"] = "mcp_status", ["servers"] = _session.Mcp.StatusJson() }, false);
        }

        /// <summary>The servers of the team MCP configuration for the settings page (read in the background: network share).</summary>
        private void PostMcpTeam(string configuredPath)
        {
            var cfg = _config.Clone();
            cfg.McpConfigPath = configuredPath ?? "";
            Task.Run(() =>
            {
                JObject team;
                try { team = McpTeamConfig.ToUiJson(McpTeamConfig.Load(cfg)); }
                catch (Exception ex) { team = new JObject { ["servers"] = new JArray(), ["info"] = ex.Message }; }
                team["type"] = "mcp_team";
                Post(team, false);
                Post(new JObject { ["type"] = "mcp_status", ["servers"] = _session.Mcp.StatusJson() }, false);
            });
        }

        private void RememberPrompt(string text) => PromptHistory.Remember(text, _config);

        // ------------------------------------------------------------------ editor actions from the chat

        private void InsertCode(string mode, string text)
        {
            try
            {
                var c = _ide.GetContext();
                if (!c.HasEditor) throw new IdeException(L.T("Open an editor window (SQL, Program, Test or Command window) first."));
                var before = _ide.GetEditorText();
                var after = mode == "selection"
                    ? EditorText.ReplaceSelection(before, _ide.GetSelectedText(), c.CursorLine, c.CursorColumn, text)
                    : EditorText.InsertAt(before, c.CursorLine, c.CursorColumn, text);
                _ide.ReplaceEditorText(before, after);
                var id = EditJournal.Add(new EditJournal.Record { Kind = "editor", Label = c.WindowLabel, Before = before, After = after });
                _session.Journal?.Add(new ChangeRecord
                {
                    Kind = ChangeRecord.Editor, Label = c.WindowNameUi, Before = before, After = after, UndoId = id, Checkpoint = _session.CurrentCheckpoint,
                });
                Post(new JObject
                {
                    ["type"] = "applied",
                    ["text"] = mode == "selection" ? L.T("Replaced the selection in the editor.") : L.T("Inserted at line {0} in the editor.", c.CursorLine),
                    ["undo"] = new JObject { ["id"] = id, ["label"] = "editor" },
                });
            }
            catch (Exception ex)
            {
                Post(new JObject { ["type"] = "error", ["text"] = ex.Message });
            }
        }

        private void Revert(string id)
        {
            var r = EditJournal.Get(id);
            string error = null;
            if (r == null) error = L.T("Undo information is no longer available (it is kept until PL/SQL Developer is closed).");
            else
            {
                try
                {
                    if (r.Kind == "editor")
                    {
                        _ide.ReplaceEditorText(r.After, r.Before);
                    }
                    else
                    {
                        string current = File.Exists(r.Path) ? TextFile.Read(r.Path, out _) : null;
                        if (current != r.After) throw new IdeException(L.T("The file was changed after the edit; not reverted."));
                        if (r.Before == null) File.Delete(r.Path);
                        else TextFile.Write(r.Path, r.Before, r.Encoding);
                    }
                }
                catch (IdeException ex) when (r.Kind == "editor")
                {
                    error = L.T("Not reverted: the editor content changed after the edit, or a different window is active. Activate the window or use Undo (Ctrl+Z) in the editor.") +
                            " (" + ex.Message + ")";
                }
                catch (Exception ex)
                {
                    error = L.T("Not reverted: {0}", ex.Message);
                }
            }
            if (error == null)
            {
                EditJournal.Remove(id);
                _session.Journal?.MarkReverted(id);
                _session.AddNote($"The user reverted your edit of {r.Label}; it has its previous content again.");
            }
            Post(new JObject { ["type"] = "undo_done", ["id"] = id, ["ok"] = error == null, ["text"] = error ?? L.T("Reverted.") });
        }

        private void RestoreBackup(string id)
        {
            Task.Run(() =>
            {
                string text;
                bool ok = false;
                try
                {
                    var entry = BackupStore.Get(id);
                    var ctx = _session.UserActionContext();
                    var guard = _session.CurrentGuard();
                    if (entry == null) text = L.T("Backup not found.");
                    else if (guard.ReadOnly) text = L.T("Not restored: the agent is read-only on this connection. Unlock the connection in the chat header first.");
                    else if (!string.Equals(entry.Connection, ctx.ConnectionLabel, StringComparison.OrdinalIgnoreCase))
                        text = L.T("Not restored: the backup belongs to {0}, but PL/SQL Developer is connected to {1}.", entry.Connection, ctx.ConnectionLabel);
                    else
                    {
                        text = RestoreBackupTool.RestoreNow(ctx, entry);
                        ok = text.IndexOf("FAILED", StringComparison.Ordinal) < 0;
                        if (ok) _session.Journal?.MarkReverted(id);
                        _session.AddNote($"The user restored {entry.Label} from backup {entry.Id}: {text.Replace('\n', ' ')}");
                    }
                }
                catch (Exception ex)
                {
                    text = L.T("Restore failed: {0}", ex.Message);
                }
                Post(new JObject { ["type"] = "restore_done", ["id"] = id, ["ok"] = ok, ["text"] = text });
            });
        }

        // ------------------------------------------------------------------ uncommitted changes of the agent's session

        private void OnTransactionChanged() => Post(TransactionJson(), false);

        /// <summary>The guard badge may change once the database's own names are known.</summary>
        private void OnDatabaseIdentityChanged() => MainThread.Post(UpdateContext);

        private JObject TransactionJson()
        {
            var txn = _ide.PendingTransaction;
            return new JObject
            {
                ["type"] = "txn",
                ["active"] = txn != null,
                ["id"] = txn,
                ["own"] = _ide.UsesOwnSession,
                ["statements"] = new JArray(ChangeJournal.StatementsInTransaction(txn)),
                // rows of the change summaries in the chat follow the transaction: committed / rolled back once it has ended
                ["outcomes"] = ChangeJournal.OutcomesJson(),
            };
        }

        /// <summary>Commit / Rollback button for the open transaction of the agent's own session.</summary>
        private void EndTransaction(bool commit)
        {
            if (_session.IsBusy) { Post(new JObject { ["type"] = "notice", ["text"] = L.T("Stop the agent before committing or rolling back.") }, false); return; }
            if (!_ide.UsesOwnSession) { Post(new JObject { ["type"] = "notice", ["text"] = L.T("The agent uses the main session of PL/SQL Developer: commit or roll back there.") }, false); return; }
            var txn = _ide.PendingTransaction;
            if (txn == null) { Post(TransactionJson(), false); return; }
            var statements = ChangeJournal.StatementsInTransaction(txn);
            Task.Run(() =>
            {
                try
                {
                    ChangeJournal.SetOutcome(txn, commit ? ChangeJournal.Committed : ChangeJournal.RolledBack);
                    var res = _ide.Execute(commit ? "commit" : "rollback");
                    if (!res.Ok) { ChangeJournal.SetOutcome(txn, null); throw new IdeException(res.ErrorMessage); }
                    if (!commit) ChangeJournal.MarkTransactionReverted(txn);
                    var list = statements.Count == 0 ? "" : ": " + string.Join("; ", statements);
                    Log.Info((commit ? "User committed" : "User rolled back") + " the agent's transaction " + txn + list);
                    _session.AddNote(commit
                        ? "The user COMMITTED the pending data changes of your database session" + list + "."
                        : "The user ROLLED BACK the pending data changes of your database session" + list + "; they no longer exist.");
                    Post(new JObject { ["type"] = "applied", ["text"] = commit ? L.T("Committed the changes of the agent.") : L.T("Rolled back the changes of the agent.") });
                }
                catch (Exception ex)
                {
                    Post(new JObject { ["type"] = "error", ["text"] = (commit ? "COMMIT: " : "ROLLBACK: ") + ex.Message });
                }
                Post(TransactionJson(), false);
            });
        }

        // ------------------------------------------------------------------ rewind

        /// <summary>Where undoing starts: the beginning of a user message or the first change of a tool call.</summary>
        private int? RewindStart(ChangeJournal journal, string checkpoint, string callId) =>
            journal == null ? null : checkpoint != null ? journal.StartOfCheckpoint(checkpoint) : journal.StartOfCall(callId);

        /// <summary>Shows what a rewind would undo (and what not) before anything is changed.</summary>
        private void RewindPreview(string checkpoint, string callId)
        {
            if (_session.IsBusy) { Post(new JObject { ["type"] = "notice", ["text"] = L.T("Stop the agent before rewinding.") }, false); return; }
            var journal = _session.Journal;
            Task.Run(() =>
            {
                var json = new JObject { ["type"] = "rewind_plan", ["checkpoint"] = checkpoint, ["callId"] = callId };
                try
                {
                    var start = RewindStart(journal, checkpoint, callId);
                    var items = new JArray();
                    int undoable = 0;
                    if (start != null)
                    {
                        var plan = Rewinder.Plan(journal, start.Value, _session.UserActionContext(), _session.CurrentGuard());
                        foreach (var s in plan.Steps) items.Add(new JObject { ["text"] = s.Text, ["problem"] = s.Problem });
                        foreach (var r in plan.NotUndoable) items.Add(new JObject { ["text"] = r.Label, ["notUndoable"] = true });
                        undoable = plan.Undoable;
                    }
                    json["items"] = items;
                    json["undoable"] = undoable;
                    json["known"] = start != null;
                    json["canEdit"] = checkpoint != null && _session.CanTruncateAt(checkpoint);
                }
                catch (Exception ex)
                {
                    Log.Error("Rewind preview failed", ex);
                    json["error"] = ex.Message;
                }
                Post(json, false);
            });
        }

        /// <summary>
        /// Undoes the changes from the given point on (newest first). With <paramref name="edit"/> the conversation is
        /// also cut off before the user message, whose text goes back into the input box.
        /// </summary>
        private void Rewind(string checkpoint, string callId, bool edit)
        {
            if (_session.IsBusy) { Post(new JObject { ["type"] = "notice", ["text"] = L.T("Stop the agent before rewinding.") }, false); return; }
            var journal = _session.Journal;
            Task.Run(() =>
            {
                var lines = new List<string>();
                var reverted = new JArray();
                var revertedCalls = new JArray();
                var notUndone = new List<string>();
                try
                {
                    var start = RewindStart(journal, checkpoint, callId);
                    if (start != null)
                    {
                        var ctx = _session.UserActionContext();
                        var plan = Rewinder.Plan(journal, start.Value, ctx, _session.CurrentGuard());
                        lines = Rewinder.Execute(plan, ctx, journal);
                        foreach (var s in plan.Steps)
                        {
                            if (s.Record.Reverted) { if (s.Record.UndoId != null) reverted.Add(s.Record.UndoId); if (s.Record.BackupId != null) reverted.Add(s.Record.BackupId); }
                            else notUndone.Add(s.Record.Label);
                        }
                        notUndone.AddRange(plan.NotUndoable.Select(r => r.Label));
                        foreach (var call in plan.Steps.Select(s => s.Record.CallId).Where(c => c != null).Distinct())
                            if (journal.IsFullyReverted(call)) revertedCalls.Add(call);
                        var undone = plan.Steps.Where(s => s.Record.Reverted).Select(s => s.Record.Label).ToList();
                        Log.Info($"Rewind ({checkpoint ?? callId}): {undone.Count} change(s) undone, {notUndone.Count} not");
                        if (!edit && undone.Count > 0)
                            _session.AddNote("The user rewound (undid) your changes from that point on: " + string.Join("; ", undone) +
                                             " are back to their previous state" + (notUndone.Count > 0 ? "; NOT undone: " + string.Join("; ", notUndone) : "") + ".");
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("Rewind failed", ex);
                    lines.Add("✗ " + ex.Message);
                }

                string prompt = null;
                bool truncated = false;
                if (edit && checkpoint != null && _session.TruncateAt(checkpoint))
                {
                    truncated = true;
                    lock (_eventsLock)
                    {
                        int idx = -1;
                        for (int i = 0; i < _events.Count; i++)
                            if ((string)_events[i]["type"] == "user" && (string)_events[i]["checkpoint"] == checkpoint) idx = i;
                        if (idx >= 0)
                        {
                            prompt = (string)_events[idx]["text"];
                            while (_events.Count > idx) _events.RemoveAt(_events.Count - 1);
                        }
                    }
                    if (notUndone.Count > 0)
                        _session.AddNote("Changes of an earlier attempt that were NOT undone and are still in place: " + string.Join("; ", notUndone) + ".");
                }

                Post(new JObject { ["type"] = "rewind_done", ["checkpoint"] = checkpoint, ["callId"] = callId, ["truncated"] = truncated, ["prompt"] = prompt }, false);
                if (lines.Count > 0)
                    Post(new JObject { ["type"] = "rewound", ["lines"] = new JArray(lines), ["reverted"] = reverted, ["revertedCalls"] = revertedCalls });
                if (truncated)
                {
                    // the first message itself was taken back to be edited: the model's name told what it asked, so the next
                    // first message gets a new one (a name the user gave stays)
                    bool anyUser;
                    lock (_eventsLock) anyUser = _events.Any(e => (string)e["type"] == "user");
                    if (!anyUser && _titleSource == "model") { _chatTitle = null; _titleSource = null; _titleTried = false; }
                    PostTitle();
                }
                SaveChat();
            });
        }

        // ------------------------------------------------------------------ saved chats

        private static string NewChatId() => DateTime.Now.ToString("yyyyMMdd-HHmmss-") + Guid.NewGuid().ToString("N").Substring(0, 6);

        private void Record(JObject m)
        {
            var type = (string)m["type"];
            lock (_eventsLock)
            {
                switch (type)
                {
                    case "user": case "tool_start": case "tool_end": case "notice": case "error": case "info":
                    case "attachments": case "compacted": case "applied": case "approval": case "approval_done": case "approval_auto":
                    case "undo_done": case "restore_done": case "tasks": case "subtask_step": case "rewound":
                    case "question": case "question_done": case "user_queued": case "files_changed":
                        _events.Add(m.DeepClone());
                        break;
                    case "approval_cancel":
                        _events.Add(new JObject { ["type"] = "approval_done", ["id"] = m["id"], ["ok"] = false, ["text"] = L.T("Cancelled") });
                        break;
                    case "question_cancel":
                        _events.Add(new JObject { ["type"] = "question_done", ["id"] = m["id"], ["cancelled"] = true, ["text"] = "" });
                        break;
                    case "assistant_start":
                        var ev = new JObject { ["type"] = "assistant_full", ["id"] = m["id"], ["text"] = "", ["reasoning"] = "" };
                        _assistantEvents[(string)m["id"]] = ev;
                        _events.Add(ev);
                        break;
                    case "delta":
                    case "reasoning":
                        if (_assistantEvents.TryGetValue((string)m["id"], out var a))
                        {
                            var field = type == "delta" ? "text" : "reasoning";
                            a[field] = (string)a[field] + (string)m["text"];
                        }
                        break;
                }
            }
        }

        private void SaveChat()
        {
            ChatRecord record;
            lock (_eventsLock)
            {
                var firstUser = _events.FirstOrDefault(e => (string)e["type"] == "user");
                if (firstUser == null || _session.MessageCount == 0) return;
                var ctx = SafeContext();
                record = new ChatRecord
                {
                    Id = _chatId,
                    Title = _chatTitle ?? ChatStore.MakeTitle((string)firstUser["text"]),
                    TitleSource = _chatTitle != null ? _titleSource : null,
                    Created = _chatCreated,
                    Updated = DateTime.Now,
                    Connection = ctx?.Connected == true ? $"{ctx.User}@{ctx.Database}" : "",
                    Model = _config.Model,
                    Messages = _events.Count(e => (string)e["type"] == "user"),
                    History = _session.ExportHistory(),
                    Events = (JArray)_events.DeepClone(),
                    Checkpoints = _session.ExportCheckpoints(),
                };
            }
            if (!_config.SaveChatHistory) return; // history switched off: nothing is written to disk
            try
            {
                ChatStore.Save(LocalData.ForStorage(record, _config));
                if (_config.ChatRetentionDays > 0) ChatStore.DeleteOlderThan(DateTime.Now.AddDays(-_config.ChatRetentionDays));
            }
            catch (Exception ex) { Log.Warn("Saving chat failed: " + ex.Message); }
        }

        /// <summary>"Delete saved chats now" (settings): all saved chats and the prompt history.</summary>
        private void DeleteHistory()
        {
            Task.Run(() =>
            {
                int count = 0;
                try
                {
                    count = ChatStore.DeleteAll();
                    PromptHistory.Delete();
                    Log.Info($"User deleted the saved chats ({count}) and the prompt history");
                }
                catch (Exception ex) { Log.Warn("Deleting the saved chats failed: " + ex.Message); }
                Post(new JObject { ["type"] = "history_deleted", ["text"] = L.T("{0} saved chat(s) and the prompt history were deleted.", count) }, false);
            });
        }

        /// <param name="save">False: the chat was deleted, it must not be written again.</param>
        private void NewChat(bool save = true)
        {
            if (save) SaveChat();
            _session.Reset();
            lock (_eventsLock) { _events = new JArray(); _assistantEvents.Clear(); }
            _chatId = NewChatId();
            _chatCreated = DateTime.Now;
            ResetTitle(null, null);
            _session.Journal = ChangeJournal.For(_chatId);
            UpdateContext(); // the choice for objects with local files starts empty again
            PostQueue(); // the queue of the stopped request is gone
            PostTitle();
        }

        /// <summary>The name state of the chat that is opened now (a naming call for the previous one is dropped).</summary>
        private void ResetTitle(string title, string source)
        {
            try { _titleCts?.Cancel(); } catch (ObjectDisposedException) { }
            _titleCts = null;
            _chatTitle = source != null ? title : null;
            _titleSource = source;
            _titleTried = false;
        }

        /// <summary>The name of the open chat: given by the model or the user, else the beginning of the first message ("" if none yet).</summary>
        private string CurrentTitle()
        {
            lock (_eventsLock)
            {
                if (_chatTitle != null) return _chatTitle;
                var first = _events.FirstOrDefault(e => (string)e["type"] == "user");
                return first == null ? "" : ChatStore.MakeTitle((string)first["text"]);
            }
        }

        /// <summary>Test hook: how often the model was asked to name a chat, and the last material it got.</summary>
        public int TitleCalls { get; private set; }
        public string LastTitleMaterial { get; private set; }

        /// <summary>The name in the page's title bar.</summary>
        private void PostTitle() => Post(new JObject { ["type"] = "chat_title", ["title"] = CurrentTitle(), ["source"] = _titleSource }, false);

        /// <summary>
        /// After a request: the model names the chat – once, from its first request (0.16.0). Not while a request runs (a local
        /// server mostly answers one request at a time, the agent would wait for it), not for a chat the user named, and not
        /// with the chat history off (the name would be shown only in the title bar, for this chat only).
        /// </summary>
        private void MaybeNameChat()
        {
            if (_titleSource != null || _titleTried || _session.IsBusy || !_config.SaveChatHistory || _shuttingDown) return;
            var material = TitleMaterial();
            if (material == null) return; // the first request has no answer yet (stopped, failed): after the next request
            _titleTried = true;
            TitleCalls++;
            LastTitleMaterial = material;
            var chatId = _chatId;
            var cts = _titleCts = new CancellationTokenSource(TimeSpan.FromSeconds(90));
            Task.Run(async () =>
            {
                string title = null;
                try { title = await _session.SuggestChatTitleAsync(material, cts.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { }
                catch (Exception ex) { Log.Warn("Naming the chat failed: " + ex.Message); }
                MainThread.Post(() =>
                {
                    if (_titleCts == cts) _titleCts = null;
                    if (chatId != _chatId || _titleSource != null || title == null) return;
                    _chatTitle = title;
                    _titleSource = "model";
                    Log.Info("Chat named by the model: " + title);
                    if (!_session.IsBusy) SaveChat(); // while a request runs, it is saved at its end
                    PostTitle();
                });
            });
        }

        /// <summary>What the model names the chat from: its first request, the tools used and the answer (null: no answer yet).</summary>
        private string TitleMaterial()
        {
            lock (_eventsLock)
            {
                int first = -1, next = _events.Count;
                for (int i = 0; i < _events.Count; i++)
                {
                    if ((string)_events[i]["type"] != "user") continue;
                    if (first < 0) first = i; else { next = i; break; }
                }
                if (first < 0) return null;
                var steps = _events.Skip(first + 1).Take(next - first - 1).OfType<JObject>().ToList();
                var answer = steps.Where(e => (string)e["type"] == "assistant_full").Select(e => ((string)e["text"] ?? "").Trim()).LastOrDefault(t => t.Length > 0);
                if (answer == null) return null;
                // "/review": what the command does (its prompt is long, the description says it)
                var request = (string)_events[first]["text"] ?? "";
                var cmd = Commands.Find(request, _config, out var args);
                if (cmd != null && !string.IsNullOrWhiteSpace(cmd.Description))
                    request = $"/{cmd.Name} ({cmd.Description})" + (string.IsNullOrWhiteSpace(args) ? "" : " " + args);
                var tools = steps.Where(e => (string)e["type"] == "tool_start")
                    .Select(e => ((string)e["name"] + " " + ((string)e["summary"] ?? "")).Trim()).Distinct().Take(15).ToList();
                var sb = new StringBuilder();
                sb.Append("The user's request:\n").Append(Shorten(request, 1500)).Append("\n\n");
                if (tools.Count > 0) sb.Append("Tools the agent used:\n").Append(string.Join("\n", tools.Select(t => "- " + Shorten(t, 150)))).Append("\n\n");
                sb.Append("The agent's answer:\n").Append(Shorten(answer, 1500));
                return sb.ToString();
            }
        }

        /// <summary>The user's own name for a chat – the open one (<paramref name="id"/> null) or one in the list; the model never renames it.</summary>
        private void RenameChat(string id, string title)
        {
            title = ChatStore.CleanTitle(title, fromModel: false);
            bool fromList = !string.IsNullOrEmpty(id);
            if (title != null)
            {
                if (!fromList || id == _chatId)
                {
                    try { _titleCts?.Cancel(); } catch (ObjectDisposedException) { }
                    _chatTitle = title;
                    _titleSource = "user";
                    if (!_session.IsBusy) SaveChat(); // while a request runs, it is saved at its end
                }
                else if (!ChatStore.Rename(id, title)) Post(new JObject { ["type"] = "error", ["text"] = L.T("Chat not found.") }, false);
                Log.Info("User renamed a chat");
            }
            PostTitle(); // also when the name was empty: the title bar shows the old one again
            if (fromList) PostChats();
        }

        private void PostChats()
        {
            var items = new JArray(ChatStore.List().Select(h => new JObject
            {
                ["id"] = h.Id, ["title"] = h.Title, ["updated"] = h.Updated.ToString("yyyy-MM-dd HH:mm"),
                ["connection"] = h.Connection, ["messages"] = h.Messages,
            }));
            Post(new JObject { ["type"] = "chats", ["items"] = items, ["current"] = _chatId, ["disabled"] = !_config.SaveChatHistory }, false);
        }

        private void OpenChat(string id)
        {
            if (_session.IsBusy) { Post(new JObject { ["type"] = "notice", ["text"] = L.T("Stop the agent before opening another chat.") }); return; }
            var record = ChatStore.Load(id);
            if (record == null) { Post(new JObject { ["type"] = "error", ["text"] = L.T("Chat not found.") }); return; }
            SaveChat();
            _session.ImportHistory(record.History, record.Checkpoints);
            lock (_eventsLock) { _events = (JArray)record.Events.DeepClone(); _assistantEvents.Clear(); }
            _chatId = record.Id;
            _chatCreated = record.Created;
            ResetTitle(record.Title, record.TitleSource);
            _session.Journal = ChangeJournal.For(_chatId);
            Post(new JObject { ["type"] = "replay", ["events"] = record.Events, ["title"] = record.Title }, false);
            PostTitle();
            UpdateContext();
        }

        // ------------------------------------------------------------------ settings

        private void SaveSettings(JObject ui)
        {
            var cfg = _config.Clone();
            cfg.UpdateFromUi(ui);
            if (!Uri.TryCreate(cfg.BaseUrl?.Trim(), UriKind.Absolute, out var uri) || (uri.Scheme != "http" && uri.Scheme != "https"))
            {
                Post(new JObject { ["type"] = "settings_error", ["text"] = L.T("Base URL must be an http(s) URL, e.g. http://server:8000/v1") }, false);
                return;
            }
            if (!string.IsNullOrWhiteSpace(cfg.WorkspaceDir) && !Directory.Exists(cfg.WorkspaceDir))
            {
                Post(new JObject { ["type"] = "settings_error", ["text"] = L.T("The project folder does not exist.") }, false);
                return;
            }
            if (!string.IsNullOrWhiteSpace(cfg.ExtraBodyJson))
            {
                try { JObject.Parse(cfg.ExtraBodyJson); }
                catch (Exception ex) { Post(new JObject { ["type"] = "settings_error", ["text"] = L.T("Extra request JSON is invalid: {0}", ex.Message) }, false); return; }
            }
            var mcpError = cfg.McpServers.Select(s => s.Validate()).FirstOrDefault(e => e != null)
                ?? cfg.McpServers.GroupBy(s => s.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1)
                      .Select(g => L.T("Two MCP servers are named {0}: the names must be different.", g.Key)).FirstOrDefault();
            if (mcpError != null)
            {
                Post(new JObject { ["type"] = "settings_error", ["text"] = mcpError, ["section"] = "mcp" }, false);
                return;
            }
            foreach (var s in cfg.McpServers) s.TimeoutSeconds = Math.Max(10, Math.Min(3600, s.TimeoutSeconds));
            cfg.MaxSteps = Math.Max(1, cfg.MaxSteps);
            cfg.MaxQueryRows = Math.Max(1, cfg.MaxQueryRows);
            cfg.RequestTimeoutSeconds = Math.Max(30, cfg.RequestTimeoutSeconds);
            cfg.MaxToolTimeoutSeconds = Math.Max(10, Math.Min(86400, cfg.MaxToolTimeoutSeconds));
            cfg.ToolTimeoutSeconds = Math.Max(10, Math.Min(cfg.MaxToolTimeoutSeconds, cfg.ToolTimeoutSeconds));
            cfg.ContextWindowTokens = Math.Max(4096, cfg.ContextWindowTokens);
            cfg.CompactAtPercent = Math.Max(0, Math.Min(95, cfg.CompactAtPercent));
            if (cfg.ChatHistoryContent != "full") cfg.ChatHistoryContent = "noResults";
            cfg.ChatRetentionDays = Math.Max(0, Math.Min(3650, cfg.ChatRetentionDays));
            cfg.BackupRetentionDays = Math.Max(0, Math.Min(3650, cfg.BackupRetentionDays));
            cfg.LogRetentionDays = Math.Max(0, Math.Min(3650, cfg.LogRetentionDays));
            cfg.MemoryRetentionDays = Math.Max(0, Math.Min(3650, cfg.MemoryRetentionDays));
            cfg.MemoryMaxChars = MemoryStore.MaxTotal(cfg);
            bool historySwitchedOff = _config.SaveChatHistory && !cfg.SaveChatHistory;
            cfg.Save();
            _config = cfg;
            SkillsLoader.Invalidate();
            RefreshSkillCommands();
            // apply the local data settings right away (history off: saved chats and prompts are deleted)
            Task.Run(() => LocalData.Cleanup(cfg));
            if (historySwitchedOff)
                Post(new JObject { ["type"] = "notice", ["text"] = L.T("Chat history is off: saved chats and the prompt history are deleted and nothing is saved any more.") }, false);
            if (cfg.AutoApproveSql && (cfg.McpServers.Any(s => s.Enabled) || !string.IsNullOrWhiteSpace(cfg.McpConfigPath) || File.Exists(McpTeamConfig.PluginFile)))
                Post(new JObject { ["type"] = "notice", ["text"] = L.T("Note: \"Auto approve SQL\" is on and MCP servers are connected. Text from external systems (e.g. a ticket) could make the agent run SQL without asking you. Consider turning auto approve off.") }, false);
            _session.UpdateConfig(cfg);
            ApplyIdeSettings();
            Plugin.ApplyLanguage(_ide, cfg);
            if (_web.CoreWebView2 != null)
            {
                _web.CoreWebView2.Settings.AreDevToolsEnabled = cfg.DevTools;
                _web.CoreWebView2.Settings.AreBrowserAcceleratorKeysEnabled = cfg.DevTools;
                ApplyZoom();
            }
            Post(new JObject { ["type"] = "settings_saved", ["context"] = ContextText(), ["commands"] = CommandsJson(), ["model"] = cfg.Model, ["lang"] = L.Lang }, false);
            ApplyTheme(true);
            UpdateContext();
        }

        private void TestConnection(JObject ui)
        {
            var cfg = _config.Clone();
            cfg.UpdateFromUi(ui);
            Task.Run(async () =>
            {
                try
                {
                    List<string> models;
                    using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20)))
                        models = await _testClient.ListModelsAsync(cfg, cts.Token);
                    // the page fills in the first model if none is set: detect the context window of that one
                    var model = string.IsNullOrWhiteSpace(cfg.Model) ? models.FirstOrDefault() : cfg.Model;
                    var context = await DetectContextAsync(cfg, model);
                    Post(new JObject { ["type"] = "test_result", ["ok"] = true, ["models"] = new JArray(models), ["context"] = context }, false);
                }
                catch (Exception ex)
                {
                    var message = ex is TaskCanceledException ? L.T("Timed out after 20 s.") : ex.GetBaseException().Message;
                    Post(new JObject { ["type"] = "test_result", ["ok"] = false, ["error"] = message }, false);
                }
            });
        }

        /// <summary>Test of one MCP server in the settings (a temporary connection; the session's connections are not touched).</summary>
        private void TestMcpServer(string uid, JObject serverUi, JObject configUi)
        {
            var cfg = _config.Clone();
            if (configUi != null) cfg.UpdateFromUi(configUi); // proxy and trusted certificates as currently shown
            var server = McpServerConfig.FromUiJson(serverUi ?? new JObject());
            if (string.IsNullOrWhiteSpace(server.Name)) server.Name = "test";
            var invalid = server.Validate();
            if (invalid != null)
            {
                Post(new JObject { ["type"] = "mcp_test_result", ["uid"] = uid, ["ok"] = false, ["error"] = invalid }, false);
                return;
            }
            Task.Run(async () =>
            {
                try
                {
                    // as the session would connect: a team server with its URL and headers from the team file, ${env:…} replaced
                    var only = cfg.Clone();
                    only.McpServers = new List<McpServerConfig> { server };
                    var team = server.Team ? McpTeamConfig.Load(only) : new McpTeamConfig.LoadResult();
                    server = McpTeamConfig.Effective(only, team).FirstOrDefault(s => s.Name.Equals(server.Name, StringComparison.OrdinalIgnoreCase))
                             ?? throw new McpException(L.T("{0} is not in the team MCP configuration any more.", server.Name));
                    JObject info;
                    using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(45)))
                        info = await McpManager.TestAsync(server, cfg.UseSystemProxy, cfg.TrustedCertificates, cts.Token);
                    info["type"] = "mcp_test_result";
                    info["uid"] = uid;
                    info["ok"] = true;
                    Post(info, false);
                }
                catch (Exception ex)
                {
                    var message = ex is OperationCanceledException ? L.T("Timed out after 45 s.") : ex.GetBaseException().Message;
                    Post(new JObject { ["type"] = "mcp_test_result", ["uid"] = uid, ["ok"] = false, ["error"] = message }, false);
                }
            });
        }

        /// <summary>The context window the server reports for <paramref name="model"/>, for the settings page (null if unknown).</summary>
        private async Task<JObject> DetectContextAsync(AgentConfig cfg, string model)
        {
            try
            {
                using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
                {
                    var info = await ContextWindowDetector.DetectAsync(_testClient, cfg, model, cts.Token);
                    if (!info.Known) return null;
                    var json = info.ToJson();
                    json["model"] = model;
                    json["setting"] = info.SettingFor(cfg.ContextWindowTokens);
                    return json;
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Context window detection failed: " + ex.Message);
                return null;
            }
        }

        /// <summary>The model was changed in the settings page: detect its context window.</summary>
        private void DetectContext(JObject ui)
        {
            var cfg = _config.Clone();
            cfg.UpdateFromUi(ui);
            Task.Run(async () =>
            {
                var context = await DetectContextAsync(cfg, cfg.Model);
                Post(new JObject { ["type"] = "context_info", ["model"] = cfg.Model, ["context"] = context }, false);
            });
        }

        private void ApplyIdeSettings()
        {
            if (_ide is PlsqlIde serial) serial.DisableParallel = _config.DisableParallel; // applied before the agent's next statement
            if (_ide is PlsqlIde p && p.UseSeparateSession != _config.SeparateSession)
            {
                p.UseSeparateSession = _config.SeparateSession;
                p.ResetSession();
                _session?.OnConnectionChanged(); // another session: forget its schema and database facts (null in the constructor)
            }
        }

        // ------------------------------------------------------------------ public actions (main thread)

        public void Prefill(string text)
        {
            ShowNear();
            Post(new JObject { ["type"] = "prefill", ["text"] = text }, false);
        }

        public void ShowSettings()
        {
            ShowNear();
            PostSettings();
        }

        private void PostSettings()
        {
            Post(new JObject { ["type"] = "settings", ["config"] = _config.ToUiJson(), ["defaults"] = SettingsDefaults(), ["defaultPrompt"] = SystemPrompt.DefaultBasePrompt }, false);
            PostMcpTeam(_config.McpConfigPath); // then the state of the servers
            PostRulesInfo(_config.CompanyRulesPath);
            PostSkills(null);
            PostTeamSettings();
            PostMemories(null);
        }

        /// <summary>
        /// The values a setting has when the user has not changed it: the built-in defaults with the team settings
        /// (settings.json) applied. The settings page marks what differs and offers to reset it.
        /// </summary>
        private static JObject SettingsDefaults()
        {
            try { return AgentConfig.Defaults().ToUiJson(); }
            catch (Exception ex) { Log.Warn("Settings defaults: " + ex.Message); return new JObject(); }
        }

        /// <summary>The saved memory entries for the settings page (any thread).</summary>
        private void PostMemories(string info)
        {
            var cfg = _config;
            Task.Run(() =>
            {
                var entries = new List<MemoryEntry>();
                try { entries = MemoryStore.All(cfg); }
                catch (Exception ex) { info = ex.Message; }
                Post(new JObject
                {
                    ["type"] = "memories",
                    ["items"] = new JArray(entries.OrderByDescending(e => e.Updated).Select(e => new JObject
                    {
                        ["id"] = e.Id, ["kind"] = MemoryStore.KindOf(e), ["title"] = e.Title ?? "", ["text"] = e.Text, ["updated"] = e.Updated.ToString("yyyy-MM-dd"),
                    })),
                    ["chars"] = MemoryStore.TotalChars(entries),
                    ["max"] = MemoryStore.MaxTotal(cfg),
                    ["file"] = MemoryStore.FilePath,
                    ["info"] = info,
                }, false);
            });
        }

        /// <summary>
        /// The skills for the settings page, with the folders as currently shown there (read in the background);
        /// <paramref name="seq"/> is echoed so the page can drop answers to older requests.
        /// </summary>
        private void PostSkills(JObject ui, int seq = 0)
        {
            var cfg = _config.Clone();
            if (ui != null) cfg.UpdateFromUi(ui);
            Task.Run(() =>
            {
                var items = new JArray();
                var remote = new List<RemoteSkills.Mirror>();
                try
                {
                    // skills of a web server are downloaded again, so that the page shows the current state
                    foreach (var s in SkillsLoader.Load(cfg, refreshRemote: true, remote: remote))
                        items.Add(new JObject
                        {
                            ["name"] = s.Name, ["description"] = s.Description, ["file"] = s.File, ["dir"] = s.Dir,
                            ["source"] = s.Source, ["origin"] = s.Origin, ["error"] = s.Error, ["replacedBy"] = s.ReplacedBy, ["enabled"] = s.Enabled,
                        });
                }
                catch (Exception ex) { Log.Warn("Skills for the settings: " + ex.Message); }
                Post(new JObject
                {
                    ["type"] = "skills_list", ["seq"] = seq, ["items"] = items, ["personalDir"] = SkillsLoader.PersonalSkillsDir, ["pluginDir"] = SkillsLoader.PluginSkillsDir,
                    ["remote"] = new JArray(remote.Select(m => m.Describe())),
                }, false);
            });
        }

        /// <summary>Reads the skills in the background and sends the slash commands again (skills are commands, too).</summary>
        private void RefreshSkillCommands()
        {
            var cfg = _config;
            Task.Run(() =>
            {
                try { SkillsLoader.Available(cfg); }
                catch (Exception ex) { Log.Warn("Reading the skills failed: " + ex.Message); }
                if (_ready) Post(new JObject { ["type"] = "commands", ["items"] = CommandsJson() }, false);
            });
        }

        /// <summary>Which team settings file applies (settings page, section Team Settings).</summary>
        private void PostTeamSettings()
        {
            Task.Run(() =>
            {
                var team = AgentConfig.LoadTeam();
                Post(new JObject
                {
                    ["type"] = "team_settings", ["path"] = team.Path, ["exists"] = team.Exists, ["count"] = team.Count, ["error"] = team.Error,
                    ["keys"] = new JArray(team.Values?.Properties().Select(p => p.Name) ?? Enumerable.Empty<string>()),
                }, false);
            });
        }

        /// <summary>Test hook: the next file dialog of Export / Import returns this path without being shown.</summary>
        public static string FileDialogPathForTest;

        private static string TakeTestPath()
        {
            var path = FileDialogPathForTest;
            FileDialogPathForTest = null;
            return path;
        }

        /// <summary>Saves the settings as shown in the page as a file for colleagues (without personal values and secrets).</summary>
        private void ExportSettings(JObject ui)
        {
            var cfg = _config.Clone();
            if (ui != null) cfg.UpdateFromUi(ui);
            MainThread.Post(() =>
            {
                var path = TakeTestPath();
                if (path == null)
                {
                    using (var dlg = new SaveFileDialog
                    {
                        Title = L.T("Export settings"),
                        Filter = "JSON (*.json)|*.json|All files (*.*)|*.*",
                        FileName = AgentConfig.TeamFileName,
                        OverwritePrompt = true,
                    })
                    {
                        if (dlg.ShowDialog(this) != DialogResult.OK) return;
                        path = dlg.FileName;
                    }
                }
                try
                {
                    var json = cfg.ToShareableJson();
                    File.WriteAllText(path, json.ToString(Formatting.Indented), new System.Text.UTF8Encoding(false));
                    Log.Info($"Settings exported ({json.Count} values): {path}");
                    Post(new JObject { ["type"] = "settings_exported", ["ok"] = true, ["path"] = path, ["count"] = json.Count }, false);
                }
                catch (Exception ex)
                {
                    Post(new JObject { ["type"] = "settings_exported", ["ok"] = false, ["error"] = L.T("Could not save {0}: {1}", path, ex.Message) }, false);
                }
            });
        }

        /// <summary>Fills the settings page with the values of a settings file (saved only when the user clicks Save).</summary>
        private void ImportSettings(JObject ui)
        {
            var cfg = _config.Clone();
            if (ui != null) cfg.UpdateFromUi(ui);
            MainThread.Post(() =>
            {
                var path = TakeTestPath();
                if (path == null)
                {
                    using (var dlg = new OpenFileDialog { Title = L.T("Import settings"), Filter = "JSON (*.json)|*.json|All files (*.*)|*.*" })
                    {
                        if (dlg.ShowDialog(this) != DialogResult.OK) return;
                        path = dlg.FileName;
                    }
                }
                try
                {
                    var values = AgentConfig.ParseSettings(File.ReadAllText(path, System.Text.Encoding.UTF8));
                    var imported = cfg.WithImported(values, out int count);
                    Log.Info($"Settings imported ({count} values) from {path}");
                    Post(new JObject { ["type"] = "settings_imported", ["ok"] = true, ["path"] = path, ["count"] = count, ["config"] = imported.ToUiJson() }, false);
                }
                catch (Exception ex)
                {
                    Post(new JObject { ["type"] = "settings_imported", ["ok"] = false, ["error"] = L.T("Could not read {0}: {1}", path, ex.Message) }, false);
                }
            });
        }

        /// <summary>Which rule files are loaded (computed in the background: a network share may be slow).</summary>
        private void PostRulesInfo(string configuredPath)
        {
            var cfg = _config.Clone();
            cfg.CompanyRulesPath = configuredPath ?? "";
            Task.Run(() =>
            {
                string text;
                try { text = RulesLoader.Describe(cfg); } catch (Exception ex) { text = ex.Message; }
                Post(new JObject { ["type"] = "rules_info", ["text"] = text, ["pluginDir"] = RulesLoader.PluginRulesDir }, false);
            });
        }

        /// <summary>Test hook: stops the agent like the Stop button.</summary>
        public void StopForTest() => _session.Cancel();

        /// <summary>Test hook: changes the configuration for this session only (not saved).</summary>
        public void ApplyConfigForTest(Action<AgentConfig> change)
        {
            change(_config);
            _config.SessionOnly = true; // e.g. a test model: automatic changes must not be saved either
            _session.UpdateConfig(_config);
        }

        public void OnConnectionChanged()
        {
            _session.OnConnectionChanged();
            UpdateContext();
        }

        public void UpdateContext()
        {
            if (!_ready || !Visible) return;
            var target = _session.ChangeTarget;
            Post(new JObject
            {
                ["type"] = "context", ["text"] = ContextText(), ["window"] = WindowJson(),
                ["target"] = target == null ? null : LocalChanges.CustomText(target) is string custom ? L.T("as you said: \"{0}\"", custom.Length > 40 ? custom.Substring(0, 40) + "…" : custom) : L.T(target == LocalChanges.Database ? "Database" : target == LocalChanges.Local ? "Local files only" : "Both"),
            }, false);
            Post(GuardJson(), false);
        }

        /// <summary>The active editor window for the chip above the input (null: none), and whether the user excluded it.</summary>
        private JObject WindowJson()
        {
            try
            {
                var c = _ide.GetContext();
                if (c.WindowKey == null) return null;
                return new JObject
                {
                    ["key"] = c.WindowKey,
                    ["label"] = c.WindowNameUi,
                    ["title"] = c.WindowLabelUi,
                    ["excluded"] = _session.IsWindowExcluded(c),
                };
            }
            catch (Exception ex)
            {
                Log.Warn("Active window for the chat: " + ex.Message);
                return null;
            }
        }

        private JObject GuardJson()
        {
            var g = _session.CurrentGuard();
            return new JObject
            {
                ["type"] = "guard",
                ["mode"] = g.Mode.ToString(),
                ["connection"] = g.Connection,
                ["pattern"] = g.Pattern,
                ["shared"] = g.SharedSession,
                ["text"] = g.Describe(),
            };
        }

        private string ContextText()
        {
            try
            {
                return _ide.GetContext().ConnectionLabel;
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        }

        private IdeContext SafeContext()
        {
            try { return _ide.GetContext(); } catch { return null; }
        }

        private void SafeIde(Action action)
        {
            try { action(); }
            catch (Exception ex) { Post(new JObject { ["type"] = "error", ["text"] = ex.Message }); }
        }

        // ------------------------------------------------------------------ IAgentUi

        public void AssistantStart(string messageId) => Post(new JObject { ["type"] = "assistant_start", ["id"] = messageId });
        public void AssistantDelta(string messageId, string text) => Post(new JObject { ["type"] = "delta", ["id"] = messageId, ["text"] = text });
        public void ReasoningDelta(string messageId, string text) => Post(new JObject { ["type"] = "reasoning", ["id"] = messageId, ["text"] = text });
        public void ToolCallWriting(string messageId, string toolName, string target, int chars) =>
            Post(new JObject { ["type"] = "tool_writing", ["id"] = messageId, ["name"] = toolName, ["target"] = target, ["chars"] = chars }, false);
        public void AssistantEnd(string messageId) => Post(new JObject { ["type"] = "assistant_end", ["id"] = messageId });

        public void ToolStart(string callId, string toolName, string summary, string argumentsJson) =>
            Post(new JObject { ["type"] = "tool_start", ["callId"] = callId, ["name"] = toolName, ["summary"] = summary, ["args"] = Shorten(argumentsJson, 20000) });

        public void ToolEnd(string callId, bool ok, string result, JObject meta)
        {
            Post(new JObject { ["type"] = "tool_end", ["callId"] = callId, ["ok"] = ok, ["result"] = Shorten(result, 20000), ["meta"] = meta });
            // the statement list of an open transaction is complete only after the tool recorded its change
            if (_ide.PendingTransaction != null) Post(TransactionJson(), false);
        }

        public void Attachments(JArray items) => Post(new JObject { ["type"] = "attachments", ["items"] = items });

        public void ContextUsage(int tokens, int window, bool estimated)
        {
            _lastUsage = new JObject { ["type"] = "usage", ["tokens"] = tokens, ["window"] = window, ["estimated"] = estimated };
            Post(_lastUsage, false);
        }

        public void Tasks(JArray tasks) => Post(new JObject { ["type"] = "tasks", ["items"] = tasks });

        public void SubtaskStep(string parentCallId, string text) =>
            Post(new JObject { ["type"] = "subtask_step", ["callId"] = parentCallId, ["text"] = text });

        public void Compacted(string summary, int tokensBefore, int tokensAfter) =>
            Post(new JObject { ["type"] = "compacted", ["summary"] = summary, ["before"] = tokensBefore, ["after"] = tokensAfter });

        public void Error(string message) => Post(new JObject { ["type"] = "error", ["text"] = message });
        public void Notice(string message) => Post(new JObject { ["type"] = "notice", ["text"] = message });

        public void Status(string text, string detail) => Post(new JObject { ["type"] = "status", ["text"] = text, ["detail"] = detail ?? "" }, false);

        /// <summary>When the running request started (for the signal at its end).</summary>
        private DateTime _busySince;

        /// <summary>A request that ran at least this long flashes the window at its end if the user works elsewhere meanwhile.</summary>
        internal const int FlashAfterSeconds = 15;

        public void Busy(bool busy)
        {
            var busyMessage = new JObject { ["type"] = "busy", ["value"] = busy };
            if (!busy)
            {
                // the page offers "Continue" after an error, a Stop or a request that ended with open tasks
                busyMessage["outcome"] = _session?.LastOutcome.ToString().ToLowerInvariant();
                busyMessage["openTasks"] = _session?.OpenTasksOfLastRequest ?? 0;
            }
            Post(busyMessage, false);
            _ide.SetStatus(busy ? L.T("PL/Pilot is working…") : L.T("PL/Pilot finished."));
            if (busy)
            {
                _busySince = DateTime.UtcNow;
                // a naming call still running would hold up the request on a server that answers one at a time: after it
                var naming = _titleCts;
                if (naming != null) { try { naming.Cancel(); } catch (ObjectDisposedException) { } _titleTried = false; }
                return;
            }
            SaveChat();
            MainThread.Post(UpdateContext);
            MainThread.Post(ProcessQueue); // messages sent meanwhile become the next request
            MainThread.Post(MaybeNameChat); // after the queue: not while its next request runs
            // the user went on working in the IDE: a longer request's end shows in the taskbar like an approval
            if ((DateTime.UtcNow - _busySince).TotalSeconds >= FlashAfterSeconds)
                MainThread.Post(() => { if (Visible && !ContainsFocus) { FlashWindow(Handle, true); FinishedFlashes++; } });
        }

        /// <summary>Test hook: how often the end of a request flashed the window.</summary>
        public int FinishedFlashes { get; private set; }

        public void QueuedDelivered(IReadOnlyList<QueuedMessage> items)
        {
            Post(new JObject { ["type"] = "user_queued", ["text"] = string.Join("\n\n", items.Select(q => q.Text.Trim())) });
            PostQueue();
        }

        public void FilesChanged(JArray files) => Post(new JObject { ["type"] = "files_changed", ["items"] = files });

        public Task<ApprovalResult> RequestApproval(string callId, ApprovalRequest request, CancellationToken ct)
        {
            var id = "a" + Guid.NewGuid().ToString("N").Substring(0, 10);
            var tcs = new TaskCompletionSource<ApprovalResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            _approvals[id] = new PendingApproval { Tcs = tcs, Request = request };
            var registration = ct.Register(() =>
            {
                if (_approvals.TryRemove(id, out var p))
                {
                    p.Tcs.TrySetCanceled();
                    Post(new JObject { ["type"] = "approval_cancel", ["id"] = id });
                }
            });
            tcs.Task.ContinueWith(_ => registration.Dispose(), TaskScheduler.Default);

            Post(new JObject
            {
                ["type"] = "approval",
                ["id"] = id,
                ["callId"] = callId,
                ["category"] = request.Category,
                ["title"] = request.Title,
                ["reason"] = request.Reason,
                ["detail"] = request.Detail,
                ["diff"] = request.Diff,
                ["warning"] = request.Warning,
                ["language"] = request.DetailLanguage,
                ["canDiffInIde"] = _ide.IsReal && _ide.CanShowDifferences && request.DiffLeftText != null,
                ["alwaysAsk"] = request.AlwaysAsk,
                // what "Always Allow" would allow for the rest of the chat (its tooltip)
                ["alwaysScope"] = SqlUtil.ScopeDescription(request.Category),
            });
            MainThread.Post(() =>
            {
                if (!Visible) ShowNear();
                else if (!ContainsFocus) FlashWindow(Handle, true);
            });
            return tcs.Task;
        }

        public void ApprovedAutomatically(string callId, ApprovalRequest request, bool bySetting) =>
            Post(new JObject
            {
                ["type"] = "approval_auto",
                ["callId"] = callId,
                ["title"] = request.Title,
                ["reason"] = request.Reason,
                ["detail"] = request.Detail,
                ["diff"] = request.Diff,
                ["language"] = request.DetailLanguage,
                ["text"] = bySetting
                    ? L.T("Allowed automatically (setting “{0}”)", L.T(AutoApproveSetting(request.Category)))
                    : L.T("Allowed automatically (“Always Allow” in this chat)"),
            });

        /// <summary>The setting that approves this kind of change without asking, as the settings page names it.</summary>
        private static string AutoApproveSetting(string category) =>
            category == "editor" ? "Auto Approve Editor Edits" : category == "file" ? "Auto Approve File Writes" : "Auto Approve SQL";

        /// <summary>Test hook for the harness: runs JavaScript in the chat page.</summary>
        public Task<string> ExecuteScriptAsync(string script) =>
            _web.CoreWebView2 == null ? Task.FromResult<string>(null) : _web.CoreWebView2.ExecuteScriptAsync(script);

        /// <summary>Test hook for the harness: a DevTools protocol call, e.g. real mouse wheel input (Input.dispatchMouseEvent).</summary>
        public Task<string> DevToolsAsync(string method, string json) =>
            _web.CoreWebView2 == null ? Task.FromResult<string>(null) : _web.CoreWebView2.CallDevToolsProtocolMethodAsync(method, json);

        public bool IsChatReady => _ready;

        /// <summary>Test hook for the harness: PNG of the chat page as WebView2 renders it (works for an off-screen window).</summary>
        public async Task CapturePageAsync(string path)
        {
            if (_web.CoreWebView2 == null) return;
            using (var f = File.Create(path))
                await _web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, f);
        }

        private static string Shorten(string s, int max) => s == null || s.Length <= max ? s : s.Substring(0, max) + "\n…";

        private sealed class PendingApproval
        {
            public TaskCompletionSource<ApprovalResult> Tcs;
            public ApprovalRequest Request;
        }

        private readonly ConcurrentDictionary<string, TaskCompletionSource<string>> _questions = new ConcurrentDictionary<string, TaskCompletionSource<string>>();

        /// <summary>Answers the open question of the agent with <paramref name="text"/>; false if there is none.</summary>
        private bool AnswerPendingQuestion(string text)
        {
            foreach (var id in _questions.Keys.ToList())
            {
                if (!_questions.TryRemove(id, out var question)) continue;
                var answer = (text ?? "").Trim();
                Record(new JObject { ["type"] = "question_done", ["id"] = id, ["text"] = answer });
                Post(new JObject { ["type"] = "question_done", ["id"] = id, ["text"] = answer }, false);
                Log.Info("Question of the agent answered from the input box");
                question.TrySetResult(answer);
                return true;
            }
            return false;
        }

        public Task<string> AskUser(string callId, string question, string[] options, CancellationToken ct)
        {
            var id = "q" + Guid.NewGuid().ToString("N").Substring(0, 10);
            var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            _questions[id] = tcs;
            var registration = ct.Register(() =>
            {
                if (_questions.TryRemove(id, out var q))
                {
                    q.TrySetCanceled();
                    Post(new JObject { ["type"] = "question_cancel", ["id"] = id });
                }
            });
            tcs.Task.ContinueWith(_ => registration.Dispose(), TaskScheduler.Default);
            Post(new JObject { ["type"] = "question", ["id"] = id, ["callId"] = callId, ["question"] = question, ["options"] = new JArray(options ?? new string[0]) });
            MainThread.Post(() =>
            {
                if (!Visible) ShowNear();
                else if (!ContainsFocus) FlashWindow(Handle, true);
            });
            return tcs.Task;
        }

        private sealed class Win32Owner : IWin32Window
        {
            public Win32Owner(IntPtr handle) { Handle = handle; }
            public IntPtr Handle { get; }
        }

        /// <summary>WebView2 control whose window procedure runs with masked FPU exceptions.</summary>
        private sealed class GuardedWebView : WebView2
        {
            protected override void WndProc(ref Message m)
            {
                using (Fpu.Mask()) base.WndProc(ref m);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

        [DllImport("user32.dll")]
        private static extern bool FlashWindow(IntPtr hWnd, bool invert);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
    }
}
