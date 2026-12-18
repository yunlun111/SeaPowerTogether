using HarmonyLib;
using UnityEngine;

namespace SeaPowerTogether.Sim
{
    /// <summary>
    /// Keeps the game from reacting to the mouse while the pointer is over the
    /// command window.
    ///
    /// The panel is drawn in IMGUI, which the game's UI never sees, so a drag on
    /// our title bar also reached the map and panned the camera. Intercepting the
    /// legacy Input button getters is the narrowest hook that stops it: position
    /// stays live (so the map still follows the cursor if the game wants that),
    /// only the button state is masked.
    ///
    /// <see cref="Bypass"/> exists because our own hit testing also reads Input -
    /// the mask must not apply to the overlay itself.
    /// </summary>
    public static class InputBlock
    {
        /// <summary>Set while the overlay is reading the mouse itself.</summary>
        public static bool Bypass;

        /// <summary>Set by the HUD every frame: is the pointer over the window?</summary>
        public static bool PointerOnPanel;

        public static bool Masked => !Bypass && PointerOnPanel;
    }

    [HarmonyPatch(typeof(UnityEngine.Input), nameof(UnityEngine.Input.GetMouseButton))]
    internal static class Patch_Input_GetMouseButton
    {
        private static bool Prefix(int button, ref bool __result)
        {
            if (button != 0 || !InputBlock.Masked) return true;
            __result = false;
            return false;
        }
    }

    [HarmonyPatch(typeof(UnityEngine.Input), nameof(UnityEngine.Input.GetMouseButtonDown))]
    internal static class Patch_Input_GetMouseButtonDown
    {
        private static bool Prefix(int button, ref bool __result)
        {
            if (button != 0 || !InputBlock.Masked) return true;
            __result = false;
            return false;
        }
    }

    [HarmonyPatch(typeof(UnityEngine.Input), nameof(UnityEngine.Input.GetMouseButtonUp))]
    internal static class Patch_Input_GetMouseButtonUp
    {
        private static bool Prefix(int button, ref bool __result)
        {
            if (button != 0 || !InputBlock.Masked) return true;
            __result = false;
            return false;
        }
    }
}
