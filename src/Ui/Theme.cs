using System;
using SeaPower;
using UnityEngine;
using SeaPowerTogether.Ai;

namespace SeaPowerTogether.Ui
{
    /// <summary>
    /// Cold-war command-centre look / 冷战指挥中心风格.
    ///
    /// The game is set in 1980s naval combat, so the overlay is dressed as the
    /// terminal an officer would actually be looking at: monospaced type, bracket
    /// headers, phosphor/amber ink, a status lamp, and a ZULU clock. Every ship
    /// symbol follows the shape language of military map symbology (diamond for
    /// surface, triangle for subsurface/air).
    /// </summary>
    public static class Theme
    {
        private static Color Hex(int rgb) => new Color(((rgb >> 16) & 0xFF) / 255f, ((rgb >> 8) & 0xFF) / 255f, (rgb & 0xFF) / 255f, 1f);

        public struct Palette
        {
            public Color Background;
            public Color Panel;
            public Color Accent;
            public Color AccentDim;
            public Color Text;
            public Color Muted;
            public Color Button;
            public Color ButtonHot;
            public Color Lamp;        // status lamp
            public Color Warn;
        }

        private static Font _mono;
        private static bool _monoFailed;

        /// <summary>Monospaced face with a CJK fallback so Chinese labels still render.</summary>
        public static Font Mono
        {
            get
            {
                if (_mono != null || _monoFailed) return _mono;
                try
                {
                    _mono = Font.CreateDynamicFontFromOSFont(
                        new[] { "Microsoft YaHei UI", "Microsoft YaHei", "SimHei", "Segoe UI", "Consolas" }, 14);
                }
                catch { _monoFailed = true; }
                if (_mono == null) _monoFailed = true;
                return _mono;
            }
        }

        public static Palette For(MissionCatalog.Doctrine d)
        {
            switch (d)
            {
                case MissionCatalog.Doctrine.WarsawPact:
                    return new Palette
                    {
                        // iron grey hull with rust-red trim, amber CRT
                        Background = new Color(0.05f, 0.05f, 0.05f, 0.94f),
                        Panel = new Color(0.09f, 0.08f, 0.07f, 0.96f),
                        Accent = Hex(0xB0301C),                            // rust red
                        AccentDim = Hex(0x4A1A12),
                        Text = Hex(0xC0C0C0),                              // game UI body text
                        Muted = Hex(0x808080),
                        Button = Hex(0x1C1812),
                        ButtonHot = Hex(0x3A2E1A),
                        Lamp = Hex(0xFDC689),
                        Warn = Hex(0xFF4A30),
                    };
                case MissionCatalog.Doctrine.Nato:
                    return new Palette
                    {
                        // P1 phosphor green on black: #33FF66 / #66FF66 vintage CRT
                        Background = new Color(0.01f, 0.04f, 0.03f, 0.94f),
                        Panel = new Color(0.02f, 0.07f, 0.05f, 0.96f),
                        Accent = Hex(0x33FF66),
                        AccentDim = Hex(0x1A6633),
                        Text = Hex(0xC0C0C0),                              // game UI body text
                        Muted = Hex(0x808080),
                        Button = Hex(0x0A2418),
                        ButtonHot = Hex(0x14502F),
                        Lamp = Hex(0xFDC689),
                        Warn = Hex(0xFF4A3A),
                    };
                default: // PLAN
                    return new Palette
                    {
                        // amber phosphor (#FFB000) over dark red panel paint
                        Background = new Color(0.06f, 0.02f, 0.02f, 0.94f),
                        Panel = new Color(0.10f, 0.03f, 0.03f, 0.96f),
                        Accent = Hex(0xD01A18),                            // PLA red
                        AccentDim = Hex(0x66140F),
                        Text = Hex(0xC0C0C0),                              // game UI body text
                        Muted = Hex(0x808080),
                        Button = Hex(0x2A0E0A),
                        ButtonHot = Hex(0x551810),
                        Lamp = Hex(0xFDC689),                              // game highlight (contextmenu.ini)
                        Warn = Hex(0xFF3B30),
                    };
            }
        }

        // ── terminal furniture ──────────────────────────────────────────────

        public static string Header(string text) => "┌─ " + text + " ────";

        public static string Rule(int width = 30) => new string('─', Mathf.Max(4, width));

        public static string Lamp(bool online) => online ? "●" : "○";

        /// <summary>DTG-style clock: day + hour + minute + Z, e.g. 211600Z.</summary>
        public static string Dtg()
        {
            try
            {
                var e = Singleton<SeaPower.Environment>.InstanceExists(false) ? Singleton<SeaPower.Environment>.Instance : null;
                if (e == null) return DateTime.UtcNow.ToString("ddHHmm") + "Z";
                return e.Day.ToString("00") + e.Hour.ToString("00") + e.Minutes.ToString("00") + "Z";
            }
            catch { return DateTime.UtcNow.ToString("ddHHmm") + "Z"; }
        }

        public static string UnitGlyph(ObjectBase unit)
        {
            if (unit == null) return "?";
            switch (unit._type)
            {
                case ObjectBase.ObjectType.Vessel: return "◆";
                case ObjectBase.ObjectType.Submarine: return "▲";
                case ObjectBase.ObjectType.Aircraft: return "△";
                case ObjectBase.ObjectType.Helicopter: return "✚";
                case ObjectBase.ObjectType.LandUnit: return "▣";
                default: return "◇";
            }
        }

        public static string MissionGlyph(TaskKind kind)
        {
            switch (kind)
            {
                case TaskKind.AaPatrol: return "◉";
                case TaskKind.AswPatrol: return "≈";
                case TaskKind.AswBarrier: return "≡";
                case TaskKind.StrikeSurface: return "➤";
                case TaskKind.Intercept: return "➤";
                case TaskKind.StrikeLand: return "⌂";
                case TaskKind.Screen: return "◎";
                case TaskKind.Picket: return "◇";
                case TaskKind.Escort: return "⇢";
                case TaskKind.Blockade: return "▭";
                case TaskKind.Recon: return "◌";
                case TaskKind.Shadow: return "◍";
                case TaskKind.Patrol: return "○";
                case TaskKind.Hold: return "▪";
                case TaskKind.Evade: return "↩";
                case TaskKind.Rtb: return "⌂";
                default: return "·";
            }
        }
    }
}
