using System.Collections.Generic;
using SeaPower;
using SeaPowerTogether.Ai;

namespace SeaPowerTogether.Ai
{
    /// <summary>
    /// Named task groups / 编组.
    ///
    /// The game selects one unit at a time, so a player cannot lasso 021 and 051
    /// the way a strategy game allows. A group is our substitute: pick units into
    /// it from the panel, then give the group one order. Groups are runtime state
    /// only - they belong to the session, not the save.
    /// </summary>
    public static class TaskGroups
    {
        /// <summary>What the group is for. Auto = inferred from its hulls' capabilities.</summary>
        public enum GroupRole { Auto, Guard, Strike, Cover, Support }

        public sealed class Group
        {
            public string Name;
            public readonly List<int> Members = new List<int>();
            public TaskKind Mission;
            public string MissionLabel = "";
            public GroupRole Role = GroupRole.Auto;
        }

        private static readonly List<Group> Groups = new List<Group>();
        private static int _next = 1;

        public static IReadOnlyList<Group> All => Groups;

        public static Group Create(string name = null)
        {
            var g = new Group { Name = string.IsNullOrEmpty(name) ? "TG-" + (_next++) : name };
            Groups.Add(g);
            return g;
        }

        public static void Remove(Group g)
        {
            if (g != null) Groups.Remove(g);
        }

        public static void AddUnit(Group g, ObjectBase unit)
        {
            if (g == null || unit == null) return;
            if (!g.Members.Contains(unit.UniqueID)) g.Members.Add(unit.UniqueID);
        }

        public static void RemoveUnit(Group g, ObjectBase unit)
        {
            if (g == null || unit == null) return;
            g.Members.Remove(unit.UniqueID);
        }

        public static bool Contains(Group g, ObjectBase unit)
        {
            return g != null && unit != null && g.Members.Contains(unit.UniqueID);
        }

        /// <summary>
        /// Infer a role from what the group is made of. A group of AAW escorts covers,
        /// a group of ASW hulls hunts submarines, everything else strikes. The player
        /// can override it on the group row; this is only the default.
        /// </summary>
        public static GroupRole InferRole(Group g)
        {
            var units = Resolve(g);
            if (units.Count == 0) return GroupRole.Auto;

            int cover = 0, support = 0, strike = 0;
            foreach (var u in units)
            {
                if (AiCommander.IsSuitable(TaskKind.AaPatrol, u)) cover++;
                if (AiCommander.IsSuitable(TaskKind.AswPatrol, u)) support++;
                if (AiCommander.IsSuitable(TaskKind.StrikeSurface, u)) strike++;
            }

            if (cover > 0 && cover >= strike) return GroupRole.Cover;
            if (support > 0 && support >= strike) return GroupRole.Support;
            return GroupRole.Strike;
        }

        public static GroupRole EffectiveRole(Group g)
        {
            if (g == null) return GroupRole.Strike;
            return g.Role == GroupRole.Auto ? InferRole(g) : g.Role;
        }

        public static string RoleName(GroupRole r)
        {
            switch (r)
            {
                case GroupRole.Guard: return "守备";
                case GroupRole.Strike: return "突击";
                case GroupRole.Cover: return "掩护";
                case GroupRole.Support: return "支援";
                default: return "自动";
            }
        }

        /// <summary>Live units of the group, dead ids dropped.</summary>
        public static List<ObjectBase> Resolve(Group g)
        {
            var list = new List<ObjectBase>();
            if (g == null) return list;
            var tf = Globals._playerTaskforce;
            if (tf?.TaskforceObjects == null) return list;

            var alive = new HashSet<int>();
            foreach (var u in tf.TaskforceObjects)
            {
                if (u == null || u.IsDestroyed) continue;
                alive.Add(u.UniqueID);
                if (g.Members.Contains(u.UniqueID)) list.Add(u);
            }
            // prune ids that left the world so the group does not grow stale
            g.Members.RemoveAll(id => !alive.Contains(id));
            return list;
        }

        public static string Describe(Group g)
        {
            if (g == null) return "";
            int n = Resolve(g).Count;
            return g.Name + " (" + n + ")";
        }
    }
}
