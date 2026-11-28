using System.Collections;
using UnityEngine;

namespace GeosPerformance
{
    /// <summary>
    /// Renders the main camera into a smaller texture and stretches it to the screen before the UI camera draws, so the
    /// world costs fewer pixels while the UI stays at the screen's resolution. The texture is the camera's target only
    /// while it renders, so screen-space math in game code still sees the screen.
    /// </summary>
    internal static class RenderScale
    {
        public static float Scale = 1f;

        private static RenderTexture? _target;
        private static Camera? _swapped;

        public static void Install(MonoBehaviour host)
        {
            Camera.onPreCull += OnPreCull;
            host.StartCoroutine(EndOfFrame());
        }

        public static void Uninstall()
        {
            Camera.onPreCull -= OnPreCull;
            Restore();
            if (_target != null)
            {
                _target.Release();
                Object.Destroy(_target);
                _target = null;
            }
        }

        private static void OnPreCull(Camera cam)
        {
            if (_swapped is not null)
            {
                // Cameras drawn to the screen after the main camera draw over the world, so the world goes first.
                if (cam.targetTexture == null && cam.depth > _swapped.depth) Restore();
                return;
            }
            // The game renders the main camera into its own texture for screenshots and save thumbnails.
            if (Scale >= 1f || cam != GameCamera.main || cam.targetTexture != null) return;
            int w = Mathf.Max(1, Mathf.RoundToInt(Screen.width * Scale));
            int h = Mathf.Max(1, Mathf.RoundToInt(Screen.height * Scale));
            if (_target == null || _target.width != w || _target.height != h)
            {
                if (_target != null)
                {
                    _target.Release();
                    Object.Destroy(_target);
                }
                // The HDR camera renders into its own multisampled buffer and resolves into this one, as it does for the screen.
                _target = new RenderTexture(w, h, 24, RenderTextureFormat.Default) { name = "GeosPerformance world", filterMode = FilterMode.Bilinear };
            }
            cam.targetTexture = _target;
            _swapped = cam;
        }

        private static void Restore()
        {
            var cam = _swapped;
            if (cam is null) return;
            _swapped = null;
            if (cam != null) cam.targetTexture = null;
            Graphics.Blit(_target, (RenderTexture?)null);
        }

        /// <summary>Puts the world on the screen in frames where no camera draws after the main camera.</summary>
        private static IEnumerator EndOfFrame()
        {
            var wait = new WaitForEndOfFrame();
            while (true)
            {
                yield return wait;
                Restore();
            }
        }
    }
}
