using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace Broadside
{
    /// <summary>
    /// The "spyglass" optical view (optical_views/spyglass.ini of the age-of-sail ships): instead of the modern binocular
    /// mask the view through an old telescope - one round field with a soft edge and the brass of the draw tube. The ini
    /// names the periscope overlay (a round field, the fallback without this plugin); while the current profile is
    /// "spyglass" the overlay texture handed to the HUD is replaced by one drawn here.
    /// </summary>
    internal static class Spyglass
    {
        static FieldInfo _profF; static PropertyInfo _idP;
        static bool _active;
        static Noesis.TextureSource _tex; static int _w, _h;

        public static void Install(Harmony h)
        {
            try
            {
                var cm = AccessTools.TypeByName("SeaPower.CameraManager");
                var vm = AccessTools.TypeByName("SeapowerUI.ViewModels.MainGameViewModel");
                _profF = AccessTools.Field(cm, "_currentOpticalViewProfile");
                _idP = AccessTools.Property(AccessTools.TypeByName("SeaPower.OpticalViewProfile"), "Id");
                h.Patch(AccessTools.PropertyGetter(cm, "OpticalViewOverlayTexturePath"), postfix: new HarmonyMethod(typeof(Spyglass), nameof(PathPost)));
                h.Patch(AccessTools.PropertyGetter(vm, "OpticalViewOverlayTexture"), postfix: new HarmonyMethod(typeof(Spyglass), nameof(TexPost)));
                Plugin.Log("spyglass: optical overlay patched");
            }
            catch (Exception e) { Plugin.Log("spyglass: " + e.Message); }
        }

        internal static bool IsSpyglass(string id) => id != null && id.IndexOf("spyglass", StringComparison.OrdinalIgnoreCase) >= 0;

        static void PathPost(object __instance)
        {
            try
            {
                var p = _profF?.GetValue(__instance);
                string id = p != null ? _idP?.GetValue(p) as string : null;
                _active = id != null && IsSpyglass(id);
            }
            catch { _active = false; }
        }

        static void TexPost(ref Noesis.TextureSource __result)
        {
            if (!_active) return;
            try { var t = Texture(); if (t != null) __result = t; } catch (Exception e) { Plugin.Log("spyglass texture: " + e.Message); _active = false; }
        }

        /// <summary>Drawn for the screen's shape, so the field stays round: black outside, the brass rim, a darkening edge.</summary>
        static Noesis.TextureSource Texture()
        {
            int H = 1080, W = Mathf.Clamp(Mathf.RoundToInt(H * (float)Screen.width / Mathf.Max(1, Screen.height)), 1080, 2600);
            if (_tex != null && W == _w) return _tex;
            var tx = new Texture2D(W, H, TextureFormat.RGBA32, false); tx.wrapMode = TextureWrapMode.Clamp;
            var px = new Color32[W * H];
            float cx = W * 0.5f, cy = H * 0.5f, R = H * 0.455f;
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                {
                    float d = Mathf.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy)) / R;   // 1 = edge of the field
                    Color c;
                    if (d < 0.86f) c = new Color(0, 0, 0, 0);
                    else if (d < 1.0f)                                                     // the lens' darkening edge, a faint warm cast
                    {
                        float t = Mathf.InverseLerp(0.86f, 1.0f, d); t = t * t;
                        c = new Color(0.06f, 0.04f, 0.015f, 0.85f * t);
                    }
                    else if (d < 1.035f)                                                   // the brass of the draw tube, catching light at the top
                    {
                        float a = Mathf.Atan2(y - cy, x - cx); float lit = 0.55f + 0.45f * Mathf.Max(0f, Mathf.Sin(a));
                        float r = Mathf.InverseLerp(1.0f, 1.035f, d); float band = 1f - Mathf.Abs(r - 0.5f) * 1.6f;
                        c = new Color(0.42f * lit * band + 0.03f, 0.30f * lit * band + 0.02f, 0.10f * lit * band, 1f);
                    }
                    else c = new Color(0.01f, 0.01f, 0.01f, 1f);
                    px[y * W + x] = c;
                }
            tx.SetPixels32(px); tx.Apply(false, true);
            _tex = new Noesis.TextureSource(tx); _w = W; _h = H;
            return _tex;
        }
    }
}
