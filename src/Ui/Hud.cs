using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using SeaPowerTogether.Net;
using SeaPowerTogether.Session;
using SeaPower;
using SeaPowerTogether.Ai;

namespace SeaPowerTogether.Ui
{
    /// <summary>
    /// Floating panel (F9). Draggable by its title strip, foldable to the title
    /// bar, and packed with the navy mission set the commander understands.
    ///
    /// Clicking is done through <see cref="TickInput"/> rather than GUI.Button's
    /// own hit test: this game's Noesis UI layer can consume the IMGUI mouse
    /// events, so the rectangles are recorded during the repaint and hit-tested
    /// against the raw pointer state instead.
    /// </summary>
    public sealed class Hud
    {
        public bool Visible = false;
        public bool Collapsed;

        private readonly Plugin _plugin;
        private readonly CoopSession _session;
        private readonly Time.TimeAuthority _time;

        private string _ip;
        private string _log = "";

        // The panel is IMGUI, so everything in DrawContents runs every frame. The
        // adjutant evaluation, situation picture and objective list each walk every
        // unit and contact - recomputing them at 60 fps was a measurable part of the
        // stutter in big missions. They only need to be fresh to the second.
        private Ai.Situation.Picture _cachedPicture;
        private System.Collections.Generic.List<Ai.Adjutant.Advice> _cachedAdvice;
        private System.Collections.Generic.List<Ai.MissionObjectives.Objective> _cachedObjectives;
        private int _cachedFleet;
        private int _cachedJobs;
        private float _statusCacheAt = -10f;

        private void RefreshStatusCache()
        {
            float now = UnityEngine.Time.unscaledTime;
            if (now - _statusCacheAt < 1f) return;
            _statusCacheAt = now;

            try { _cachedPicture = Ai.Situation.Evaluate(); } catch { }
            try { _cachedAdvice = Ai.Adjutant.Evaluate(); } catch { }
            try { _cachedObjectives = Ai.MissionObjectives.Read(); } catch { }
            _cachedFleet = FleetCount();
            _cachedJobs = CountJobs();
        }
        private readonly Queue<string> _lines = new Queue<string>();

        private GUIStyle _title, _label, _small, _window, _button;
        private bool _stylesReady;

        private Rect _rect = new Rect(16, 16, 440, 780);
        private bool _placed;
        private readonly List<Hit> _hits = new List<Hit>();
        private bool _dragging;
        private Vector2 _dragOffset;

        private struct Hit
        {
            public Rect Rect;
            public Action Action;
        }

        public Hud(Plugin plugin, CoopSession session, Time.TimeAuthority time)
        {
            _plugin = plugin;
            _session = session;
            _time = time;
            _ip = NormalizeHost(plugin.CfgHostIP.Value);
            _session.LogLine += OnLog;
        }

        public void SetPosition(float x, float y) { _rect.x = x; _rect.y = y; }

        /// <summary>Push one line into the panel's live event feed.</summary>
        public void Log(string line)
        {
            if (!string.IsNullOrEmpty(line)) OnLog(line);
        }

        private void OnLog(string line)
        {
            _lines.Enqueue(line);
            while (_lines.Count > 12) _lines.Dequeue();
            _log = string.Join("\n", _lines);
        }

        private void EnsureStyles()
        {
            if (_stylesReady) return;
            _stylesReady = true;
            _title = new GUIStyle(GUI.skin.label) { fontSize = 16, fontStyle = FontStyle.Bold };
            _label = new GUIStyle(GUI.skin.label) { fontSize = 14 };
            _small = new GUIStyle(GUI.skin.label) { fontSize = 13, wordWrap = true };
            _button = new GUIStyle(GUI.skin.button) { fontSize = 13, fixedHeight = 26, padding = new RectOffset(6, 6, 4, 4) };

            // Chinese glyphs are wider than the monospace face they fall back from,
            // so a fixed Rect could clip the last characters. Overflow shows the text
            // whole instead of chopping it.
            _title.clipping = TextClipping.Overflow;
            _label.clipping = TextClipping.Overflow;
            _small.clipping = TextClipping.Overflow;
            _button.clipping = TextClipping.Overflow;
            var mono = Theme.Mono;
            if (mono != null)
            {
                _title.font = mono;
                _label.font = mono;
                _small.font = mono;
                _button.font = mono;
            }

            var bg = new Texture2D(1, 1);
            bg.SetPixel(0, 0, new Color(0.03f, 0.04f, 0.07f, 0.86f));
            bg.Apply();
            _window = new GUIStyle(GUI.skin.window);
            _window.normal.background = bg;
            _window.onNormal.background = bg;
            _window.border = new RectOffset(0, 0, 0, 0);
            _window.padding = new RectOffset(0, 0, 0, 0);
        }

        // ── input (called from Plugin.Update) ───────────────────────────────

        public void TickInput()
        {
            // Held state stays real (MouseRouter only swallows the down/up edges), so
            // the panel derives its own edges and keeps working while the game's UI is
            // starved of the clicks that land on this panel.
            bool held = Input.GetMouseButton(0);
            bool rightHeld = Input.GetMouseButton(1);
            bool wasHeld = _mouseHeld;
            bool wasRight = _rightHeld;
            _mouseHeld = held;
            _rightHeld = rightHeld;

            _leftPressed = Visible && held && !wasHeld
                && UnityEngine.Time.unscaledTime - _lastPress > 0.2f;
            _rightPressed = Visible && rightHeld && !wasRight;
            bool released = !held && wasHeld;

            if (!Visible) return;

            Vector2 p = PointerGui();
            if (_leftPressed) _lastPress = UnityEngine.Time.unscaledTime;

            TickTextEditing();

            if (_leftPressed)
            {

                if (_plugin.CfgVerbose.Value)
                    Plugin.Log.LogInfo("[UI] press gui=" + p.ToString("F0")
                        + " mouse=" + ((Vector2)Input.mousePosition).ToString("F0")
                        + " screen=" + Screen.width + "x" + Screen.height
                        + " ip=" + _ipRect.ToString("F0")
                        + " intent=" + _intentRect.ToString("F0")
                        + " hits=" + _hits.Count);

                if (_intentRect.width > 0 && _intentRect.Contains(p)) { BeginEdit(EditField.Intent); return; }
                if (_ipRect.width > 0 && _ipRect.Contains(p)) { BeginEdit(EditField.HostIP); return; }
                if (_editField != EditField.None) EndEdit(true);

                var bar = new Rect(_rect.x, _rect.y, _rect.width, 22f);
                if (bar.Contains(p))
                {
                    _dragging = true;
                    _dragOffset = p - _rect.position;
                    return;
                }

                for (int i = _hits.Count - 1; i >= 0; i--)
                {
                    var h = _hits[i];
                    if (!h.Rect.Contains(p)) continue;
                    try { h.Action?.Invoke(); } catch (Exception e) { Plugin.Log.LogError("[UI] " + e.Message); }
                    return;
                }
            }

            if (_dragging && held)
            {
                _rect.position = p - _dragOffset;
                ClampToScreen();
            }
            // a release outside the window (or a lost focus) never arrives as an
            // event, so also end a drag as soon as the button is no longer held
            if (released || !held) _dragging = false;
        }

        private void ClampToScreen()
        {
            _rect.x = Mathf.Clamp(_rect.x, 0, Mathf.Max(0, Screen.width - _rect.width));
            _rect.y = Mathf.Clamp(_rect.y, 0, Mathf.Max(0, Screen.height - 30f));
        }

        private float _lastPress = -1f;

        private static Vector2 PointerGui()
        {
            var o = (Vector2)Input.mousePosition;
            return new Vector2(o.x, Screen.height - o.y);
        }

        // ── drawing ─────────────────────────────────────────────────────────

        /// <summary>
        /// True while the game is still building a mission. The script runtime
        /// (the game's own TypeScript layer) starts during that window with a
        /// heartbeat deadline, so the overlay stays out of the way until the scene
        /// is ready instead of spending main-thread time on IMGUI every frame.
        /// </summary>
        private static bool SceneStillLoading()
        {
            try
            {
                if (!SeaPower.Singleton<SeaPower.SceneCreator>.InstanceExists(false)) return false;
                return !SeaPower.Singleton<SeaPower.SceneCreator>.Instance.IsLoadingDone;
            }
            catch { return false; }
        }

        public void Draw()
        {
            if (!Visible) return;
            if (SceneStillLoading()) return;
            EnsureStyles();

            _rect.height = Collapsed ? 28f : (_expanded ? 940f : 200f);
            _rect.width = _expanded ? 940f : 360f;
            ClampToScreen();
            if (Event.current.type == EventType.Repaint) _hits.Clear();
            GUI.Window(0x5EA, _rect, DrawContents, "", _window);
        }

        /// <summary>Green when live, amber when paused/offline, red on a session error.</summary>
        private Color StatusColour(Theme.Palette p)
        {
            if (!string.IsNullOrEmpty(_session.LastError)) return p.Warn;
            if (_session.IsLive) return p.Lamp;
            return _time.EffectivePaused ? new Color(0.85f, 0.65f, 0.15f) : p.Accent;
        }

        private void DrawContents(int id)
        {
            // Park the panel on the right edge the first time it is drawn: the game's
            // own menu lists everything down the left side, so a panel at x=16 hides
            // 场景 / 战役 / 退出 completely.
            if (!_placed)
            {
                _placed = true;
                float wantW = Mathf.Clamp(Screen.width * 0.74f, 900f, 1340f);
                _rect.x = Mathf.Max(20f, Screen.width - wantW - 30f);
                _rect.y = 40f;
            }

            var palette = Theme.For(_plugin.ResolveDoctrine());
            var prev = GUI.color;

            // ── header strip: side colour, title, live clock/status ─────────────
            GUI.color = palette.Accent;
            GUI.DrawTexture(new Rect(0, 0, _rect.width, 3), Texture2D.whiteTexture);
            GUI.color = prev;

            // terminal frame
            GUI.color = palette.AccentDim;
            GUI.DrawTexture(new Rect(0, 0, _rect.width, 1), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(0, _rect.height - 1, _rect.width, 1), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(0, 0, 1, _rect.height), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(_rect.width - 1, 0, 1, _rect.height), Texture2D.whiteTexture);
            GUI.color = prev;

            var title = new GUIStyle(_title);
            title.normal.textColor = palette.Text;
            GUI.Label(new Rect(12, 6, 340, 22), "SEA POWER TOGETHER", title);

            var muted = new GUIStyle(_small);
            muted.normal.textColor = palette.Muted;
            muted.alignment = TextAnchor.MiddleRight;
            string clock = _time.EffectivePaused ? "PAUSED" : _time.DescribeTier(_time.EffectiveTier);
            string lamp = Theme.Lamp(_plugin.Net.IsRunning);
            GUI.Label(new Rect(_rect.width - 380, 6, 290, 22),
                "DTG " + Theme.Dtg() + "  " + Ai.MissionCatalog.DoctrineName(_plugin.ResolveDoctrine())
                + "  " + clock + "  " + lamp + _session.StatusText, muted);

            if (GUI.Button(new Rect(_rect.width - 74, 5, 22, 18), _expanded ? "▣" : "▢"))
                _expanded = !_expanded;
            if (GUI.Button(new Rect(_rect.width - 50, 5, 20, 18), Collapsed ? "▸" : "▾"))
                Collapsed = !Collapsed;
            if (GUI.Button(new Rect(_rect.width - 26, 5, 20, 18), "×"))
                Visible = false;

            if (Collapsed) return;

            // ── hairline under the header ───────────────────────────────────────
            GUI.color = palette.AccentDim;
            GUI.DrawTexture(new Rect(0, 26, _rect.width, 1), Texture2D.whiteTexture);
            GUI.color = prev;

            if (!_expanded) { DrawCompact(palette); return; }
            // ── situation bar: the numbers a commander reads first ─────────────
            var big = new GUIStyle(_title) { fontSize = 15 };
            big.normal.textColor = palette.Text;
            GUI.Label(new Rect(12, 29, _rect.width - 24, 22),
                Theme.Lamp(_plugin.Net.IsRunning) + "  " + clock
                + "      DTG " + Theme.Dtg()
                + "      FLEET " + FleetCount()
                + "      TASK " + CountJobs(), big);

            // ── pinned guidance: the current step never scrolls away ───────────
            var guide = new GUIStyle(_label);
            guide.normal.textColor = palette.Lamp;
            string guideText = UnityEngine.Time.unscaledTime - _intentReportAt < 4f && !string.IsNullOrEmpty(_intentReport)
                ? "✓ " + _intentReport
                : "→ " + NextStepHint();
            float guideW = _rect.width - 24;
            GUI.Label(new Rect(12, 51, guideW, 20), guideText, guide);

            float bodyTop = 80f;
            float bodyH = _rect.height - bodyTop - 6f;

            // ── left column: connection, fleet, groups ─────────────────────────
            float leftW = Mathf.Clamp(_rect.width * 0.34f, 320f, 480f);
            GUILayout.BeginArea(new Rect(10, bodyTop, leftW, bodyH));
            _scrollLeft = GUILayout.BeginScrollView(_scrollLeft);
            DrawSession();
            GUILayout.Space(6);
            DrawFleet(palette);
            GUILayout.Space(6);
            DrawGroups(palette);
            GUILayout.EndScrollView();
            GUILayout.EndArea();

            GUI.color = palette.AccentDim;
            GUI.DrawTexture(new Rect(10 + leftW + 6, bodyTop, 1, bodyH), Texture2D.whiteTexture);
            GUI.color = prev;

            // ── right column: orders, objectives, adjutant, commander, log ──────
            GUILayout.BeginArea(new Rect(10 + leftW + 16, bodyTop, _rect.width - leftW - 26, bodyH));
            _scrollRight = GUILayout.BeginScrollView(_scrollRight);
            DrawIntent();
            GUILayout.Space(6);
            DrawObjectives();
            GUILayout.Space(6);
            DrawAdjutant(palette);
            GUILayout.Space(6);
            DrawTime();
            GUILayout.Space(6);
            DrawTactical();
            GUILayout.Space(6);
            DrawCommander();
            GUILayout.Space(6);
            DrawJobs();
            GUILayout.Space(6);
            DrawLog();
            GUILayout.EndScrollView();
            GUILayout.EndArea();
        }

        private static string ShortName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "";
            int dash = name.IndexOf('-');
            return dash > 0 ? name.Substring(0, dash) : (name.Length > 12 ? name.Substring(0, 12) : name);
        }

        /// <summary>One line telling the player what to do next, in the order the UI expects.</summary>
        private string NextStepHint()
        {
            if (_pendingTask.HasValue) return "在地图上点选任务区域（右键取消）";
            if (_editField == EditField.Intent) return "输入指令后按回车下达";
            var sel = Ai.CommanderKeys.Selected();
            if (sel == null) return "第 1 步：点副官区的「副官托管」让 AI 接管，或在左栏选一艘船";
            if (CountJobs() == 0) return "第 2 步：开「副官托管」自动部署，或给 " + ShortName(sel.name) + " 选任务";
            return "第 3 步：继续给其他舰下任务，或看下面的副官建议";
        }

        /// <summary>One button that gets an idle fleet doing something sensible.</summary>
        private void StartQuickDeployment()
        {
            var objectives = Ai.MissionObjectives.Read();
            foreach (var o in objectives)
            {
                if (o.Completed || o.Failed) continue;
                var kind = Ai.MissionObjectives.SuggestTask(o.Text);
                if (kind.HasValue)
                {
                    DeployForObjective(kind.Value);
                    _intentReport = "按目标起步：" + kind.Value;
                    return;
                }
            }
            DeployForObjective(Ai.TaskKind.Patrol);
            _intentReport = "无明确目标，全队区域巡逻起步";
        }

        private void DrawCompact(Theme.Palette p)
        {
            GUILayout.BeginArea(new Rect(10, 28, _rect.width - 20, _rect.height - 36));
            GUILayout.Label("状态 " + _session.StatusText, _small);
            GUILayout.Label("时间 " + (_time.EffectivePaused ? "PAUSED" : _time.DescribeTier(_time.EffectiveTier))
                + "   委托 " + CountJobs() + " 个", _small);
            var sel = Ai.CommanderKeys.Selected();
            GUILayout.Label("选中 " + (sel != null ? Theme.UnitGlyph(sel) + " " + sel.name : "无"), _small);
            Btn("展开作战窗口", () => _expanded = true);
            GUILayout.EndArea();
        }

        /// <summary>Clicking a fleet row selects that unit in the game, so the panel
        /// can drive selection instead of asking the player to find it on the map.</summary>
        private static void SelectUnit(ObjectBase unit)
        {
            try
            {
                var rp = SeaPower.Singleton<SeaPower.RenderPosition>.InstanceExists(false)
                    ? SeaPower.Singleton<SeaPower.RenderPosition>.Instance : null;
                if (rp != null && unit != null) rp.switchToObject(unit, false, false, false);
            }
            catch { }
        }

        private static int FleetCount()
        {
            var tf = SeaPower.Globals._playerTaskforce;
            if (tf?.TaskforceObjects == null) return 0;
            int n = 0;
            foreach (var u in tf.TaskforceObjects) if (u != null && !u.IsDestroyed) n++;
            return n;
        }

        private static int CountJobs()
        {
            int n = 0;
            foreach (var _ in Ai.AiCommander.All) n++;
            return n;
        }

        /// <summary>
        /// Hand-drawn text field. The game's Noesis layer swallows IMGUI input
        /// events, so a real TextField never receives focus; this one registers its
        /// rectangle like the buttons and reads characters from Input.inputString.
        /// </summary>
        private void DrawField(EditField field, string value, params GUILayoutOption[] options)
        {
            var all = new GUILayoutOption[options.Length + 1];
            all[0] = GUILayout.Height(28f);
            Array.Copy(options, 0, all, 1, options.Length);

            var rect = GUILayoutUtility.GetRect(new GUIContent(" "), GUI.skin.box, all);
            bool editing = _editField == field;

            GUI.Box(rect, "");
            if (editing)
            {
                var prev = GUI.color;
                GUI.color = new Color(1f, 0.82f, 0.25f, 1f);
                GUI.DrawTexture(new Rect(rect.x, rect.y, rect.width, 2f), Texture2D.whiteTexture);
                GUI.color = prev;
            }

            string shown = value ?? "";
            if (editing) shown += "|";
            else if (shown.Length == 0) shown = field == EditField.Intent ? "点这里输入指令…" : "127.0.0.1";
            GUI.Label(new Rect(rect.x + 6, rect.y + 5, rect.width - 12, 20), shown, _label);

            if (Event.current.type == EventType.Repaint)
            {
                var sp = GUIUtility.GUIToScreenPoint(rect.position);
                var screen = new Rect(sp.x, sp.y, rect.width, rect.height);
                if (field == EditField.Intent) _intentRect = screen; else _ipRect = screen;
            }
        }

        private void BeginEdit(EditField field)
        {
            if (_editField == field) return;
            if (_editField != EditField.None) EndEdit(true);
            _editField = field;
            if (field == EditField.HostIP)
            {
                _ipEditBackup = _ip;
                _ip = "";               // start from scratch; Escape restores the backup
            }
            if (field == EditField.Intent) _intentReport = "";
        }

        /// <summary>Leave the field: commit keeps the typed text, cancel restores it.</summary>
        private void EndEdit(bool commit)
        {
            if (_editField == EditField.HostIP)
            {
                if (commit)
                {
                    _ip = NormalizeHost(_ip);
                    try { _plugin.CfgHostIP.Value = _ip; } catch { }
                }
                else _ip = _ipEditBackup;
            }
            _editField = EditField.None;
        }

        private static string NormalizeHost(string value)
        {
            var s = (value ?? "").Trim();
            return s.Length == 0 ? "127.0.0.1" : s;
        }

        /// <summary>
        /// The adjutant block: the historical decision the scenario nods to, then
        /// the live course corrections ranked by urgency. Suggestions are buttons,
        /// never automatic - the player keeps command.
        /// </summary>
        private void DrawAdjutant(Theme.Palette p)
        {
            GUILayout.Label(Theme.Header("副官 ADJUTANT"), _title);

            string hist = Ai.Adjutant.HistoricalNote();
            if (!string.IsNullOrEmpty(hist))
            {
                var note = new GUIStyle(_small);
                note.normal.textColor = p.Muted;
                note.wordWrap = true;
                GUILayout.Label("史: " + hist, note);
            }

            GUILayout.BeginHorizontal();
            Btn(Ai.Autopilot.Enabled ? "取消托管" : "副官托管", () => Ai.Autopilot.Toggle(), GUILayout.Width(96));
            Btn("全部采纳", AdoptAllAdvice, GUILayout.Width(96));
            GUILayout.EndHorizontal();
            if (Ai.Autopilot.Enabled)
            {
                var ac = new GUIStyle(_small);
                ac.normal.textColor = p.Lamp;
                GUILayout.Label("▶ " + Ai.Autopilot.LastReport, ac);
            }
            var advice = _cachedAdvice ?? Ai.Adjutant.Evaluate();
            if (advice.Count == 0)
            {
                GUILayout.Label("无异常，按当前计划执行", _small);
                return;
            }


            int shown = 0;
            foreach (var a in advice)
            {
                if (shown++ >= 3) break;
                var style = new GUIStyle(_small);
                style.normal.textColor = a.Priority == 1 ? p.Warn : a.Priority == 2 ? p.Lamp : p.Muted;

                GUILayout.BeginHorizontal();
                GUILayout.Label("[" + a.Tag + "] " + a.Text, style);
                if (a.Action.HasValue)
                {
                    var k = a.Action.Value;
                    Btn("执行", () => DeployForObjective(k), GUILayout.Width(48));
                }
                GUILayout.EndHorizontal();
            }
        }

        /// <summary>Accept every suggestion the adjutant currently has, in priority order.</summary>
        private void AdoptAllAdvice()
        {
            int acted = 0;
            foreach (var a in Ai.Adjutant.Evaluate())
            {
                if (!a.Action.HasValue) continue;
                DeployForObjective(a.Action.Value);
                acted++;
            }
            _intentReport = acted > 0 ? "已采纳副官建议 " + acted + " 条" : "副官暂无建议";
            _intentReportAt = UnityEngine.Time.unscaledTime;
        }

        /// <summary>Scenario objectives as the game tracks them, with a one-click deployment.</summary>
        /// <summary>Run one advice: a damage-control item applies to its own hull only.</summary>
        private void ExecuteAdvice(Ai.Adjutant.Advice a)
        {
            if (!a.Action.HasValue) return;
            int n = a.Unit != null
                ? Ai.CommanderKeys.DeployOne(a.Action.Value, a.Unit)
                : Ai.CommanderKeys.DeployFor(a.Action.Value);
            _intentReport = n > 0 ? "执行 " + a.Action.Value + " → " + n : "没有适用单位";
            _intentReportAt = UnityEngine.Time.unscaledTime;
            Ai.Autopilot.ReportManual(_intentReport);
        }

        private void DrawObjectives()
        {
            var list = _cachedObjectives ?? Ai.MissionObjectives.Read();
            GUILayout.Label(Theme.Header("任务目标 OBJECTIVES " + list.Count), _title);
            if (list.Count == 0) { GUILayout.Label("无", _small); return; }

            int shown = 0;
            foreach (var o in list)
            {
                if (shown++ >= 4) break;
                string txt = o.Text ?? "";
                if (txt.Length > 24) txt = txt.Substring(0, 24) + "…";
                GUILayout.Label(o.Glyph + " " + txt + "  " + o.State, _small);
            }
        }

        private void DeployForObjective(Ai.TaskKind kind)
        {
            int n = Ai.CommanderKeys.DeployFor(kind);
            _intentReport = n > 0 ? "按目标部署 " + kind + " → " + n + " 艘" : "没有适用单位或无需动作";
            _intentReportAt = UnityEngine.Time.unscaledTime;
        }

        private void DrawIntent()
        {
            GUILayout.Label(Theme.Header("指令 ORDER"), _title);
            GUILayout.BeginHorizontal();

            DrawField(EditField.Intent, _intentText, GUILayout.ExpandWidth(true));
            Btn("下达", SubmitAndContinue, GUILayout.Width(48));
            Btn("粘贴", PasteClipboard, GUILayout.Width(48));
            GUILayout.EndHorizontal();

            if (!string.IsNullOrEmpty(_intentReport)) GUILayout.Label(_intentReport, _small);
            else GUILayout.Label("例: 021 051 在右侧构建防空网络 间距12", _small);
        }

        /// <summary>Feed this frame's keystrokes into whichever field owns the keyboard.</summary>
        private void TickTextEditing()
        {
            if (_editField == EditField.None) return;

            if (Input.GetKeyDown(KeyCode.Escape)) { EndEdit(false); return; }

            // paste from the system clipboard: Input.inputString never carries a
            // paste, so Ctrl+V (and the Paste button) read the buffer directly
            bool ctrl = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl)
                        || Input.GetKey(KeyCode.LeftCommand) || Input.GetKey(KeyCode.RightCommand);
            if (ctrl && Input.GetKeyDown(KeyCode.V))
            {
                PasteClipboard();
                return;
            }
            if (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter))
            {
                if (_editField == EditField.Intent) ExecuteIntent();
                EndEdit(true);
                return;
            }

            string typed = Input.inputString;
            if (string.IsNullOrEmpty(typed))
            {
                if (Input.GetKeyDown(KeyCode.Backspace)) RemoveLastChar();
                return;
            }

            foreach (char ch in typed)
            {
                if (ch == '\b') RemoveLastChar();
                else if (ch == '\n' || ch == '\r')
                {
                    if (_editField == EditField.Intent) ExecuteIntent();
                    EndEdit(true);
                    return;
                }
                else if (!char.IsControl(ch)) AppendChar(ch);
            }
        }

        private void AppendChar(char ch)
        {
            if (_editField == EditField.Intent)
            {
                if (_intentText.Length < 120) _intentText += ch;
                return;
            }
            bool accepted = char.IsLetterOrDigit(ch) || ch == '.' || ch == ':' || ch == '-' || ch == '_';
            if (accepted && _ip.Length < 24) _ip += ch;
        }

        private void RemoveLastChar()
        {
            if (_editField == EditField.Intent)
            {
                if (_intentText.Length > 0) _intentText = _intentText.Substring(0, _intentText.Length - 1);
                return;
            }
            if (_ip.Length > 0) _ip = _ip.Substring(0, _ip.Length - 1);
        }

        public bool IsEditingText => _editField != EditField.None;

        /// <summary>Append the system clipboard to the order field (sanitised to one line).</summary>
        public void PasteClipboard()
        {
            string clip;
            try { clip = GUIUtility.systemCopyBuffer; }
            catch { return; }
            if (string.IsNullOrEmpty(clip)) return;
            clip = clip.Replace("\r", " ").Replace("\n", " ").Trim();
            if (clip.Length == 0) return;
            if (_editField == EditField.HostIP)
            {
                _ip += clip;
                return;
            }

            BeginEdit(EditField.Intent);
            if (_intentText.Length + clip.Length > 400) clip = clip.Substring(0, Mathf.Max(0, 400 - _intentText.Length));
            _intentText += clip;
        }

        /// <summary>Run the order, clear the line, stay in the field for the next one.</summary>
        private void SubmitAndContinue()
        {
            ExecuteIntent();
            _intentText = "";
            _editField = EditField.Intent;   // keep typing without re-clicking the box
        }

        private void ExecuteIntent()
        {
            var intents = Ai.IntentParser.ParseAll(_intentText, _group, Ai.CommanderKeys.Selected());
            if (intents.Count == 0) { _intentReport = "✗ 输入为空"; return; }

            var lines = new System.Collections.Generic.List<string>();
            foreach (var it in intents)
            {
                if (it.Error != null) { lines.Add("✗ " + it.Error); continue; }
                int n = Ai.IntentParser.Apply(it);
                lines.Add((n > 0 ? "✓ " : "· ") + it.Report);
            }
            _intentReport = string.Join("\n", lines);
            Plugin.Log.LogInfo("[Order] " + _intentText + " -> " + _intentReport);
        }
        private void DrawFleet(Theme.Palette p)
        {
            GUILayout.Label(Theme.Header("舰队 FLEET"), _title);
            var tf = SeaPower.Globals._playerTaskforce;
            if (tf?.TaskforceObjects == null) { GUILayout.Label("无任务组", _small); return; }

            int shown = 0;
            foreach (var u in tf.TaskforceObjects)
            {
                if (u == null || u.IsDestroyed) continue;
                if (shown++ >= 8) break;
                var job = Ai.AiCommander.GetJob(u.UniqueID);
                GUILayout.BeginHorizontal();
                string nm = u.name ?? "";
                if (nm.Length > 14) nm = nm.Substring(0, 14);
                GUILayout.Label(Theme.UnitGlyph(u) + " " + nm
                    + "  " + Ai.UnitCapability.Summary(u)
                    + (job != null ? " " + Theme.MissionGlyph(job.Kind) : ""), _small);
                GUILayout.FlexibleSpace();
                Btn("+", () =>
                {
                    if (_group == null) _group = Ai.TaskGroups.Create();
                    Ai.TaskGroups.AddUnit(_group, u);
                }, GUILayout.Width(26));
                GUILayout.EndHorizontal();
            }
        }

        private void DrawGroups(Theme.Palette p)
        {
            GUILayout.Label(Theme.Header("编组 TASK GROUP"), _title);
            GUILayout.BeginHorizontal();
            Btn("+ 新编组", () => _group = Ai.TaskGroups.Create(), GUILayout.Width(84));
            foreach (var g in Ai.TaskGroups.All)
            {
                var gg = g;
                Btn(Ai.TaskGroups.Describe(gg), () => _group = gg, GUILayout.Width(96));
            }
            GUILayout.EndHorizontal();

            if (_group == null) { GUILayout.Label("选一个编组，或在舰队里点「加入编组」", _small); return; }

            var members = Ai.TaskGroups.Resolve(_group);
            string line = "";
            foreach (var m in members) line += Theme.UnitGlyph(m) + m.name + " ";
            GUILayout.Label("成员: " + (line == "" ? "无" : line), _small);

            GUILayout.BeginHorizontal();
            GUILayout.Label("角色 " + Ai.TaskGroups.RoleName(Ai.TaskGroups.EffectiveRole(_group)), _small, GUILayout.Width(90));
            Btn("守备", () => { _group.Role = Ai.TaskGroups.GroupRole.Guard; Plugin.Log.LogInfo("[编组] " + _group.Name + " → 守备"); }, GUILayout.Width(44));
            Btn("突击", () => { _group.Role = Ai.TaskGroups.GroupRole.Strike; Plugin.Log.LogInfo("[编组] " + _group.Name + " → 突击"); }, GUILayout.Width(44));
            Btn("掩护", () => { _group.Role = Ai.TaskGroups.GroupRole.Cover; Plugin.Log.LogInfo("[编组] " + _group.Name + " → 掩护"); }, GUILayout.Width(44));
            Btn("支援", () => { _group.Role = Ai.TaskGroups.GroupRole.Support; Plugin.Log.LogInfo("[编组] " + _group.Name + " → 支援"); }, GUILayout.Width(44));
            Btn("自动", () => { _group.Role = Ai.TaskGroups.GroupRole.Auto; }, GUILayout.Width(44));
            GUILayout.EndHorizontal();

            GUILayout.Label("部署（意图级）", _small);
            GUILayout.BeginHorizontal();
            Btn("构建防空网络", () => Deploy(Ai.FormationDeploy.Pattern.AawNet));
            Btn("反潜屏障", () => Deploy(Ai.FormationDeploy.Pattern.AswBarrier));
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            Btn("封锁线", () => Deploy(Ai.FormationDeploy.Pattern.BlockadeLine));
            Btn("伴随护航", () => Deploy(Ai.FormationDeploy.Pattern.EscortGroup));
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            Btn("0°", () => _deployBearing = 0f, GUILayout.Width(36));
            Btn("90°", () => _deployBearing = 90f, GUILayout.Width(40));
            Btn("180°", () => _deployBearing = 180f, GUILayout.Width(44));
            Btn("270°", () => _deployBearing = 270f, GUILayout.Width(44));
            GUILayout.Label("方位 " + _deployBearing + "°", _small);
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            GUILayout.Label("间距 " + _deploySpacing.ToString("0") + "km", _small, GUILayout.Width(80));
            Btn("−", () => _deploySpacing = Mathf.Max(4f, _deploySpacing - 2f), GUILayout.Width(28));
            Btn("+", () => _deploySpacing = Mathf.Min(40f, _deploySpacing + 2f), GUILayout.Width(28));
            GUILayout.EndHorizontal();

            Btn("移出选中", () => Ai.TaskGroups.RemoveUnit(_group, Ai.CommanderKeys.Selected()), GUILayout.Width(90));
        }

        private void Deploy(Ai.FormationDeploy.Pattern pattern)
        {
            if (_group == null) { _log = "先建一个编组"; return; }
            var units = Ai.TaskGroups.Resolve(_group);
            if (units.Count == 0) { _log = "编组是空的"; return; }

            var sel = Ai.CommanderKeys.Selected();
            var center = sel != null ? sel._geoPosition : units[0]._geoPosition;

            int n;
            switch (pattern)
            {
                case Ai.FormationDeploy.Pattern.AswBarrier:
                    n = Ai.FormationDeploy.AswBarrier(null, units, center, _deployBearing, _deploySpacing);
                    break;
                case Ai.FormationDeploy.Pattern.BlockadeLine:
                    n = Ai.FormationDeploy.BlockadeLine(null, units, center, _deployBearing, _deploySpacing);
                    break;
                case Ai.FormationDeploy.Pattern.EscortGroup:
                    n = Ai.FormationDeploy.EscortGroup(units, sel ?? units[0]);
                    break;
                default:
                    n = Ai.FormationDeploy.AawNet(null, units, center, _deployBearing, _deploySpacing);
                    break;
            }
            _log = Ai.FormationDeploy.PatternName(pattern) + " → " + n + " 艘";
        }

        private void DrawSession()
        {
            var net = _plugin.Net;
            GUILayout.Label("状态: " + _session.StatusText, _label);

            if (net.IsHost)
                GUILayout.Label("hosting · guests " + net.GuestCount + " · " + _session.GuestName, _small);
            else if (net.IsRunning)
                GUILayout.Label("guest · host " + _session.HostName + " · " + net.LatencyMs + "ms", _small);

            if (!net.IsRunning)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label("IP", _small, GUILayout.Width(18));
                DrawField(EditField.HostIP, _ip, GUILayout.Width(230));
                GUILayout.EndHorizontal();

                GUILayout.BeginHorizontal();
                Btn("Host 主机", () => _session.StartHost(_plugin.CfgPort.Value));
                Btn("Connect 加入", () => { EndEdit(true); _session.StartClient(_ip, _plugin.CfgPort.Value); });
                GUILayout.EndHorizontal();
            }
            else
            {
                GUILayout.BeginHorizontal();
                Btn("Stop 断开", () => _session.Stop());
                Btn("强制同步 F8", () => _session.RequestSnapshotBurst());
                GUILayout.EndHorizontal();
            }

            GUILayout.Label("UDP " + _plugin.CfgPort.Value + " · 协议 v" + Wire.ProtocolVersion, _small);
        }

        private void DrawTime()
        {
            GUILayout.Label(Theme.Header("时钟 CLOCK"), _title);
            GUILayout.Label("生效: " + (_time.EffectivePaused ? "PAUSED" : _time.DescribeTier(_time.EffectiveTier)), _label);

            bool active = _plugin.Net.IsHost || _plugin.Net.IsConnectedToHost;

            GUILayout.BeginHorizontal();
            GUI.enabled = active;
            Btn(_time.LocalPaused ? "▶ 继续" : "⏸ 暂停", () => _time.LocalPauseToggle(), GUILayout.Width(80));
            Btn("− 慢", () => _time.LocalSpeedDown(), GUILayout.Width(56));
            Btn("+ 快", () => _time.LocalSpeedUp(), GUILayout.Width(56));
            GUI.enabled = true;
            GUILayout.EndHorizontal();

            GUILayout.Label("本机请求: " + (_time.LocalPaused ? "暂停" : _time.DescribeTier(_time.LocalTier)), _small);

            var players = _time.Players;
            if (players != null)
            {
                for (int i = 0; i < players.Count; i++)
                {
                    var p = players[i];
                    string mark = p.RequestPause ? "⏸" : Describe(p.RequestTier);
                    GUILayout.Label("  " + (p.IsHost ? "[host] " : "[guest] ") + p.Name + " → " + mark, _small);
                }
            }
        }

        private static string Describe(int tier)
        {
            var values = Time.TimeAuthority.TierValues;
            int t = Mathf.Clamp(tier, 1, values.Length - 1);
            return values[t].ToString("0.#") + "x";
        }

        private int _categoryIndex;

        /// <summary>
        /// The two native controls players reach for constantly - weapon posture and
        /// sensor emissions - surfaced inside the panel so they can be set from here
        /// instead of hunting the game's own context menus.
        /// </summary>
        private void DrawTactical()
        {
            GUILayout.Label(Theme.Header("战术 TACTICAL"), _title);
            var sel = Ai.CommanderKeys.Selected();
            if (sel == null) { GUILayout.Label("先选中一个单位", _small); return; }

            GUILayout.BeginHorizontal();
            Btn("自由开火", () => SetWeapon(sel, SeaPower.ObjectBase.WeaponStatus.Free));
            Btn("确认开火", () => SetWeapon(sel, SeaPower.ObjectBase.WeaponStatus.Tight));
            Btn("限制开火", () => SetWeapon(sel, SeaPower.ObjectBase.WeaponStatus.Hold));
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            Btn("传感器开", () => SetSensors(sel, true));
            Btn("传感器关", () => SetSensors(sel, false));
            GUILayout.EndHorizontal();

            GUILayout.Label("当前: " + Ai.UnitCapability.Summary(sel), _small);
        }

        private void SetWeapon(ObjectBase unit, ObjectBase.WeaponStatus status)
        {
            try
            {
                unit.SetWeaponStatus(status, false);
                _intentReport = "武器状态 → " + status;
                _intentReportAt = UnityEngine.Time.unscaledTime;
                Ai.Autopilot.ReportManual(_intentReport);
            }
            catch (Exception e) { _intentReport = "设置失败: " + e.Message; }
        }

        private void SetSensors(ObjectBase unit, bool on)
        {
            try
            {
                Ai.UnitCapability.SensorsOn(unit, on);
                _intentReport = on ? "传感器已开启" : "传感器已关闭";
                _intentReportAt = UnityEngine.Time.unscaledTime;
                Ai.Autopilot.ReportManual(_intentReport);
            }
            catch (Exception e) { _intentReport = "设置失败: " + e.Message; }
        }

        private void DrawCommander()
        {
            var doctrine = _plugin.ResolveDoctrine();

            GUILayout.BeginHorizontal();
            GUILayout.Label(Theme.Header("指挥 COMMAND"), _title);
            Btn("术语:" + Ai.MissionCatalog.DoctrineName(doctrine) + (_plugin.DoctrineIsAuto ? " 自动" : ""),
                () => _plugin.CycleDoctrine(), GUILayout.Width(150));
            GUILayout.EndHorizontal();

            // command scope: one ship / its formation / the whole taskforce. Orders
            // go to every suitable unit in scope, so a group never needs six clicks.
            GUILayout.BeginHorizontal();
            Btn("单舰", () => Ai.CommanderKeys.Scope = AiCommander.Scope.Single, GUILayout.Width(58));
            Btn("编队", () => Ai.CommanderKeys.Scope = AiCommander.Scope.Formation, GUILayout.Width(58));
            Btn("全队", () => Ai.CommanderKeys.Scope = AiCommander.Scope.Taskforce, GUILayout.Width(58));
            GUILayout.Label("范围: " + ScopeName(Ai.CommanderKeys.Scope), _small);
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            Btn("自动委托: " + (_plugin.CfgAutoDelegate.Value ? "开" : "关"),
                () => _plugin.CfgAutoDelegate.Value = !_plugin.CfgAutoDelegate.Value, GUILayout.Width(120));
            GUILayout.Label("空闲单位自动分配任务", _small);
            GUILayout.EndHorizontal();

            var selected = Ai.CommanderKeys.Selected();
            if (selected == null)
            {
                GUILayout.Label("选中一个单位再下任务", _small);
                return;
            }

            GUILayout.Label("选中: " + selected.name, _label);
            var job = Ai.AiCommander.GetJob(selected.UniqueID);
            GUILayout.Label("任务: " + (job == null ? "无 (手动)" : job.Label), _small);

            var cats = Ai.MissionCatalog.Categories;
            _categoryIndex = Mathf.Clamp(_categoryIndex, 0, cats.Length - 1);

            GUILayout.BeginHorizontal();
            Btn("◀", () => _categoryIndex = (_categoryIndex + cats.Length - 1) % cats.Length, GUILayout.Width(28));
            GUILayout.Label(Ai.MissionCatalog.CategoryName(cats[_categoryIndex], doctrine), _label);
            Btn("▶", () => _categoryIndex = (_categoryIndex + 1) % cats.Length, GUILayout.Width(28));
            GUILayout.EndHorizontal();

            var missions = Ai.MissionCatalog.InCategory(cats[_categoryIndex]);
            for (int i = 0; i < missions.Count; i += 2)
            {
                var m = missions[i];
                GUILayout.BeginHorizontal();
                Btn(Ai.MissionCatalog.Name(m, doctrine) + " [" + m.Hotkey + "]",
                    () => BeginMission(m.Kind));
                if (i + 1 < missions.Count)
                {
                    var m2 = missions[i + 1];
                    Btn(Ai.MissionCatalog.Name(m2, doctrine) + " [" + m2.Hotkey + "]",
                        () => BeginMission(m2.Kind));
                }
                GUILayout.EndHorizontal();
            }

            // station radius for area missions - the value a staff would print on
            // the order, not something to inherit from wherever the ship happens to be
            GUILayout.BeginHorizontal();
            GUILayout.Label("区域半径 " + _radiusKm.ToString("0") + "km", _small, GUILayout.Width(110));
            Btn("−", () => _radiusKm = Mathf.Max(5f, _radiusKm - 5f), GUILayout.Width(28));
            Btn("+", () => _radiusKm = Mathf.Min(100f, _radiusKm + 5f), GUILayout.Width(28));
            GUILayout.EndHorizontal();

            if (_pendingTask.HasValue)
                GUILayout.Label("▶ 在地图上点选任务区域（右键取消）", _label);
            else
                GUILayout.Label("点任务后在图上点区域；快捷键直接以当前位置下达", _small);

            GUILayout.BeginHorizontal();
            Btn("取消任务 L", () => Ai.CommanderKeys.ClearSelected());
            Btn("快捷键帮助", () => _log = HotkeyHelp);
            GUILayout.EndHorizontal();
        }

        private static string ScopeName(AiCommander.Scope scope)
        {
            switch (scope)
            {
                case AiCommander.Scope.Formation: return "编队";
                case AiCommander.Scope.Taskforce: return "全任务组";
                default: return "单舰";
            }
        }

        private bool _expanded = true;
        private Ai.TaskGroups.Group _group;
        private float _deployBearing = 90f;
        private float _deploySpacing = 12f;
        private string _intentText = "";
        private string _intentReport = "";
        private float _intentReportAt = -100f;

        /// <summary>
        /// Which hand-drawn field owns the keyboard. The game's Noesis layer swallows
        /// IMGUI input events, so a real GUILayout.TextField can never be focused and
        /// can never be typed into - every field in this panel is drawn by hand and
        /// fed from Input.inputString instead.
        /// </summary>
        private enum EditField { None, Intent, HostIP }

        private EditField _editField = EditField.None;
        private Rect _intentRect;
        private Rect _ipRect;
        private string _ipEditBackup = "";

        private bool _mouseHeld;
        private bool _rightHeld;
        private bool _leftPressed;
        private bool _rightPressed;
        private Vector2 _scrollLeft;
        private Vector2 _scrollRight;

        private TaskKind? _pendingTask;
        private float _radiusKm = 15f;

        /// <summary>Area missions wait for a chart click; the rest act on what is already selected.</summary>
        private void BeginMission(TaskKind kind)
        {
            var u = Ai.CommanderKeys.Selected();
            if (u == null) { _log = "先选中一个单位"; return; }
            if (Ai.CommanderKeys.NeedsStation(kind))
            {
                _pendingTask = kind;
                return;
            }
            Ai.CommanderKeys.Execute(kind);
        }

        /// <summary>Handles the map click that completes a two-step mission order.</summary>
        public void HandleMapPick()
        {
            if (!_pendingTask.HasValue || !Visible) return;

            if (_rightPressed)
            {
                _pendingTask = null;
                return;
            }

            if (!_leftPressed) return;

            Vector2 p = PointerGui();
            if (new Rect(_rect.x, _rect.y, _rect.width, _rect.height).Contains(p)) return;

            var u = Ai.CommanderKeys.Selected();
            if (u == null) { _pendingTask = null; return; }

            if (!GeoPick.TryPick(Input.mousePosition, out var geo))
            {
                _log = "无法在地图上取点（相机不可用）";
                _pendingTask = null;
                return;
            }

            var kind = _pendingTask.Value;
            _pendingTask = null;
            Ai.CommanderKeys.SubmitAt(kind, u, null, geo, _radiusKm, 0f, 0f, Ai.CommanderKeys.Scope);
        }

        private void DrawJobs()
        {
            int count = 0;
            foreach (var _ in Ai.AiCommander.All) count++;
            GUILayout.Label(Theme.Header("任务 TASKING " + count), _title);
            if (count == 0)
            {
                GUILayout.Label("暂无委托", _small);
                return;
            }

            int shown = 0;
            foreach (var job in Ai.AiCommander.All)
            {
                if (shown++ >= 6) break;
                GUILayout.Label("  " + job.UnitName + " — " + job.Label, _small);
            }
        }

        private const string HotkeyHelp =
            "P 巡逻 1 防空 2 反潜 3 反潜线 4 反舰突击 5 拦截 6 对陆\n" +
            "7 编队警戒 8 前出警戒 9 护航 0 封锁 N 侦察 T 跟踪\n" +
            "C 待机 V 脱离 H 返航 L 取消  F9 面板 F8 强同步";

        private void DrawLog()
        {
            GUILayout.Label(Theme.Header("日志 LOG"), _title);
            GUILayout.Label(_log, _small);
        }

        /// <summary>Draw-only button whose rectangle is registered for TickInput.</summary>
        private void Btn(string text, Action action, params GUILayoutOption[] options)
        {
            var rect = GUILayoutUtility.GetRect(new GUIContent(text), _button, options);
            if (Event.current.type != EventType.Repaint) return;

            GUI.Button(rect, text, _button);

            // rect lives in window/group space; TickInput compares against the raw
            // pointer in screen space, so translate before recording. Doing it on
            // Repaint only keeps GUI.matrix final.
            var sp = GUIUtility.GUIToScreenPoint(rect.position);
            _hits.Add(new Hit { Rect = new Rect(sp.x, sp.y, rect.width, rect.height), Action = action });
        }
    }
}