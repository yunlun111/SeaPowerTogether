using System;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace SeaPowerTogether
{
    [BepInPlugin(Guid, "Sea Power Together", Version)]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "com.seapowertogether.plugin";
        public const string Version = "0.1.0";

        internal static Plugin Instance;
        internal static ManualLogSource Log;

        public ConfigEntry<string> CfgRole;
        public ConfigEntry<string> CfgHostIP;
        public ConfigEntry<int> CfgPort;
        public ConfigEntry<bool> CfgAutoStart;
        public ConfigEntry<int> CfgSnapshotHz;
        public ConfigEntry<bool> CfgAircraftAI;
        public ConfigEntry<bool> CfgAutoTest;
        public ConfigEntry<string> CfgAutoTestFolders;
        public ConfigEntry<bool> CfgAutoLoadMissions;
        public ConfigEntry<int> CfgClickX;
        public ConfigEntry<int> CfgClickY;

        // BepInEx stopped flushing LogOutput.log after startup on 0.8.7, so aircraft
        // diagnostics go to their own file that we control.
        public static void AirDiag(string line)
        {
            try
            {
                string path = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "spt-air.log");
                try
                {
                    var fi = new System.IO.FileInfo(path);
                    if (fi.Exists && fi.Length > 8L * 1024 * 1024)
                    {
                        if (System.IO.File.Exists(path + ".old")) System.IO.File.Delete(path + ".old");
                        System.IO.File.Move(path, path + ".old");
                    }
                }
                catch { }

                System.IO.File.AppendAllText(path, DateTime.Now.ToString("HH:mm:ss") + "  " + line + Environment.NewLine);
            }
            catch { }
        }
        public ConfigEntry<bool> CfgVerbose;

        internal Net.Transport Net;
        internal Session.CoopSession Session;
        internal Time.TimeAuthority Time;
        internal Ui.Hud Hud;

        private Harmony _harmony;
        private bool _autoStarted;

        private void Awake()
        {
            Instance = this;
            Log = Logger;

            // The clock must keep ticking when the window is not focused: a guest
            // alt-tabbing to a browser should still receive the host's stream, and
            // the host should not stall the battle while it is behind another window.
            Application.runInBackground = true;
            // The flag itself is kept in sync from AiCommander.Tick: the mission loader
            // reads it from the scenario ini after this Awake runs, so setting it here
            // would just be overwritten.

            CfgRole = Config.Bind("Session", "Role", "Offline", "Offline | Host | Client");
            CfgHostIP = Config.Bind("Session", "HostIP", "127.0.0.1", "Address of the host when Role=Client");
            CfgPort = Config.Bind("Session", "Port", 7877, "UDP port");
            CfgAutoStart = Config.Bind("Session", "AutoStart", false, "Start hosting / connecting on mission load");
            CfgSnapshotHz = Config.Bind("Sync", "SnapshotHz", 12, "Unit state stream rate (host -> guest)");
            // The game runs its aircraft AI state machine only for enemy aircraft:
            // CanUseAIStates returns Globals.useExperimentalAircraftAI for player
            // hulls, and that defaults to false. Player strike aircraft therefore had
            // no dive-bombing or evasion logic at all.
            CfgAircraftAI = Config.Bind("Sim", "ExperimentalAircraftAI", true,
                "Let player aircraft use the game's own AI state machine (dive bombing, evasion).");

            // Batch play-testing: every mission that finishes loading is taken over by
            // the autopilot, and its outcome is appended to spt-autotest.log.
            CfgAutoTest = Config.Bind("Commander", "AutoTest", false,
                "Automatically engage the autopilot when a mission loads and log the outcome to spt-autotest.log.");
            CfgAutoTestFolders = Config.Bind("Commander", "AutoTestFolders", "PLAN",
                "Comma-separated scenario folders to run unattended: PLAN, NATO, Warsaw Pact, Other, JMSDF, Campaign Scenarios.");
            CfgAutoLoadMissions = Config.Bind("Commander", "AutoLoadMissions", false,
                "Load the next scenario programmatically. EXPERIMENTAL: still trips a null unit lookup on 0.8.7.");
            CfgClickX = Config.Bind("Debug", "ClickX", 100, "F10 injected click X");
            CfgClickY = Config.Bind("Debug", "ClickY", 195, "F10 injected click Y");
            CfgVerbose = Config.Bind("Debug", "Verbose", false, "Per-tick debug logging");
            CfgAutoDelegate = Config.Bind("Commander", "AutoDelegate", false,
                "Give every idle own unit a standing job automatically, so formations never need re-issuing one by one");
            CfgDoctrine = Config.Bind("Commander", "Doctrine", "Auto",
                "Staff language for the mission panel: Auto | PLA | WarsawPact | NATO. Auto reads the player's side from the loaded mission.");
            CfgDebugMissionIndex = Config.Bind("Debug", "MissionIndex", 0, "F7 test mission index (0..2)");
            CfgAutoLoadTestMission = Config.Bind("Debug", "AutoLoadTestMission", false,
                "DEV: load the test mission automatically after the main menu settles (for two-instance testing)");
            CfgTrainEpisodes = Config.Bind("Training", "Episodes", 0,
                "Auto-start episodes at boot: 0 = off, -1 = run forever, N = stop after N");
            CfgTrainHorizon = Config.Bind("Training", "HorizonSeconds", 300f,
                "Simulated seconds per episode before scoring and resetting");
            CfgTrainCompression = Config.Bind("Training", "Compression", 50f,
                "Clock multiplier for training runs (20 = mission default, 50 is the fidelity sweet spot)");
            CfgTrainRadius = Config.Bind("Training", "StartJitterKm", 40f,
                "Starting-position scramble radius for surface ships and submarines");

            Net = new Net.Transport();
            Time = new Time.TimeAuthority(Net);
            Session = new Session.CoopSession(Net, Time);
            Hud = new Ui.Hud(this, Session, Time) { Visible = true };

            _harmony = new Harmony(Guid);
            try
            {
                _harmony.PatchAll();
            }
            catch (Exception e)
            {
                Log.LogError("Harmony patching failed: " + e);
            }

            Log.LogInfo("Sea Power Together v" + Version + " ready. F9 opens the panel.");
        }

        private void Update()
        {
            try
            {
                Net.Poll();
                Session.Tick();
                Time.Tick();
                Ai.AiCommander.Tick();
                Ai.Autopilot.Tick();
                Ai.AutoTest.Tick();
                Ai.AiCommander.AutoDelegateTick(CfgAutoDelegate != null && CfgAutoDelegate.Value && !Ai.Autopilot.Enabled);
                Hud.TickInput();
                TryAutoStart();
                TryAutoLoadTestMission();
                DebugTools.Tick();
                Training.EpisodeRunner.Tick();
                TryAutoTrain();
            }
            catch (Exception e)
            {
                Log.LogError("[Tick] " + e);
            }

            Hotkeys();
            Hud.HandleMapPick();
        }

        // ── hotkeys ──────────────────────────────────────────────────────────
        //
        // The game's Noesis UI can swallow IMGUI clicks, and whether the legacy
        // Input class or the new Input System is live depends on the build, so
        // every binding is read from both and either one firing is enough.

        private static readonly System.Collections.Generic.Dictionary<KeyCode, float> LastKey =
            new System.Collections.Generic.Dictionary<KeyCode, float>();

        /// <summary>
        /// Legacy Input only, with a 250 ms debounce. The new Input System's
        /// wasPressedThisFrame was reported as permanently true in this build
        /// (the game runs the legacy input path), which made every hotkey fire on
        /// every frame; the debounce keeps a stuck source from spamming orders.
        /// </summary>
        private static bool KeyDown(KeyCode legacy)
        {
            if (LastKey.TryGetValue(legacy, out var last) && UnityEngine.Time.unscaledTime - last < 0.25f)
                return false;
            if (!Input.GetKeyDown(legacy)) return false;
            LastKey[legacy] = UnityEngine.Time.unscaledTime;
            return true;
        }

        private static bool ShiftHeld()
        {
            if (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift)) return true;
            var kb = UnityEngine.InputSystem.Keyboard.current;
            return kb != null && kb.leftShiftKey.isPressed;
        }

        private void Hotkeys()
        {
            // F9 stays live while a text field owns the keyboard so the panel can
            // still be dismissed mid-edit. Everything below is a plain key that
            // belongs to whatever the player is typing.
            if (KeyDown(KeyCode.F9)) Hud.Visible = !Hud.Visible;
            if (Hud.IsEditingText) return;

            if (KeyDown(KeyCode.F8) && Session.IsLive) Session.RequestSnapshotBurst();

            // 1-9/0 pick a mission from the current doctrine table, in the same
            // order the panel shows them; letters are the ones printed on the panel.
            if (KeyDown(KeyCode.Alpha1)) Ai.CommanderKeys.Execute(Ai.TaskKind.AaPatrol);
            if (KeyDown(KeyCode.Alpha2)) Ai.CommanderKeys.Execute(Ai.TaskKind.AswPatrol);
            if (KeyDown(KeyCode.Alpha3)) Ai.CommanderKeys.Execute(Ai.TaskKind.AswBarrier);
            if (KeyDown(KeyCode.Alpha4)) Ai.CommanderKeys.Execute(Ai.TaskKind.StrikeSurface);
            if (KeyDown(KeyCode.Alpha5)) Ai.CommanderKeys.Execute(Ai.TaskKind.Intercept);
            if (KeyDown(KeyCode.Alpha6)) Ai.CommanderKeys.Execute(Ai.TaskKind.StrikeLand);
            if (KeyDown(KeyCode.Alpha7)) Ai.CommanderKeys.Execute(Ai.TaskKind.Screen);
            if (KeyDown(KeyCode.Alpha8)) Ai.CommanderKeys.Execute(Ai.TaskKind.Picket);
            if (KeyDown(KeyCode.Alpha9)) Ai.CommanderKeys.Execute(Ai.TaskKind.Escort);
            if (KeyDown(KeyCode.Alpha0)) Ai.CommanderKeys.Execute(Ai.TaskKind.Blockade);
            if (KeyDown(KeyCode.P)) Ai.CommanderKeys.Execute(Ai.TaskKind.Patrol);
            if (KeyDown(KeyCode.N)) Ai.CommanderKeys.Execute(Ai.TaskKind.Recon);
            if (KeyDown(KeyCode.T)) Ai.CommanderKeys.Execute(Ai.TaskKind.Shadow);
            if (KeyDown(KeyCode.C)) Ai.CommanderKeys.Execute(Ai.TaskKind.Hold);
            if (KeyDown(KeyCode.G)) Ai.CommanderKeys.Execute(Ai.TaskKind.Rally);

            // F10: in-process click test (the external SendInput path stopped
            // reaching the game after 0.8.7)
            if (KeyDown(KeyCode.F10))
            {
                var target = new UnityEngine.Vector2(CfgClickX.Value, CfgClickY.Value);
                Ui.ClickInjector.Click(target);
                Hud.Log("[测试] 注入点击 " + target.ToString("F0") + " | " + Ui.ClickInjector.Describe());
            }
            if (KeyDown(KeyCode.V)) Ai.CommanderKeys.Execute(Ai.TaskKind.Evade);
            if (KeyDown(KeyCode.H)) Ai.CommanderKeys.Execute(Ai.TaskKind.Rtb);
            if (KeyDown(KeyCode.L)) Ai.CommanderKeys.ClearSelected();

            if (KeyDown(KeyCode.F7))
            {
                int idx = Mathf.Clamp(CfgDebugMissionIndex.Value, 0, DebugMissions.Length - 1);
                DebugTools.LoadMission(DebugMissions[idx]);
            }
            if (KeyDown(KeyCode.F6)) DebugTools.DumpWorld();
            if (KeyDown(KeyCode.F5)) DebugTools.ResetEpisode();
            if (KeyDown(KeyCode.F4)) DebugTools.SpeedBench();
            if (KeyDown(KeyCode.F3)) DebugTools.CompressionProbe(100f);
            if (KeyDown(KeyCode.F2)) DebugTools.CompressionProbe(300f);
            if (KeyDown(KeyCode.F1)) Training.EpisodeRunner.Start(-1);
        }

        public ConfigEntry<int> CfgDebugMissionIndex;

        public ConfigEntry<string> CfgDoctrine;
        public ConfigEntry<bool> CfgAutoDelegate;

        public Ai.MissionCatalog.Doctrine ResolveDoctrine()
        {
            switch ((CfgDoctrine.Value ?? "Auto").Trim().ToUpperInvariant())
            {
                case "PLA": return Ai.MissionCatalog.Doctrine.Pla;
                case "WARSAWPACT": return Ai.MissionCatalog.Doctrine.WarsawPact;
                case "NATO": return Ai.MissionCatalog.Doctrine.Nato;
                default: return Ai.MissionCatalog.DetectFromPlayerSide();
            }
        }

        public void CycleDoctrine()
        {
            string v = (CfgDoctrine.Value ?? "Auto").Trim().ToUpperInvariant();
            CfgDoctrine.Value = v == "AUTO" ? "PLA"
                : v == "PLA" ? "WarsawPact"
                : v == "WARSAWPACT" ? "NATO"
                : "Auto";
        }

        public bool DoctrineIsAuto => string.Equals((CfgDoctrine.Value ?? "Auto").Trim(), "Auto", StringComparison.OrdinalIgnoreCase);

        private static readonly string[] DebugMissions =
        {
            "Intro/01 Red Sea Breakout 1988.ini",
            "Intro/02 Narvik Counterattack 1985.ini",
            "NATO/Charlies.ini",
        };

        /// <summary>
        /// Honours Session.Role at startup so a test run does not need anyone to click
        /// Host/Connect. Host binds and waits for a guest; Client dials Session.HostIP.
        /// Offline (the default) does nothing, and AutoStart=false disables all of it.
        /// </summary>
        private void TryAutoStart()
        {
            if (_autoStarted) return;

            string role = (CfgRole.Value ?? "").Trim();
            if (!CfgAutoStart.Value || role.Length == 0 || role.Equals("Offline", StringComparison.OrdinalIgnoreCase))
            {
                _autoStarted = true;
                return;
            }
            if (Session.State != SeaPowerTogether.Session.SessionState.Offline) { _autoStarted = true; return; }

            _autoStarted = true;
            if (role.Equals("Host", StringComparison.OrdinalIgnoreCase))
            {
                Session.StartHost(CfgPort.Value);
            }
            else if (role.Equals("Client", StringComparison.OrdinalIgnoreCase))
            {
                // before this, Role=Client + AutoStart did nothing at all: only the host
                // branch existed, so an automated guest was impossible without driving
                // the panel by hand (which needs pixel-accurate synthetic clicks).
                Session.StartClient(CfgHostIP.Value, CfgPort.Value);
            }
        }

        public ConfigEntry<bool> CfgAutoLoadTestMission;
        public ConfigEntry<int> CfgTrainEpisodes;
        public ConfigEntry<float> CfgTrainHorizon;
        public ConfigEntry<float> CfgTrainCompression;
        public ConfigEntry<float> CfgTrainRadius;
        private bool _trainAutoStarted;
        private float _bootClock;
        private bool _testMissionTried;

        /// <summary>
        /// DEV ONLY. Waits for the main menu to finish building its singletons,
        /// then loads the test mission. Removes any need to click through the UI
        /// when two instances are being brought up for a network test.
        /// </summary>
        /// <summary>
        /// Boot-time training start. Waits a few seconds so the singletons the mission
        /// loader touches actually exist, then hands off to the episode runner.
        /// </summary>
        private void TryAutoTrain()
        {
            if (_trainAutoStarted) return;
            if (CfgTrainEpisodes.Value == 0) { _trainAutoStarted = true; return; }
            if (UnityEngine.Time.unscaledTime < 10f) return;

            _trainAutoStarted = true;
            Training.EpisodeRunner.HorizonSeconds = CfgTrainHorizon.Value;
            Training.EpisodeRunner.Compression = CfgTrainCompression.Value;
            Training.EpisodeRunner.RadiusKm = CfgTrainRadius.Value;
            Training.EpisodeRunner.Start(CfgTrainEpisodes.Value);
        }

        private void TryAutoLoadTestMission()
        {
            if (_testMissionTried || !CfgAutoLoadTestMission.Value) return;
            _bootClock += UnityEngine.Time.unscaledDeltaTime;
            if (!_aliveLogged && _bootClock > 8f)
            {
                _aliveLogged = true;
                Log.LogInfo("[Dev] update loop alive after " + _bootClock.ToString("F1") + "s");
            }
            if (_bootClock < 25f) return;
            _testMissionTried = true;
            int idx = Mathf.Clamp(CfgDebugMissionIndex.Value, 0, DebugMissions.Length - 1);
            Log.LogInfo("[Dev] auto-loading test mission " + DebugMissions[idx]);
            try
            {
                DebugTools.LoadMission(DebugMissions[idx]);
            }
            catch (Exception e)
            {
                Log.LogError("[Dev] auto-load failed: " + e);
            }
        }

        private bool _aliveLogged;

        private void OnGUI()
        {
            Hud.Draw();
        }

        private void OnDestroy()
        {
            _harmony?.UnpatchSelf();
            Net?.Dispose();
        }
    }
}