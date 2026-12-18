using System.Reflection;
using System.Text.Json;
using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using EHS;
using EHS.Steam;
using HarmonyLib;
using Il2CppInterop.Runtime;
using Steamworks;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace SumOfBestMod;

[BepInPlugin("fih.splits.sumofbest", "Splits Sum of Best", "1.2.1")]
public sealed class Plugin : BasePlugin
{
    private const string TrainerUsageKey = "fih_trainer_used_v1";
    private static SteamManager steamManager;
    private const string ColumnName = "SumOfBestText";
    private const float ColumnWidth = 72f;
    private const float ColumnSpacing = 8f;
    private static readonly Color Gold = new(1f, 0.78f, 0.16f, 1f);
    internal static ManualLogSource Logger = null!;
    private static readonly MethodInfo GetMapId = AccessTools.Method(typeof(LevelsInfoManager), "GetActiveMapId");
    private static readonly Dictionary<string, BestSegments> Maps = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, Dictionary<int, double>> GoldCompletions = new(StringComparer.Ordinal);
    private static readonly Dictionary<int, Color> OriginalCurrentColors = new();
    private static double?[] cumulativeSums = Array.Empty<double?>();
    private static bool[] goldRows = Array.Empty<bool>();

    private static readonly List<GameObject> Columns = new();
    private static readonly List<RectTransform> Expanded = new();
    private static readonly Dictionary<TextMeshProUGUI, Color> Tinted = new();

    public override bool Unload()
    {
        new Harmony("fih.splits.sumofbest").UnpatchSelf();
        foreach (var column in Columns)
            if (column != null) UnityEngine.Object.DestroyImmediate(column);
        foreach (var root in Expanded)
            if (root != null) root.sizeDelta -= new Vector2(ColumnWidth + ColumnSpacing, 0);
        foreach (var pair in Tinted)
            if (pair.Key != null && pair.Key.color == Gold) pair.Key.color = pair.Value;
        Columns.Clear();
        Expanded.Clear();
        Tinted.Clear();
        Maps.Clear();
        GoldCompletions.Clear();
        OriginalCurrentColors.Clear();
        cumulativeSums = Array.Empty<double?>();
        goldRows = Array.Empty<bool>();
        steamManager = null;
        return true;
    }

    public override void Load()
    {
        Logger = Log;
        try
        {
            var harmony = new Harmony("fih.splits.sumofbest");
            harmony.Patch(AccessTools.Method(typeof(LevelsInfoManager), nameof(LevelsInfoManager.BuildSplitsRows)),
                postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterBuildRows)));
            harmony.Patch(AccessTools.Method(typeof(SplitsView), nameof(SplitsView.Rebuild)),
                postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterRebuild)));
            harmony.Patch(AccessTools.Method(typeof(SplitsPersonalBestHelper), nameof(SplitsPersonalBestHelper.Reset)),
                postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterReset)));
            Log.LogInfo("Sum of Best splits loaded.");
        }
        catch (Exception ex)
        {
            Log.LogError($"Could not install Sum of Best hooks: {ex}");
        }
    }

    private static void AfterBuildRows(LevelsInfoManager __instance,
        Il2CppSystem.Collections.Generic.List<SplitsRowData> rows)
    {
        try
        {
            cumulativeSums = Array.Empty<double?>();
            goldRows = Array.Empty<bool>();
            var mapId = GetMapId?.Invoke(__instance, null) as string;
            if (string.IsNullOrWhiteSpace(mapId) || rows == null || rows.Count == 0)
                return;

            if (!Maps.TryGetValue(mapId, out var data))
                Maps[mapId] = data = BestSegments.Load(mapId);
            if (!GoldCompletions.TryGetValue(mapId, out var goldCompletions))
                GoldCompletions[mapId] = goldCompletions = new Dictionary<int, double>();

            // The game's row times are cumulative. A segment belongs to the row
            // it ends on, and is only recorded once that row is no longer live.
            var completed = new double?[rows.Count];
            var pb = new double?[rows.Count];
            var ids = new int[rows.Count];
            for (var i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                ids[i] = row.LevelInfo?.Id ?? -1;
                if (row.HasCurrentTime && !row.IsLive && Valid(row.CurrentTime))
                    completed[i] = row.CurrentTime;
                if (row.HasBestTime && Valid(row.BestTime))
                    pb[i] = row.BestTime;
            }
            var canStore = CanStoreSumOfBest();
            if (!canStore || Array.TrueForAll(completed, time => !time.HasValue))
                goldCompletions.Clear();

            var changed = false;
            var newGoldRows = new bool[rows.Count];
            for (var i = 0; canStore && i < rows.Count; i++)
            {
                if (ids[i] < 0) continue;
                var hadPreviousBest = data.Segments.TryGetValue(ids[i], out var previousBest);
                var hasPbSegment = TrySegment(pb, i, out var pbSegment);
                if (!hadPreviousBest && hasPbSegment) previousBest = pbSegment;
                var hasCompletedSegment = TrySegment(completed, i, out var segment);
                if (hasCompletedSegment && (!hadPreviousBest && !hasPbSegment || segment < previousBest))
                    goldCompletions[ids[i]] = completed[i]!.Value;

                if (hasPbSegment)
                    changed |= data.Improve(ids[i], pbSegment);
                if (hasCompletedSegment)
                {
                    changed |= data.Improve(ids[i], segment);
                    newGoldRows[i] = goldCompletions.TryGetValue(ids[i], out var goldTime)
                        && Math.Abs(goldTime - completed[i]!.Value) < 0.001;
                }
            }
            if (changed) data.Save(mapId);
            goldRows = newGoldRows;

            var sums = new double?[ids.Length];
            double sum = 0;
            var hasCompletePrefix = true;
            for (var i = 0; i < ids.Length; i++)
            {
                double best = 0;
                if (ids[i] < 0 || !data.Segments.TryGetValue(ids[i], out best) || !Valid(best))
                {
                    hasCompletePrefix = false;
                }
                if (hasCompletePrefix)
                {
                    sum += best;
                    sums[i] = sum;
                }
            }
            cumulativeSums = sums;
        }
        catch (Exception ex)
        {
            Logger.LogWarning($"Could not update Sum of Best: {ex.Message}");
        }
    }

    private static bool CanStoreSumOfBest()
    {
        if (!SteamManagerBase.Initialized)
            return true;

        if (steamManager == null)
            steamManager = UnityEngine.Object.FindObjectOfType<SteamManager>();

        if (steamManager == null || !steamManager.IsInLobby)
            return true;

        var lobby = steamManager.CurrentLobbySteamId;
        return lobby.m_SteamID == 0 ||
            SteamMatchmaking.GetLobbyMemberData(lobby, SteamUser.GetSteamID(), TrainerUsageKey) != "1";
    }

    private static bool TrySegment(double?[] cumulative, int index, out double segment)
    {
        segment = 0;
        if (!cumulative[index].HasValue) return false;
        var start = index == 0 ? 0 : cumulative[index - 1];
        if (!start.HasValue) return false;
        segment = cumulative[index]!.Value - start.Value;
        return Valid(segment);
    }

    private static bool Valid(double seconds) => double.IsFinite(seconds) && seconds > 0;

    private static void AfterRebuild(SplitsView __instance)
    {
        try
        {
            var root = __instance.rootRect;
            if (root == null) return;

            // HeaderRow and each split row have a HorizontalLayoutGroup. Match
            // the PB column width, then let those groups align the new column.
            var header = root.Find("HeaderRow");
            if (header != null)
            {
                var bestHeader = header.Find("BestText")?.GetComponent<TextMeshProUGUI>();
                if (bestHeader != null)
                {
                    if (header.Find(ColumnName) == null)
                    {
                        Expanded.Add(root);
                        var size = root.sizeDelta;
                        root.sizeDelta = new Vector2(size.x + ColumnWidth + ColumnSpacing, size.y);
                    }
                    AddOrUpdateColumn(header, bestHeader, "SOB");
                }
            }

            var views = __instance.rowViews;
            if (views == null) return;
            for (var i = 0; i < views.Count; i++)
            {
                var row = views[i];
                if (row == null || row.bestText == null) continue;
                var value = i < cumulativeSums.Length && cumulativeSums[i].HasValue
                    ? TimerUtil.FormatSplitTime(cumulativeSums[i]!.Value)
                    : "--:--";
                AddOrUpdateColumn(row.transform, row.bestText, value);
                var isGold = i < goldRows.Length && goldRows[i];
                var sobText = row.transform.Find(ColumnName)?.GetComponent<TextMeshProUGUI>();
                if (sobText != null) sobText.color = isGold ? Gold : row.bestText.color;

                var rowId = row.GetInstanceID();
                if (isGold)
                {
                    if (row.currentText != null)
                    {
                        if (!OriginalCurrentColors.ContainsKey(rowId))
                            OriginalCurrentColors[rowId] = row.currentText.color;
                        Tinted.TryAdd(row.currentText, row.currentText.color);
                        row.currentText.color = Gold;
                    }
                    if (row.deltaText != null)
                    {
                        Tinted.TryAdd(row.deltaText, row.deltaText.color);
                        row.deltaText.color = Gold;
                    }
                }
                else if (OriginalCurrentColors.TryGetValue(rowId, out var originalColor))
                {
                    if (row.currentText != null) row.currentText.color = originalColor;
                    OriginalCurrentColors.Remove(rowId);
                }
            }
        }
        catch (Exception ex)
        {
            Logger.LogWarning($"Could not display Sum of Best column: {ex.Message}");
        }
    }

    private static void AddOrUpdateColumn(Transform parent, TextMeshProUGUI template, string value)
    {
        var existing = parent.Find(ColumnName);
        var text = existing != null ? existing.GetComponent<TextMeshProUGUI>() : null;
        if (text == null)
        {
            var go = new GameObject(ColumnName, Il2CppType.Of<RectTransform>(),
                Il2CppType.Of<TextMeshProUGUI>(), Il2CppType.Of<LayoutElement>());
            Columns.Add(go);
            go.transform.SetParent(parent, false);
            text = go.GetComponent<TextMeshProUGUI>();
            text.font = template.font;
            text.fontSharedMaterial = template.fontSharedMaterial;
            text.fontSize = template.fontSize;
            text.fontStyle = template.fontStyle;
            text.alignment = template.alignment;
            text.color = template.color;
            text.raycastTarget = false;
            text.enableWordWrapping = false;
            text.overflowMode = TextOverflowModes.Overflow;
            var layout = go.GetComponent<LayoutElement>();
            layout.minWidth = ColumnWidth;
            layout.preferredWidth = ColumnWidth;
        }
        text.text = value;
        text.transform.SetAsLastSibling();
    }

    private static void AfterReset(string mapId)
    {
        if (string.IsNullOrWhiteSpace(mapId)) return;
        Maps.Remove(mapId);
        GoldCompletions.Remove(mapId);
        cumulativeSums = Array.Empty<double?>();
        goldRows = Array.Empty<bool>();
        try
        {
            var path = BestSegments.PathFor(mapId);
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception ex)
        {
            Logger.LogWarning($"Could not reset Sum of Best data: {ex.Message}");
        }
    }

    private sealed class BestSegments
    {
        public BestSegments() { }

        public int Version { get; set; } = 1;
        public Dictionary<int, double> Segments { get; set; } = new();

        public bool Improve(int levelId, double seconds)
        {
            if (!Valid(seconds)) return false;
            if (Segments.TryGetValue(levelId, out var prior) && prior <= seconds) return false;
            Segments[levelId] = seconds;
            return true;
        }

        public static BestSegments Load(string mapId)
        {
            try
            {
                var path = PathFor(mapId);
                return File.Exists(path)
                    ? JsonSerializer.Deserialize<BestSegments>(File.ReadAllText(path)) ?? new BestSegments()
                    : new BestSegments();
            }
            catch (Exception ex)
            {
                Logger.LogWarning($"Could not load Sum of Best data: {ex.Message}");
                return new BestSegments();
            }
        }

        public void Save(string mapId)
        {
            try
            {
                var path = PathFor(mapId);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var temp = path + ".tmp";
                File.WriteAllText(temp, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
                File.Move(temp, path, true);
            }
            catch (Exception ex)
            {
                Logger.LogWarning($"Could not save Sum of Best data: {ex.Message}");
            }
        }

        internal static string PathFor(string mapId)
        {
            var safe = new string(mapId.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray());
            return Path.Combine(Paths.ConfigPath, "fih.sumofbest", safe + ".json");
        }
    }
}
