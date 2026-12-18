using SeaPower;
using UnityEngine;

namespace SeaPowerTogether.Ui
{
    /// <summary>
    /// Turns a screen click into a chart position. Used by the two-step mission
    /// flow: pick a mission, then click the water (or the contact) it applies to,
    /// the way a staff would name a station rather than inherit one.
    /// </summary>
    public static class GeoPick
    {
        public static bool TryPick(Vector2 screenPos, out GeoPosition geo)
        {
            geo = default;
            var cam = PickCamera();
            if (cam == null) return false;

            Ray ray = cam.ScreenPointToRay(new Vector3(screenPos.x, screenPos.y, 0f));
            // sea level in Unity world space: the whole theatre sits around y=0
            float t = -ray.origin.y / ray.direction.y;
            if (t <= 0f || float.IsNaN(t) || float.IsInfinity(t)) return false;

            Vector3 world = ray.origin + ray.direction * t;
            geo = Utils.worldPositionFromUnityToLongLat(world, Globals._currentCenterTile);
            return !geo.IsInvalid();
        }

        private static Camera PickCamera()
        {
            var main = Camera.main;
            if (main != null) return main;

            Camera best = null;
            foreach (var c in Camera.allCameras)
            {
                if (c == null || !c.isActiveAndEnabled) continue;
                if (best == null || c.depth > best.depth) best = c;
            }
            return best;
        }
    }
}
