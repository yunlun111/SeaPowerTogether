using SeaPower;

namespace SeaPowerTogether.Ai
{
    /// <summary>
    /// The picture the adjutant reasons from / 态势评估.
    ///
    /// One evaluation per phase decision, modelled on the observe-orient half of the
    /// OODA loop: count what is out there, weigh what it can do to us, and turn that
    /// into a single threat number. The decision layer then only has to compare that
    /// number against thresholds instead of re-deriving the situation from raw units
    /// every tick.
    /// </summary>
    public static class Situation
    {
        public sealed class Picture
        {
            public int Own;
            public int Contacts;
            public int OwnHurt;
            public float AverageDamage;
            public float Threat;        // 0..1
            public string Summary = "";

            public bool Outgunned => Contacts > Own && Own > 0;
            public bool Battered => OwnHurt > 0 && OwnHurt * 2 >= Own;
        }

        public static Picture Evaluate()
        {
            var p = new Picture();

            var tf = Globals._playerTaskforce;
            if (tf?.TaskforceObjects != null)
            {
                float dmg = 0f;
                foreach (var u in tf.TaskforceObjects)
                {
                    if (u == null || u.IsDestroyed) continue;
                    p.Own++;
                    dmg += u._overallDamage;
                    if (u._overallDamage >= 35f) p.OwnHurt++;
                }
                if (p.Own > 0) p.AverageDamage = dmg / p.Own;
            }

            try
            {
                var pt = tf?.PlottingTable;
                if (pt?.LocalVehicles != null)
                {
                    foreach (var kv in pt.LocalVehicles)
                    {
                        var ob = kv.Key;
                        if (ob == null || ob.IsDestroyed) continue;
                        if (ob._taskforce == null || ob._taskforce.Side != Taskforce.TfType.Enemy) continue;
                        p.Contacts++;
                    }
                }
            }
            catch { }

            // Threat = how badly the enemy outnumbers us + how much hurt we carry.
            // Deliberately simple and auditable: the player can read the same two
            // numbers on the panel and see why the adjutant chose to fight or leave.
            float ratio = p.Own > 0 ? (float)p.Contacts / p.Own : 1f;
            p.Threat = UnityEngine.Mathf.Clamp01(ratio * 0.6f + p.AverageDamage / 100f);

            p.Summary = "我 " + p.Own + " · 敌 " + p.Contacts + " · 损 " + p.AverageDamage.ToString("0") + "%";
            return p;
        }
    }
}
