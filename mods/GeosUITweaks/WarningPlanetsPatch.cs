using System;
using System.Collections.Generic;
using System.Text;
using HarmonyLib;
using UnityEngine;

namespace GeosUITweaks
{
    // Lists the planets behind a warning in the tip of its signal icon and of each building icon below it.
    [HarmonyPatch(typeof(UIWarningWindow), "_OnLateUpdate")]
    internal static class WarningPlanetsPatch
    {
        private const int DashboardSignalId = WarningData.DASHBOARD_SIGNALID;
        private const int LocationSignalId = WarningData.LOCATION_SIGNALID;
        private const int MarkerSignalId = WarningData.MARKER_SIGNALID;
        private const int MaxPlanets = 10;
        private const int RefreshFrames = 30;

        private static readonly AccessTools.FieldRef<UIWarningWindow, List<UIWarningSignalEntry>> SignalEntries =
            AccessTools.FieldRefAccess<UIWarningWindow, List<UIWarningSignalEntry>>("signalEntries");

        private static readonly AccessTools.FieldRef<UIWarningWindow, List<UIWarningItemEntry>> ItemEntries =
            AccessTools.FieldRefAccess<UIWarningWindow, List<UIWarningItemEntry>>("itemEntries");

        private static readonly Dictionary<int, int> Counts = new();
        private static readonly List<int> Astros = new();
        private static readonly Comparison<int> ByCountThenAstro = (a, b) =>
        {
            int byCount = Counts[b].CompareTo(Counts[a]);
            return byCount != 0 ? byCount : a.CompareTo(b);
        };
        private static readonly StringBuilder Text = new();

        private static int _cachedSignalId;
        private static int _cachedDetailId;
        private static int _cachedFrame = int.MinValue;
        private static string _cachedText = "";

        [HarmonyPostfix]
        private static void Postfix(UIWarningWindow __instance)
        {
            bool enabled = Plugin.ShowWarningPlanets.Value;
            var warningSystem = __instance.warningSystem;
            if (warningSystem == null)
            {
                return;
            }

            int shownSignalId = __instance.selectedSignalId > 0 ? __instance.selectedSignalId : __instance.hoverSignalId;
            bool buildingTips = enabled && shownSignalId is not (0 or DashboardSignalId or LocationSignalId or MarkerSignalId);
            var items = ItemEntries(__instance);
            for (int i = 0; i < items.Count; i++)
            {
                var button = items[i].button;
                ref var tips = ref button.tips;
                if (buildingTips && i < __instance.itemCount && button._isPointerEnter)
                {
                    string planets = PlanetsText(warningSystem, shownSignalId, items[i].detailId1);
                    string title = planets.Length > 0 ? SignalName(items[i].detailId1) : "";
                    if (tips.tipText != planets || tips.tipTitle != title)
                    {
                        tips.tipTitle = title;
                        tips.tipText = planets;
                        button.UpdateTip();
                    }
                }
                else
                {
                    tips.tipText = null;
                }
            }

            var signals = SignalEntries(__instance);
            int hoverIndex = __instance.hoverIndex;
            int hoverSignalId = __instance.hoverSignalId;
            if (!enabled || hoverIndex < 0 || hoverIndex >= signals.Count || hoverSignalId is DashboardSignalId or LocationSignalId)
            {
                return;
            }

            string signalPlanets = PlanetsText(warningSystem, hoverSignalId, 0);
            if (signalPlanets.Length == 0)
            {
                return;
            }

            // The game passes a subtext with every hoverTip title; a title alone turns the shared tip's title gray for good.
            __instance.hoverTip.SetTip(true, SignalName(hoverSignalId), signalPlanets, 6, new Vector2(10f, -6f), 0, signals[hoverIndex].rectTrans, null, null);
            __instance.hoverTip.gameObject.SetActive(true);
        }

        private static string SignalName(int signalId)
        {
            string? name = signalId < 1000 ? LDB.signals.Select(signalId)?.name : LDB.items.Select(signalId)?.name;
            return name ?? "";
        }

        /// <summary>
        /// Lists the planets with active warnings for a signal, most warnings first.
        /// </summary>
        /// <param name="detailId">Only count warnings for this building; 0 counts every building.</param>
        private static string PlanetsText(WarningSystem warningSystem, int signalId, int detailId)
        {
            if (signalId == _cachedSignalId && detailId == _cachedDetailId && Time.frameCount - _cachedFrame < RefreshFrames)
            {
                return _cachedText;
            }

            Counts.Clear();
            Astros.Clear();
            var pool = warningSystem.warningPool;
            int cursor = Math.Min(warningSystem.warningCursor, pool.Length);
            for (int i = 1; i < cursor; i++)
            {
                ref var warning = ref pool[i];
                if (warning.id != i || warning.state <= 0 || warning.signalId != signalId || warning.astroId <= 0 || (detailId > 0 && warning.detailId1 != detailId))
                {
                    continue;
                }

                if (Counts.TryGetValue(warning.astroId, out int count))
                {
                    Counts[warning.astroId] = count + 1;
                }
                else
                {
                    Counts[warning.astroId] = 1;
                    Astros.Add(warning.astroId);
                }
            }

            Astros.Sort(ByCountThenAstro);
            var galaxy = warningSystem.gameData.galaxy;
            Text.Length = 0;
            int shown = Math.Min(Astros.Count, MaxPlanets);
            for (int i = 0; i < shown; i++)
            {
                int astroId = Astros[i];
                string name = galaxy.PlanetByAstroId(astroId)?.displayName ?? astroId.ToString();
                if (Text.Length > 0)
                {
                    Text.Append('\n');
                }

                Text.Append(name);
                if (Astros.Count > 1)
                {
                    Text.Append(" (").Append(Counts[astroId]).Append(')');
                }
            }

            if (Astros.Count > shown)
            {
                Text.Append("\n… +").Append(Astros.Count - shown);
            }

            _cachedSignalId = signalId;
            _cachedDetailId = detailId;
            _cachedFrame = Time.frameCount;
            _cachedText = Text.ToString();
            return _cachedText;
        }
    }
}
