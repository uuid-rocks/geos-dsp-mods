using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace GeosPerformance
{
    /// <summary>
    /// Adds a Render Scale slider under Video Resolution in the game's video settings. Like the game's own settings,
    /// it takes effect on Apply and resets on Cancel.
    /// </summary>
    internal static class RenderScaleOption
    {
        internal static ConfigEntry<float> Setting = null!;

        private const float RowHeight = 40f;
        // The slider moves in 5% steps from 50% to 100%.
        private const int Steps = 20;
        private const int MinStep = 10;

        private static Slider? _slider;
        // Null until the player moves the slider or restores defaults, so Apply keeps a saved value between steps.
        private static float? _pending;
        private static Text? _percent;
        private static Text? _size;

        [HarmonyPatch(typeof(UIOptionWindow), nameof(UIOptionWindow._OnCreate))]
        [HarmonyPostfix]
        private static void Create(UIOptionWindow __instance)
        {
            var dofSlider = (RectTransform)__instance.dofComp.transform;
            var comps = dofSlider.parent;
            var labels = comps.parent.Find("labels");
            var dofLabel = (RectTransform)labels.Find("dofblur");
            var resolutionLabel = (RectTransform)labels.Find("resolution");
            var resolutionComp = __instance.resolutionComp.transform;
            float sliderOffset = dofSlider.anchoredPosition.y - dofLabel.anchoredPosition.y;
            float y = resolutionLabel.anchoredPosition.y - RowHeight;

            foreach (var parent in new[] { labels, comps })
                foreach (RectTransform child in parent)
                    if (child != resolutionLabel && child != resolutionComp)
                        child.anchoredPosition -= new Vector2(0f, RowHeight);
            var content = (RectTransform)comps.parent;
            content.sizeDelta += new Vector2(0f, RowHeight);

            var label = Object.Instantiate(dofLabel, labels);
            label.name = "geos-render-scale";
            label.anchoredPosition = new Vector2(dofLabel.anchoredPosition.x, y);
            Object.DestroyImmediate(label.GetComponent<Localizer>());
            label.GetComponent<Text>().text = "Render Scale";

            var slider = Object.Instantiate(dofSlider, comps);
            slider.name = "geos-render-scale";
            slider.anchoredPosition = new Vector2(dofSlider.anchoredPosition.x, y + sliderOffset);
            _slider = slider.GetComponent<Slider>();
            _slider.onValueChanged = new Slider.SliderEvent();
            _slider.onValueChanged.AddListener(v => _pending = v / Steps);
            _slider.minValue = MinStep;
            _slider.maxValue = Steps;
            _slider.wholeNumbers = true;
            _percent = slider.GetComponentInChildren<Text>();

            var size = Object.Instantiate(__instance.displayModeComp1.rectTransform, slider);
            size.name = "geos-render-size";
            size.anchorMin = size.anchorMax = new Vector2(1f, 0.5f);
            size.pivot = new Vector2(0f, 0.5f);
            size.anchoredPosition = new Vector2(20f, 0f);
            size.sizeDelta = new Vector2(600f, 30f);
            Object.DestroyImmediate(size.GetComponent<Localizer>());
            _size = size.GetComponent<Text>();
            _size.alignment = TextAnchor.MiddleLeft;
        }

        [HarmonyPatch(typeof(UIOptionWindow), nameof(UIOptionWindow._OnOpen))]
        [HarmonyPostfix]
        private static void Open()
        {
            _pending = null;
            if (_slider != null) _slider.SetValueWithoutNotify(Mathf.Round(Setting.Value * Steps));
        }

        [HarmonyPatch(typeof(UIOptionWindow), nameof(UIOptionWindow.OnRevertButtonClick))]
        [HarmonyPostfix]
        private static void Revert(int idx)
        {
            // -1 restores every page and 0 the video page.
            if (_slider == null || idx > 0) return;
            _slider.SetValueWithoutNotify(Steps);
            _pending = 1f;
        }

        [HarmonyPatch(typeof(UIOptionWindow), nameof(UIOptionWindow._OnUpdate))]
        [HarmonyPostfix]
        private static void Update(UIOptionWindow __instance)
        {
            if (_slider == null || _percent == null || _size == null) return;
            float scale = _pending ?? Setting.Value;
            _percent.text = scale.ToString("0%");
            var screen = __instance.tempOption.resolution;
            _size.text = scale < 1f ? $"(the world renders at {Mathf.RoundToInt(screen.width * scale)} × {Mathf.RoundToInt(screen.height * scale)}, the UI at {screen.width} × {screen.height})" : "";
        }

        [HarmonyPatch(typeof(UIOptionWindow), nameof(UIOptionWindow.ApplyOptions))]
        [HarmonyPostfix]
        private static void Apply()
        {
            if (_pending is float scale) Setting.Value = scale;
        }
    }
}
