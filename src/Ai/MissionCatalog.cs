using System.Collections.Generic;

namespace SeaPowerTogether.Ai
{
    /// <summary>
    /// Mission vocabulary. The behaviour is the same set of manoeuvres in every
    /// doctrine; only the staff language changes. Defaults to the PLA/PLAN set
    /// because that is the side this build is usually played on, with the Warsaw
    /// Pact and NATO sets one click away.
    ///
    /// Categories follow the Soviet/PLAN operational grouping - air defence,
    /// anti-submarine, anti-surface, land attack, screening and blockade,
    /// reconnaissance, manoeuvre and support - rather than the Western
    /// mission-type list, because the same grouping is what the 1960s-80s
    /// Warsaw Pact and PLAN staffs actually used.
    /// </summary>
    public static class MissionCatalog
    {
        public enum Doctrine
        {
            Pla,          // 中国人民解放军海军
            WarsawPact,   // ВМФ СССР / ОВД
            Nato,         // NATO
        }

        public enum Category
        {
            AirDefence,      // 防空 / ПВО / AAW
            AntiSubmarine,   // 反潜 / ПЛО / ASW
            AntiSurface,     // 反舰 / ПКО / ASUW
            LandAttack,      // 对陆 / Удар по берегу
            ScreenBlockade,  // 警戒封锁 / Охранение и блокада
            Recon,           // 侦察跟踪 / Разведка
            Manoeuvre,       // 机动保障 / Манёвр
        }

        public sealed class Mission
        {
            public TaskKind Kind;
            public Category Category;
            public string Pla;
            public string Warsaw;
            public string Nato;
            public string DescriptionPla;
            public char Hotkey;
        }

        public static readonly Mission[] All =
        {
            // 防空
            new Mission { Kind = TaskKind.AaPatrol, Category = Category.AirDefence,
                Pla = "防空巡逻", Warsaw = "Патруль ПВО", Nato = "AAW Patrol", Hotkey = '1',
                DescriptionPla = "在指定空域巡逻，拦截进入的空中目标" },
            // 反潜
            new Mission { Kind = TaskKind.AswPatrol, Category = Category.AntiSubmarine,
                Pla = "反潜巡逻", Warsaw = "Поиск ПЛ", Nato = "ASW Patrol", Hotkey = '2',
                DescriptionPla = "在区域内搜索并攻击潜艇" },
            new Mission { Kind = TaskKind.AswBarrier, Category = Category.AntiSubmarine,
                Pla = "反潜警戒线", Warsaw = "Рубеж ПЛО", Nato = "ASW Barrier", Hotkey = '3',
                DescriptionPla = "沿一条线往返巡逻，阻止潜艇通过" },
            // 反舰
            new Mission { Kind = TaskKind.StrikeSurface, Category = Category.AntiSurface,
                Pla = "反舰突击", Warsaw = "Удар по кораблям", Nato = "ASUW Strike", Hotkey = '4',
                DescriptionPla = "向最近的敌方水面目标接近并突击" },
            new Mission { Kind = TaskKind.Intercept, Category = Category.AntiSurface,
                Pla = "拦截", Warsaw = "Перехват", Nato = "Intercept", Hotkey = '5',
                DescriptionPla = "高速接近并拦截目标" },
            // 对陆
            new Mission { Kind = TaskKind.StrikeLand, Category = Category.LandAttack,
                Pla = "对陆攻击", Warsaw = "Удар по берегу", Nato = "Land Strike", Hotkey = '6',
                DescriptionPla = "向陆地目标接近并实施打击" },
            // 警戒封锁
            new Mission { Kind = TaskKind.Screen, Category = Category.ScreenBlockade,
                Pla = "编队警戒", Warsaw = "Охранение", Nato = "Screen", Hotkey = '7',
                DescriptionPla = "围绕被掩护舰艇环形展开警戒" },
            new Mission { Kind = TaskKind.Picket, Category = Category.ScreenBlockade,
                Pla = "前出警戒", Warsaw = "Дозор", Nato = "Picket", Hotkey = '8',
                DescriptionPla = "前出至编队前方占领雷达哨位" },
            new Mission { Kind = TaskKind.Escort, Category = Category.ScreenBlockade,
                Pla = "伴随护航", Warsaw = "Сопровождение", Nato = "Escort", Hotkey = '9',
                DescriptionPla = "伴随并掩护指定舰艇" },
            new Mission { Kind = TaskKind.Blockade, Category = Category.ScreenBlockade,
                Pla = "海上封锁", Warsaw = "Блокада", Nato = "Blockade", Hotkey = '0',
                DescriptionPla = "在指定海域来回巡逻，封锁航道" },
            // 侦察跟踪
            new Mission { Kind = TaskKind.Recon, Category = Category.Recon,
                Pla = "区域侦察", Warsaw = "Разведка", Nato = "Recon", Hotkey = 'N',
                DescriptionPla = "在区域内搜索目标" },
            new Mission { Kind = TaskKind.Shadow, Category = Category.Recon,
                Pla = "跟踪监视", Warsaw = "Слежение", Nato = "Shadow", Hotkey = 'T',
                DescriptionPla = "保持距离跟踪接触目标，不主动交战" },
            // 机动保障
            new Mission { Kind = TaskKind.Patrol, Category = Category.Manoeuvre,
                Pla = "区域巡逻", Warsaw = "Боевое патрулирование", Nato = "Area Patrol", Hotkey = 'P',
                DescriptionPla = "在指定海域巡逻待机" },
            new Mission { Kind = TaskKind.Rally, Category = Category.Manoeuvre,
                Pla = "会合", Warsaw = "Сбор", Nato = "Rally", Hotkey = 'G',
                DescriptionPla = "向编队其余单位靠拢集结" },
            new Mission { Kind = TaskKind.Hold, Category = Category.Manoeuvre,
                Pla = "待机", Warsaw = "Район ожидания", Nato = "Hold", Hotkey = 'C',
                DescriptionPla = "原地待机，保持阵位" },
            new Mission { Kind = TaskKind.Evade, Category = Category.Manoeuvre,
                Pla = "脱离", Warsaw = "Выход из боя", Nato = "Disengage", Hotkey = 'V',
                DescriptionPla = "远离最近威胁，全速脱离" },
            new Mission { Kind = TaskKind.Rtb, Category = Category.Manoeuvre,
                Pla = "返航", Warsaw = "Возвращение на базу", Nato = "RTB", Hotkey = 'H',
                DescriptionPla = "返回母港/基地" },
        };

        public static readonly Category[] Categories =
        {
            Category.AirDefence,
            Category.AntiSubmarine,
            Category.AntiSurface,
            Category.LandAttack,
            Category.ScreenBlockade,
            Category.Recon,
            Category.Manoeuvre,
        };

        public static string CategoryName(Category c, Doctrine d)
        {
            switch (c)
            {
                case Category.AirDefence: return d == Doctrine.WarsawPact ? "ПВО 防空" : d == Doctrine.Nato ? "Air Defence" : "防空";
                case Category.AntiSubmarine: return d == Doctrine.WarsawPact ? "ПЛО 反潜" : d == Doctrine.Nato ? "Anti-Submarine" : "反潜";
                case Category.AntiSurface: return d == Doctrine.WarsawPact ? "ПКО 反舰" : d == Doctrine.Nato ? "Anti-Surface" : "反舰";
                case Category.LandAttack: return d == Doctrine.WarsawPact ? "Удар по берегу 对陆" : d == Doctrine.Nato ? "Land Attack" : "对陆";
                case Category.ScreenBlockade: return d == Doctrine.WarsawPact ? "Охранение 警戒封锁" : d == Doctrine.Nato ? "Screen & Blockade" : "警戒封锁";
                case Category.Recon: return d == Doctrine.WarsawPact ? "Разведка 侦察" : d == Doctrine.Nato ? "Reconnaissance" : "侦察";
                default: return d == Doctrine.WarsawPact ? "Манёвр 机动" : d == Doctrine.Nato ? "Manoeuvre" : "机动保障";
            }
        }

        public static string Name(Mission m, Doctrine d)
        {
            switch (d)
            {
                case Doctrine.WarsawPact: return m.Warsaw;
                case Doctrine.Nato: return m.Nato;
                default: return m.Pla;
            }
        }

        public static string Description(Mission m, Doctrine d)
        {
            if (d == Doctrine.Pla) return m.DescriptionPla;
            return d == Doctrine.WarsawPact ? m.Warsaw : m.Nato;
        }

        public static List<Mission> InCategory(Category c)
        {
            var list = new List<Mission>();
            foreach (var m in All) if (m.Category == c) list.Add(m);
            return list;
        }


        /// <summary>
        /// Pick the staff language from the side the player is commanding.
        /// Mission files label sides either by doctrine ("NATO"/"WP"), by colour
        /// ("Blue"/"Red") or by nation ("USA"/"Soviet"); all three spellings end
        /// up here. Unknown labels default to the PLAN set, which is the side a
        /// Chinese-language player is most often on.
        /// </summary>
        public static Doctrine DetectFromPlayerSide()
        {
            string nation = "";
            try
            {
                var tf = SeaPower.Globals._playerTaskforce;
                if (tf != null) nation = (tf.Nation ?? "").Trim();
            }
            catch { }

            if (Matches(nation, "NATO", "BLUE", "USA", "USN", "USAF", "UK", "RN", "FRANCE", "GERMANY",
                "CANADA", "NORWAY", "DENMARK", "NETHERLANDS", "BELGIUM", "ITALY", "SPAIN", "PORTUGAL",
                "TURKEY", "GREECE", "JAPAN", "JMSDF", "AUSTRALIA", "SOUTH KOREA", "ROK"))
                return Doctrine.Nato;

            if (Matches(nation, "WP", "WARSAW", "SOVIET", "USSR", "RUSSIA", "RED", "POLAND", "EAST GERMANY",
                "CZECHOSLOVAKIA", "HUNGARY", "ROMANIA", "BULGARIA", "VMF"))
                return Doctrine.WarsawPact;

            if (Matches(nation, "CHINA", "PRC", "PLAN", "PLAAF", "CHN"))
                return Doctrine.Pla;

            return Doctrine.Pla;
        }

        private static bool Matches(string value, params string[] candidates)
        {
            if (string.IsNullOrEmpty(value)) return false;
            string v = value.Trim().ToUpperInvariant();
            foreach (var c in candidates)
            {
                if (v == c || v.Contains(c)) return true;
            }
            return false;
        }
        public static string DoctrineName(Doctrine d)
        {
            switch (d)
            {
                case Doctrine.WarsawPact: return "华约";
                case Doctrine.Nato: return "北约";
                default: return "解放军";
            }
        }
    }
}
