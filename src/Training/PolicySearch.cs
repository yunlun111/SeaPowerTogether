using System;
using System.IO;
using System.Text;
using BepInEx;

namespace SeaPowerTogether.Training
{
    /// <summary>
    /// Random-search policy improvement over the delegated tasking radii.
    ///
    /// The full RL route (state -> action network) needs a dataset and a trainer that do
    /// not exist yet, but an episode loop already does, and it can produce ~8600 scored
    /// episodes a day. Random search over a handful of continuous knobs is the cheapest
    /// honest thing that can still learn something real in that budget: it needs no
    /// feature engineering, no baseline policy network, and every improvement it reports
    /// is measured inside the actual game against the actual built-in AI.
    ///
    /// The knobs are the tasking radii the delegate commander is given. They are ordered
    /// (aawR, aswR, patrolR, escortR) and clamped to ranges that keep the tasking sane.
    /// Exploration is 15% of each range around the current best, so the search narrows
    /// by itself as it finds good regions.
    /// </summary>
    public static class PolicySearch
    {
        public static readonly string[] Names = { "aawR", "aswR", "patrolR", "escortR" };

        private static readonly double[] Min = { 20, 8, 5, 2 };
        private static readonly double[] Max = { 90, 45, 45, 6 };

        private static double[] _best = { 40, 15, 10, 3 };
        private static double _bestScore = double.NegativeInfinity;
        private static int _trials;

        private static readonly Random Rng = new Random(987654321);

        public static double[] Current;
        public static int Trials => _trials;
        public static double BestScore => _bestScore;
        public static double[] Best => (double[])_best.Clone();

        public static string Describe(double[] p)
        {
            if (p == null) return "<none>";
            var sb = new StringBuilder();
            for (int i = 0; i < p.Length && i < Names.Length; i++)
            {
                if (i > 0) sb.Append(' ');
                sb.Append(Names[i]).Append('=').Append(p[i].ToString("F1"));
            }
            return sb.ToString();
        }

        /// <summary>Parameters for the next episode: broad random at first, then a narrowed perturbation of the best.</summary>
        public static double[] Sample()
        {
            _trials++;
            var p = new double[Names.Length];

            if (_trials <= 12)
            {
                for (int i = 0; i < p.Length; i++) p[i] = Min[i] + Rng.NextDouble() * (Max[i] - Min[i]);
            }
            else
            {
                for (int i = 0; i < p.Length; i++)
                {
                    double span = (Max[i] - Min[i]) * 0.15;
                    p[i] = Clamp(_best[i] + (Rng.NextDouble() * 2.0 - 1.0) * span, Min[i], Max[i]);
                }
            }

            Current = p;
            return p;
        }

        /// <summary>Record one episode's score. Returns true when the best improved (and persists it).</summary>
        public static bool Report(double score)
        {
            if (Current == null || score <= _bestScore) return false;

            _best = (double[])Current.Clone();
            _bestScore = score;
            Plugin.Log.LogInfo("[Policy] new best " + score.ToString("F2") + " after " + _trials
                + " trials: " + Describe(_best));
            Persist();
            return true;
        }

        private static void Persist()
        {
            try
            {
                string path = Path.Combine(Paths.ConfigPath, "spt-policy.txt");
                var sb = new StringBuilder();
                sb.AppendLine("# best delegated-tasking radii found by random search in-game");
                sb.AppendLine("score=" + _bestScore.ToString("F4"));
                sb.AppendLine("trials=" + _trials);
                for (int i = 0; i < _best.Length && i < Names.Length; i++)
                    sb.AppendLine(Names[i] + "=" + _best[i].ToString("F2"));
                File.WriteAllText(path, sb.ToString());
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("[Policy] could not persist: " + e.Message);
            }
        }

        public static void LoadIfPresent()
        {
            try
            {
                string path = Path.Combine(Paths.ConfigPath, "spt-policy.txt");
                if (!File.Exists(path)) return;

                foreach (string line in File.ReadAllLines(path))
                {
                    foreach (string name in Names)
                    {
                        if (!line.StartsWith(name + "=", StringComparison.Ordinal)) continue;
                        if (double.TryParse(line.Substring(name.Length + 1), out double v))
                            _best[Array.IndexOf(Names, name)] = v;
                    }
                }
                Plugin.Log.LogInfo("[Policy] loaded previous best: " + Describe(_best));
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("[Policy] could not load: " + e.Message);
            }
        }

        private static double Clamp(double v, double lo, double hi) => v < lo ? lo : (v > hi ? hi : v);
    }
}
