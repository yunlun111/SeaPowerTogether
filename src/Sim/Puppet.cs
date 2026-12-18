using HarmonyLib;
using SeaPower;
using SeaPowerTogether.Sim;

namespace SeaPowerTogether.Sim
{
    /// <summary>
    /// Guest-side freeze. The host owns every simulated fact, so the guest's
    /// copies of the world are puppets: their update loops are muted, and every
    /// order the guest's own UI tries to issue is rerouted upstream instead of
    /// being applied locally.
    ///
    /// Frozen is armed once the guest's scene has loaded and the first snapshot
    /// has arrived, never before: the load itself needs the game's normal
    /// initialisation to run.
    /// </summary>
    public static class Puppet
    {
        public static bool Frozen;

        public static bool ShouldFreeze =>
            Frozen && !CommandApplier.ApplyingFromNetwork && Plugin.Instance != null && !Plugin.Instance.Net.IsHost;

        public static void AdoptGuestWorld()
        {
            if (Plugin.Instance == null || Plugin.Instance.Net.IsHost) return;
            Frozen = true;
            Plugin.Log.LogInfo("[Puppet] guest world frozen - host owns the simulation");
        }

        public static void Release()
        {
            Frozen = false;
        }
    }

    [HarmonyPatch(typeof(ObjectBase), nameof(ObjectBase.OnLazyUpdate))]
    internal static class Patch_ObjectBase_OnLazyUpdate
    {
        private static bool Prefix() => !Puppet.ShouldFreeze;
    }

    [HarmonyPatch(typeof(ObjectBase), nameof(ObjectBase.OnFixedUpdate))]
    internal static class Patch_ObjectBase_OnFixedUpdate
    {
        private static bool Prefix() => !Puppet.ShouldFreeze;
    }

    [HarmonyPatch(typeof(ObjectBase), nameof(ObjectBase.OnUpdateEveryFrame))]
    internal static class Patch_ObjectBase_OnUpdateEveryFrame
    {
        private static bool Prefix() => !Puppet.ShouldFreeze;
    }

    [HarmonyPatch(typeof(ObjectBase), "setWaypointTask")]
    internal static class Patch_ObjectBase_setWaypointTask
    {
        private static bool Prefix(ObjectBase __instance, GeoPosition __0)
        {
            if (!Puppet.ShouldFreeze) return true;
            CommandApplier.SendMove(__instance, __0);
            return false;
        }
    }

    [HarmonyPatch(typeof(ObjectBase), nameof(ObjectBase.AddEngageTask))]
    internal static class Patch_ObjectBase_AddEngageTask
    {
        private static bool Prefix(ObjectBase __instance, EngageTask __0)
        {
            if (!Puppet.ShouldFreeze) return true;
            if (__0 == null) return false;
            CommandApplier.SendAttack(__instance, __0._targetObject, __0._ammoId, __0._shotsToFire);
            return false;
        }
    }

    [HarmonyPatch(typeof(ObjectBase), nameof(ObjectBase.setTelegraph))]
    internal static class Patch_ObjectBase_setTelegraph
    {
        private static bool Prefix(ObjectBase __instance, int __0)
        {
            if (!Puppet.ShouldFreeze) return true;
            CommandApplier.SendSpeed(__instance, __0);
            return false;
        }
    }
}
