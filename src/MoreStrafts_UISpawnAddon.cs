using BepInEx;
using HarmonyLib;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Steamworks;
using TMPro;
using DG.Tweening;
using UnityEngine;

namespace moreStrafts.UISpawnAddon
{
    [BepInPlugin("com.morestrafts.uispawn.addon", "MoreStrafts UI and Spawn Fixes Addon", "2.0.0")]
    [BepInDependency("com.nitrogenia.morestrafts", BepInDependency.DependencyFlags.HardDependency)]
    public class UISpawnAddonPlugin : BaseUnityPlugin
    {
        public static BepInEx.Logging.ManualLogSource Log;

        void Awake()
        {
            Log = Logger;
            var harmony = new Harmony("com.morestrafts.uispawn.addon");
            // Patch independently so an unrelated game update cannot abort the whole addon.
            bool layout = TryPatch(harmony, typeof(UpdatePlayerListPatch));
            if (layout)
            {
                TryPatch(harmony, typeof(PlayerListItemUpdatePatch));
                TryPatch(harmony, typeof(ExpandTeamDropdownPatch));
            }
            TryPatch(harmony, typeof(SpawnPlayerOffsetPatch));
            TryPatch(harmony, typeof(ResetOnLeavePatch));
            TryPatch(harmony, typeof(PreviewInitialPositionPatch));
            TryPatch(harmony, typeof(LobbyControllerStartPatch));
            TryPatch(harmony, typeof(TabScreenScorePatch));
            TryPatch(harmony, typeof(RoundManagerPatch));
            TryPatch(harmony, typeof(VictoryMenuUIPatch));

            // Keep the dependency's player-list patch. Our postfix applies the
            // grid after it runs. Replace RPC guards only if our guard is installed.
            PatchPreviewRpc(harmony, typeof(DressAboubiEnsurePreviewsPatch),
                "RpcLogic___DressAboubiObservers_2497120398");
            PatchPreviewRpc(harmony, typeof(RunIntoLobbyEnsurePreviewsPatch),
                "RpcLogic___RunIntoLobby_3316948804");
            PatchPreviewRpc(harmony, typeof(MenuAnimationEnsurePreviewsPatch),
                "RpcLogic___MenuAnimationObservers_1692629761");

            Logger.LogInfo("MoreStrafts UI and Spawn Fixes Addon: dictionary compatibility build initialized.");
        }

        static bool TryPatch(Harmony harmony, Type patchType)
        {
            try
            {
                var methods = harmony.CreateClassProcessor(patchType).Patch();
                if (methods == null || methods.Count == 0)
                {
                    Log.LogWarning("No target patched: " + patchType.Name);
                    return false;
                }
                Log.LogInfo("Patched " + patchType.Name);
                return true;
            }
            catch (Exception ex)
            {
                Log.LogWarning("Could not patch " + patchType.Name + ": " + ex);
                return false;
            }
        }

        static void PatchPreviewRpc(Harmony harmony, Type patchType, string methodName)
        {
            if (!TryPatch(harmony, patchType)) return;
            try
            {
                var method = AccessTools.Method(typeof(ClientInstance), methodName);
                if (method != null)
                    harmony.Unpatch(method, HarmonyPatchType.Prefix, "com.nitrogenia.morestrafts");
            }
            catch (Exception ex)
            {
                Log.LogWarning("Could not replace the old preview guard for " + methodName + ": " + ex);
            }
        }
    }

    public static class GridLayout
    {
        static bool _previewsExpanded;
        static bool _pedestalsHidden;
        static bool _customLayoutActive;
        static bool _hadCustomLayout;
        static readonly Dictionary<int, object> _lastPairs = new Dictionary<int, object>();
        static readonly Dictionary<int, ItemStyle> _styles = new Dictionary<int, ItemStyle>();
        static readonly Dictionary<int, Slot> _slots = new Dictionary<int, Slot>();
        static readonly FieldInfo _pairsField = AccessTools.Field(typeof(LobbyController), "PlayerIdToListItem");
        static Type _pairType;
        static MemberInfo _mainMember, _tabMember;
        static bool _loggedDictionary;
        static bool _warnedPairs;
        static bool _warnedPreviewRpc;
        static LobbyController _layoutController;
        static Transform _hostPosition, _tabHostPosition;
        static int _layoutCount;
        static readonly List<AboubiPreviewLobby> _clonedPreviews = new List<AboubiPreviewLobby>();
        static AboubiPreviewLobby[] _originalPreviews;

        // 3D preview geometry cached for the current lobby
        static bool _3dCached;
        static float _3dMinX, _3dMaxX, _3dBaseY, _3dBaseZ;
        static float _3dColSpacing;
        static Vector3[] _originalPreviewPositions, _originalPreviewScales;

        public static bool IsCustomLayoutActive() => _customLayoutActive;

        // The current game creates/removes rows using ClientInstance.playerInstances.
        public static int PlayerCount()
        {
            return ClientInstance.playerInstances == null ? 0 : ClientInstance.playerInstances.Count;
        }

        static int[] ActiveIds()
        {
            return ClientInstance.playerInstances == null
                ? new int[0]
                : ClientInstance.playerInstances.Values.Where(p => p != null)
                    .Select(p => p.PlayerId).Distinct().OrderBy(id => id).ToArray();
        }

        // PlayerListItems may expose fields or properties. Read the actual
        // paired rows without modifying the game's dictionary.
        static IDictionary GetPairs(LobbyController lc)
        {
            return lc == null || _pairsField == null ? null : _pairsField.GetValue(lc) as IDictionary;
        }

        static MemberInfo FindPairMember(Type type, string name)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            return (MemberInfo)type.GetField(name, flags) ?? type.GetProperty(name, flags);
        }

        static PlayerListItem ReadPairItem(object pair, bool tab)
        {
            if (pair == null) return null;
            var type = pair.GetType();
            if (_pairType != type)
            {
                _pairType = type;
                _mainMember = FindPairMember(type, "PlayerListItem");
                _tabMember = FindPairMember(type, "PlayerListItemTab");
            }
            var member = tab ? _tabMember : _mainMember;
            var field = member as FieldInfo;
            if (field != null) return field.GetValue(pair) as PlayerListItem;
            var property = member as PropertyInfo;
            return property == null ? null : property.GetValue(pair, null) as PlayerListItem;
        }

        static List<PlayerListItem> ReadItems(IDictionary pairs, bool tab)
        {
            var items = new List<PlayerListItem>();
            if (pairs != null)
                foreach (DictionaryEntry entry in pairs)
                {
                    var item = ReadPairItem(entry.Value, tab);
                    if (item != null) items.Add(item);
                }
            return items.OrderBy(item => item.PlayerIdNumber).ToList();
        }

        public static List<PlayerListItem> GetTabItems(LobbyController lc)
        {
            return ReadItems(GetPairs(lc), true);
        }

        static bool SamePairs(IDictionary pairs)
        {
            if (_lastPairs.Count != pairs.Count) return false;
            foreach (DictionaryEntry entry in pairs)
            {
                object previous;
                if (!(entry.Key is int) || !_lastPairs.TryGetValue((int)entry.Key, out previous)
                    || !object.Equals(previous, entry.Value)) return false;
            }
            return true;
        }

        public static void GetLayout(int playerCount, out int row1, out int row2)
        {
            switch (playerCount)
            {
                case 5:  row1 = 5; row2 = 0; break;
                case 6:  row1 = 3; row2 = 3; break;
                case 7:  row1 = 4; row2 = 3; break;
                case 8:  row1 = 4; row2 = 4; break;
                case 9:  row1 = 5; row2 = 4; break;
                default: row1 = 5; row2 = Math.Max(0, playerCount - 5); break;
            }
        }

        static void GetRowCol(int idx, int row1Count, int row2Count, out int row, out int col, out int rowSize)
        {
            if (row2Count == 0 || idx < row1Count)
            { row = 0; col = idx; rowSize = row1Count; }
            else
            { row = 1; col = idx - row1Count; rowSize = row2Count; }
        }

        public static Vector3 GetUIPosition(Transform[] positions, int slotIndex, int playerCount)
        {
            GetLayout(playerCount, out int r1, out int r2);
            int idx = Math.Max(0, slotIndex);
            GetRowCol(idx, r1, r2, out int row, out int col, out int rowSize);

            float minX = float.MaxValue, maxX = float.MinValue;
            float baseY = positions[0].position.y;
            float baseZ = positions[0].position.z;
            for (int i = 0; i < positions.Length; i++)
            {
                float px = positions[i].position.x;
                if (px < minX) minX = px;
                if (px > maxX) maxX = px;
            }

            float centerX = (minX + maxX) / 2f;
            float colSpacing = (maxX - minX) / 4f;
            float rowStartX = centerX - (rowSize - 1) * colSpacing / 2f;

            float scale = Screen.height / 1080f;
            float x = rowStartX + col * colSpacing;
            float y = r2 == 0
                ? baseY - 60f * scale
                : baseY + 60f * scale - row * 250f * scale;

            return new Vector3(x, y, baseZ);
        }

        static Vector3 Get3DPosition(int idx, int playerCount)
        {
            GetLayout(playerCount, out int r1, out int r2);
            GetRowCol(idx, r1, r2, out int row, out int col, out int rowSize);

            float centerX = (_3dMinX + _3dMaxX) / 2f;
            float rowStartX = centerX - (rowSize - 1) * _3dColSpacing / 2f;

            float x = rowStartX + col * _3dColSpacing;
            float y = r2 == 0 ? _3dBaseY : _3dBaseY + 1.0f - row * 1.5f;
            return new Vector3(x, y, _3dBaseZ);
        }

        static void SetCenteredPosition(Transform t, Vector2 pos)
        {
            var rt = t.GetComponent<RectTransform>();
            if (rt == null) return;
            rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = pos;
        }

        sealed class ItemStyle
        {
            readonly PlayerListItem _item;
            readonly List<Action> _restore = new List<Action>();
            public ItemStyle(PlayerListItem item)
            {
                _item = item;
                var scale = item.transform.localScale;
                _restore.Add(() => { if (item != null) item.transform.localScale = scale; });
                if (item.PlayerIcon != null) CaptureActive(item.PlayerIcon.gameObject);
                CaptureText(item.PlayerNameText);
                CaptureText(item.PlayerReadyText);
                var t = Traverse.Create(item);
                foreach (var name in new[] { "kickbutton", "banbutton", "mutebutton", "textmutebutton", "addButton" })
                {
                    var go = t.Field(name).GetValue<GameObject>();
                    if (go != null) CaptureRect(go.transform);
                }
                CaptureActive(t.Field("cosmeticbutton").GetValue<GameObject>());
                var dd = t.Field("teamIdDropdown").GetValue<TMP_Dropdown>();
                if (dd != null)
                {
                    CaptureRect(dd.transform);
                    var options = new List<TMP_Dropdown.OptionData>(dd.options);
                    _restore.Add(() =>
                    {
                        if (dd == null) return;
                        var selected = dd.value;
                        dd.ClearOptions();
                        int configured = SteamLobby.Instance != null ? SteamLobby.Instance.maxPlayers : 4;
                        int limit = Math.Max(options.Count, Math.Max(4, configured));
                        dd.AddOptions(Enumerable.Range(1, limit).Select(n => n.ToString()).ToList());
                        if (_item != null && ScoreManager.Instance != null)
                            selected = ScoreManager.Instance.GetTeamId(_item.PlayerIdNumber);
                        dd.SetValueWithoutNotify(Mathf.Clamp(selected, 0, limit - 1));
                        dd.RefreshShownValue();
                    });
                }
            }
            void CaptureActive(GameObject go)
            {
                if (go == null) return;
                var active = go.activeSelf;
                _restore.Add(() => { if (go != null) go.SetActive(active); });
            }
            void CaptureText(TMP_Text t)
            {
                if (t == null) return;
                CaptureRect(t.transform);
                var size = t.fontSize;
                var alignment = t.alignment;
                _restore.Add(() => { if (t != null) { t.fontSize = size; t.alignment = alignment; } });
            }
            void CaptureRect(Transform t)
            {
                var rt = t as RectTransform;
                if (rt == null) return;
                var min = rt.anchorMin;
                var max = rt.anchorMax;
                var pivot = rt.pivot;
                var pos = rt.anchoredPosition;
                var size = rt.sizeDelta;
                _restore.Add(() =>
                {
                    if (rt == null) return;
                    rt.anchorMin = min; rt.anchorMax = max; rt.pivot = pivot;
                    rt.anchoredPosition = pos; rt.sizeDelta = size;
                });
            }
            public void Restore()
            {
                if (_item == null) return;
                foreach (var action in _restore) action();
            }
        }

        sealed class Slot
        {
            public int Index;
            public bool Tab;
        }

        public static void ApplyItemLayout(PlayerListItem item, int playerCount)
        {
            if (item == null || playerCount <= 4) return;
            int id = item.GetInstanceID();
            if (!_styles.ContainsKey(id)) _styles[id] = new ItemStyle(item);

            GetLayout(playerCount, out int _, out int r2);
            float itemScale = r2 == 0 ? 0.7f : 0.55f;
            item.transform.localScale = Vector3.one * itemScale;
            if (item.PlayerIcon != null) item.PlayerIcon.gameObject.SetActive(false);

            var t = Traverse.Create(item);

            if (item.PlayerNameText != null)
            {
                SetCenteredPosition(item.PlayerNameText.transform, new Vector2(-110f, 60f));
                item.PlayerNameText.fontSize = 22f;
                item.PlayerNameText.alignment = TextAlignmentOptions.Center;
                var rt = item.PlayerNameText.GetComponent<RectTransform>();
                if (rt != null) rt.sizeDelta = new Vector2(200f, 30f);
            }
            if (item.PlayerReadyText != null)
            {
                SetCenteredPosition(item.PlayerReadyText.transform, new Vector2(0f, 34f));
                item.PlayerReadyText.fontSize = 16f;
                item.PlayerReadyText.alignment = TextAlignmentOptions.Center;
                var rt = item.PlayerReadyText.GetComponent<RectTransform>();
                if (rt != null) rt.sizeDelta = new Vector2(200f, 25f);
            }

            var dd = t.Field("teamIdDropdown").GetValue<TMP_Dropdown>();
            if (dd != null)
            {
                SetCenteredPosition(dd.transform, new Vector2(0f, -10f));
                // Update dropdown options to simple numbers (fixes "Team 1" → "1")
                dd.ClearOptions();
                var opts = new List<string>();
                int maxPlayers = SteamLobby.Instance != null ? SteamLobby.Instance.maxPlayers : playerCount;
                for (int i = 1; i <= Math.Max(4, Math.Max(maxPlayers, playerCount)); i++) opts.Add(i.ToString());
                dd.AddOptions(opts);
                int teamId = ScoreManager.Instance != null ? ScoreManager.Instance.GetTeamId(item.PlayerIdNumber) : dd.value;
                if (teamId >= 0 && teamId < opts.Count) dd.SetValueWithoutNotify(teamId);
                dd.RefreshShownValue();
            }

            var kick = t.Field("kickbutton").GetValue<GameObject>();
            var ban = t.Field("banbutton").GetValue<GameObject>();
            if (kick != null) SetCenteredPosition(kick.transform, new Vector2(-30f, -40f));
            if (ban != null) SetCenteredPosition(ban.transform, new Vector2(30f, -40f));

            var mute = t.Field("mutebutton").GetValue<GameObject>();
            var textmute = t.Field("textmutebutton").GetValue<GameObject>();
            var add = t.Field("addButton").GetValue<GameObject>();
            if (mute != null) SetCenteredPosition(mute.transform, new Vector2(-40f, -80f));
            if (textmute != null) SetCenteredPosition(textmute.transform, new Vector2(0f, -80f));
            if (add != null) SetCenteredPosition(add.transform, new Vector2(40f, -80f));

            var cosm = t.Field("cosmeticbutton").GetValue<GameObject>();
            if (cosm != null) cosm.SetActive(false);
        }

        /// <summary>
        /// Ensures preview array is expanded to 10. Safe to call multiple times.
        /// </summary>
        public static void EnsurePreviewsExpanded(LobbyController lc)
        {
            if (_previewsExpanded || lc == null) return;
            var previews = lc.previews;
            if (previews == null || previews.Length == 0) return;

            AboubiPreviewLobby template = previews.FirstOrDefault(p => p != null);
            if (template == null) return;

            if (!_3dCached)
            {
                _3dMinX = float.MaxValue; _3dMaxX = float.MinValue;
                _originalPreviewPositions = new Vector3[previews.Length];
                _originalPreviewScales = new Vector3[previews.Length];
                for (int i = 0; i < previews.Length; i++)
                {
                    if (previews[i] != null)
                    {
                        var p = previews[i].transform.position;
                        _originalPreviewPositions[i] = p;
                        _originalPreviewScales[i] = previews[i].transform.localScale;
                        if (p.x < _3dMinX) _3dMinX = p.x;
                        if (p.x > _3dMaxX) _3dMaxX = p.x;
                        _3dBaseY = p.y;
                        _3dBaseZ = p.z;
                    }
                }
                _3dColSpacing = (_3dMaxX - _3dMinX) / 4f;
                _3dCached = true;
            }

            // Save original array so Reset() can restore it
            _originalPreviews = (AboubiPreviewLobby[])previews.Clone();

            var expanded = new AboubiPreviewLobby[Math.Max(10, previews.Length)];
            for (int i = 0; i < expanded.Length; i++)
            {
                if (i < previews.Length && previews[i] != null)
                    expanded[i] = previews[i];
                else
                {
                    var go = UnityEngine.Object.Instantiate(template.gameObject, template.transform.parent);
                    go.name = $"LobbyPreview_P{i}";
                    expanded[i] = go.GetComponent<AboubiPreviewLobby>();
                    if (expanded[i] == null) { UnityEngine.Object.Destroy(go); continue; }
                    _clonedPreviews.Add(expanded[i]);
                    if (expanded[i].previewObject != null)
                        expanded[i].previewObject.SetActive(false);
                }
            }
            lc.previews = expanded;
            _previewsExpanded = true;
        }

        /// <summary>
        /// Repositions previews using active player IDs mapped to compacted grid slots.
        /// When player 2 leaves a 5-player game, player 3's model moves to slot 2, etc.
        /// </summary>
        public static void RepositionPreviews(LobbyController lc, int pc)
        {
            if (lc == null || lc.previews == null || !_3dCached) return;

            var activeIds = ActiveIds();

            GetLayout(pc, out int _, out int r2);
            float previewScale = r2 == 0 ? 0.5f : 0.35f;

            // Deactivate all previews first
            for (int i = 0; i < lc.previews.Length; i++)
            {
                if (lc.previews[i] == null) continue;
                lc.previews[i].transform.DOKill();
                if (lc.previews[i].previewObject != null)
                    lc.previews[i].previewObject.SetActive(false);
            }

            // Position active players' previews at compacted grid slots
            for (int slot = 0; slot < activeIds.Length; slot++)
            {
                int playerId = activeIds[slot];
                if (playerId < 0 || playerId >= lc.previews.Length) continue;
                var preview = lc.previews[playerId];
                if (preview == null) continue;

                var pos = Get3DPosition(slot, pc);
                preview.transform.position = pos;
                preview.transform.localScale = Vector3.one * previewScale;
                Traverse.Create(preview).Field("initialPosition").SetValue(pos);
                if (preview.previewObject != null)
                    preview.previewObject.SetActive(true);
            }

        }

        public static void HidePedestals()
        {
            if (_pedestalsHidden) return;
            try
            {
                var lobby3D = Traverse.Create(SteamLobby.Instance).Field("lobby3D").GetValue<MenuHUDTween[]>();
                if (lobby3D == null) return;
                int count = 0;
                foreach (var hud in lobby3D)
                {
                    if (hud == null) continue;
                    for (int c = 0; c < hud.transform.childCount; c++)
                    {
                        var child = hud.transform.GetChild(c);
                        if (child.name == "PlayerSlot")
                        {
                            var mr = child.GetComponent<MeshRenderer>();
                            if (mr != null) { mr.enabled = false; count++; }
                        }
                    }
                }
                if (count > 0) _pedestalsHidden = true;
            }
            catch { }
        }

        static void ShowPedestals()
        {
            _pedestalsHidden = false;
            try
            {
                var lobby3D = Traverse.Create(SteamLobby.Instance).Field("lobby3D").GetValue<MenuHUDTween[]>();
                if (lobby3D == null) return;
                foreach (var hud in lobby3D)
                {
                    if (hud == null) continue;
                    for (int c = 0; c < hud.transform.childCount; c++)
                    {
                        var child = hud.transform.GetChild(c);
                        if (child.name == "PlayerSlot")
                        {
                            var mr = child.GetComponent<MeshRenderer>();
                            if (mr != null) mr.enabled = true;
                        }
                    }
                }
            }
            catch { }
        }

        // A single call after vanilla UpdatePlayerList handles both joins and
        // leaves. UpdatePlayerList runs every frame, so expensive work happens
        // only when the dictionary's contents change.
        public static void Synchronize(LobbyController lc)
        {
            var pairs = GetPairs(lc);
            if (pairs == null) return;
            if (!_loggedDictionary)
            {
                UISpawnAddonPlugin.Log.LogInfo("Using LobbyController.PlayerIdToListItem for lobby and tab rows.");
                _loggedDictionary = true;
            }
            if (_layoutController == lc && SamePairs(pairs)) return;

            var items = ReadItems(pairs, false);
            var tabItems = ReadItems(pairs, true);
            // Do not suppress or remove any vanilla objects when the game API
            // returns an unexpected row format.
            if (items.Count != pairs.Count || tabItems.Count != pairs.Count)
            {
                if (!_warnedPairs)
                {
                    _warnedPairs = true;
                    UISpawnAddonPlugin.Log.LogWarning("Unable to read one or more PlayerListItem / PlayerListItemTab pairs.");
                }
                return;
            }

            int pc = pairs.Count;
            _layoutCount = pc;
            _layoutController = lc;
            _hostPosition = Traverse.Create(lc).Field("hostPosition").GetValue<Transform>();
            _tabHostPosition = Traverse.Create(lc).Field("tabhostPosition").GetValue<Transform>();
            _customLayoutActive = pc > 4;

            var active = new HashSet<int>(items.Concat(tabItems).Select(i => i.GetInstanceID()));
            foreach (var id in _styles.Keys.ToArray())
                if (!active.Contains(id)) _styles.Remove(id);

            if (!_customLayoutActive)
                RestoreStyles();

            _slots.Clear();
            SetSlots(items, false, pc);
            SetSlots(tabItems, true, pc);

            if (_customLayoutActive)
            {
                _hadCustomLayout = true;
                EnsurePreviewsExpanded(lc);
                RepositionPreviews(lc, pc);
                HidePedestals();
            }
            else if (_hadCustomLayout)
            {
                RestoreSmallLobbyPreviews(lc);
                if (_pedestalsHidden) ShowPedestals();
            }

            _lastPairs.Clear();
            foreach (DictionaryEntry entry in pairs)
                if (entry.Key is int) _lastPairs[(int)entry.Key] = entry.Value;
            UISpawnAddonPlugin.Log.LogInfo("Synchronized " + pc + " player pairs (" +
                (_customLayoutActive ? "custom grid" : "standard slots") + ").");
        }

        static void SetSlots(List<PlayerListItem> items, bool tab, int pc)
        {
            for (int i = 0; i < items.Count; i++)
            {
                var item = items[i];
                _slots[item.GetInstanceID()] = new Slot { Index = i, Tab = tab };
                if (_customLayoutActive) ApplyItemLayout(item, pc);
                PlaceItem(item);
            }
        }

        // Run after the dependency/vanilla Update, so it cannot undo the grid.
        public static void PlaceItem(PlayerListItem item)
        {
            if (item == null || _layoutController == null) return;
            Slot slot;
            if (!_slots.TryGetValue(item.GetInstanceID(), out slot)) return;
            var positions = slot.Tab ? _layoutController.tabclientPosition : _layoutController.clientPosition;
            if (_customLayoutActive)
            {
                if (positions != null && positions.Length > 0 && positions.All(p => p != null))
                    item.transform.position = GetUIPosition(positions, slot.Index, _layoutCount);
                return;
            }

            // Compact remaining rows into the ordinary host/client slots.
            // This also handles a small lobby containing non-contiguous IDs.
            var host = slot.Tab ? _tabHostPosition : _hostPosition;
            if (slot.Index == 0 && host != null)
                item.transform.position = host.position;
            else if (positions != null && positions.Length > 0)
            {
                var pos = positions[Mathf.Clamp(slot.Index - 1, 0, positions.Length - 1)];
                if (pos != null) item.transform.position = pos.position;
            }
        }

        static void RestoreStyles()
        {
            foreach (var style in _styles.Values) style.Restore();
            _styles.Clear();
        }

        // Keep the expanded array for sparse player IDs until leaving the lobby.
        static void RestoreSmallLobbyPreviews(LobbyController lc)
        {
            if (!_3dCached || lc == null || lc.previews == null) return;
            var ids = ActiveIds();
            var vanillaSlots = Enumerable.Range(0, _originalPreviews.Length)
                .Where(i => _originalPreviews[i] != null).ToArray();

            foreach (var preview in lc.previews)
            {
                if (preview == null) continue;
                preview.transform.DOKill();
                if (preview.previewObject != null) preview.previewObject.SetActive(false);
            }
            for (int slot = 0; slot < ids.Length && slot < vanillaSlots.Length; slot++)
            {
                int id = ids[slot];
                if (id < 0 || id >= lc.previews.Length || lc.previews[id] == null) continue;
                var preview = lc.previews[id];
                int vanilla = vanillaSlots[slot];
                preview.transform.position = _originalPreviewPositions[vanilla];
                preview.transform.localScale = _originalPreviewScales[vanilla];
                Traverse.Create(preview).Field("initialPosition").SetValue(preview.transform.position);
                if (preview.previewObject != null) preview.previewObject.SetActive(true);
            }
        }

        public static bool EnsurePreviewForRpc(int id)
        {
            var lc = LobbyController.Instance;
            if (lc == null || id < 0) return false;
            try { EnsurePreviewsExpanded(lc); }
            catch (Exception ex)
            {
                if (!_warnedPreviewRpc)
                {
                    _warnedPreviewRpc = true;
                    UISpawnAddonPlugin.Log.LogWarning("Preview RPC expansion failed: " + ex);
                }
            }
            return lc.previews != null && id < lc.previews.Length && lc.previews[id] != null;
        }

        public static void Reset()
        {
            RestoreStyles();
            _lastPairs.Clear();
            _slots.Clear();
            _layoutController = null;
            _layoutCount = 0;
            _customLayoutActive = false;
            _hadCustomLayout = false;

            var lc = LobbyController.Instance;
            // Do not destroy player list items or clear the game's dictionaries.
            // The new UpdatePlayerList owns their entire lifecycle.
            foreach (var clone in _clonedPreviews)
                if (clone != null) UnityEngine.Object.Destroy(clone.gameObject);
            _clonedPreviews.Clear();

            if (lc != null && _originalPreviews != null)
            {
                lc.previews = _originalPreviews;
                for (int i = 0; i < lc.previews.Length; i++)
                {
                    var preview = lc.previews[i];
                    if (preview == null) continue;
                    preview.transform.DOKill();
                    preview.transform.position = _originalPreviewPositions[i];
                    preview.transform.localScale = _originalPreviewScales[i];
                    Traverse.Create(preview).Field("initialPosition").SetValue(preview.transform.position);
                    if (preview.previewObject != null) preview.previewObject.SetActive(false);
                }
            }
            if (_pedestalsHidden) ShowPedestals();
            _originalPreviews = null;
            _originalPreviewPositions = null;
            _originalPreviewScales = null;
            _previewsExpanded = false;
            _pedestalsHidden = false;
            _3dCached = false;
        }
    }

    // ===== NEW LOBBY LIST LIFECYCLE =====
    [HarmonyPatch(typeof(LobbyController), "UpdatePlayerList")]
    static class UpdatePlayerListPatch
    {
        static bool _warned;

        static void Prefix(LobbyController __instance)
        {
            try
            {
                if (GridLayout.PlayerCount() > 4)
                    GridLayout.EnsurePreviewsExpanded(__instance);
            }
            catch (Exception ex)
            {
                if (_warned) return;
                _warned = true;
                UISpawnAddonPlugin.Log.LogWarning("Preview expansion failed: " + ex);
            }
        }

        [HarmonyPriority(Priority.Last)]
        static void Postfix(LobbyController __instance)
        {
            try { GridLayout.Synchronize(__instance); }
            catch (Exception ex)
            {
                if (_warned) return;
                _warned = true;
                UISpawnAddonPlugin.Log.LogWarning("Lobby grid synchronization failed: " + ex);
            }
        }
    }

    [HarmonyPatch(typeof(PlayerListItem), "Update")]
    static class PlayerListItemUpdatePatch
    {
        [HarmonyPriority(Priority.Last)]
        static void Postfix(PlayerListItem __instance)
        {
            GridLayout.PlaceItem(__instance);
        }
    }

    // ===== SPAWN PLAYER OFFSET =====
    [HarmonyPatch(typeof(PlayerManager), "SpawnPlayer", new Type[] { typeof(int), typeof(int), typeof(Vector3), typeof(Quaternion) })]
    static class SpawnPlayerOffsetPatch
    {
        static void Prefix(PlayerManager __instance, ref Vector3 position)
        {
            var ci = __instance.GetComponent<ClientInstance>();
            if (ci == null) return;
            float angle = ci.PlayerId * 36f * Mathf.Deg2Rad;
            position += new Vector3(Mathf.Cos(angle) * 0.5f, 0f, Mathf.Sin(angle) * 0.5f);
        }
    }

    // ===== EXPAND TEAM DROPDOWN ON START =====
    [HarmonyPatch(typeof(PlayerListItem), "Start")]
    static class ExpandTeamDropdownPatch
    {
        [HarmonyPriority(Priority.Last)]
        static void Postfix(PlayerListItem __instance)
        {
            int pc = GridLayout.PlayerCount();
            int configured = SteamLobby.Instance != null ? SteamLobby.Instance.maxPlayers : pc;
            int optionCount = Math.Max(4, Math.Max(pc, configured));

            // Always set plain numbers ("1", "2", ...) instead of vanilla "Team 1", "Team 2"
            var dd = Traverse.Create(__instance).Field("teamIdDropdown").GetValue<TMP_Dropdown>();
            if (dd != null)
            {
                dd.ClearOptions();
                var opts = new List<string>();
                for (int i = 1; i <= optionCount; i++) opts.Add(i.ToString());
                dd.AddOptions(opts);
                int teamId = ScoreManager.Instance != null ? ScoreManager.Instance.GetTeamId(__instance.PlayerIdNumber) : dd.value;
                if (teamId >= 0 && teamId < opts.Count) dd.SetValueWithoutNotify(teamId);
                dd.RefreshShownValue();
            }

            // Only apply grid layout styling for >4
            if (pc > 4)
                GridLayout.ApplyItemLayout(__instance, pc);
            GridLayout.PlaceItem(__instance);
        }
    }

    // ===== RESET ON LOBBY LEAVE =====
    [HarmonyPatch(typeof(SteamLobby), "LeaveLobby")]
    static class ResetOnLeavePatch
    {
        static void Prefix()
        {
            GridLayout.Reset();
            TabScreenScorePatch.Reset();
        }
    }

    // ===== FIX PREVIEW INITIAL POSITION =====
    [HarmonyPatch(typeof(AboubiPreviewLobby), "Start")]
    static class PreviewInitialPositionPatch
    {
        static void Postfix(AboubiPreviewLobby __instance)
        {
            Traverse.Create(__instance).Field("initialPosition").SetValue(__instance.transform.position);
        }
    }

    // ===== ENSURE PREVIEWS EXPANDED BEFORE RPC ACCESS =====
    // DressAboubi, RunIntoLobby, and MenuAnimation RPCs access previews[id].
    // Each installed replacement guard expands the array and checks bounds.
    [HarmonyPatch(typeof(ClientInstance), "RpcLogic___DressAboubiObservers_2497120398")]
    static class DressAboubiEnsurePreviewsPatch
    {
        static bool Prefix(int id)
        {
            return GridLayout.EnsurePreviewForRpc(id);
        }
    }

    [HarmonyPatch(typeof(ClientInstance), "RpcLogic___RunIntoLobby_3316948804")]
    static class RunIntoLobbyEnsurePreviewsPatch
    {
        static bool Prefix(int id)
        {
            return GridLayout.EnsurePreviewForRpc(id);
        }
    }

    [HarmonyPatch(typeof(ClientInstance), "RpcLogic___MenuAnimationObservers_1692629761")]
    static class MenuAnimationEnsurePreviewsPatch
    {
        static bool Prefix(int id)
        {
            return GridLayout.EnsurePreviewForRpc(id);
        }
    }

    // ===== CLEAN RESET ON LOBBY CREATE =====
    [HarmonyPatch(typeof(LobbyController), "Start")]
    static class LobbyControllerStartPatch
    {
        static void Postfix(LobbyController __instance)
        {
            if (LobbyController.Instance != __instance) return;
            GridLayout.Reset();
            TabScreenScorePatch.Reset();
        }
    }

    // ===== TAB SCREEN: PER-PLAYER SCORES (event-driven, not per-frame) =====
    [HarmonyPatch(typeof(TabScreen), "Update")]
    static class TabScreenScorePatch
    {
        static bool _vanillaHidden;
        static HashSet<int> _setupItems = new HashSet<int>();
        static Dictionary<int, TextMeshProUGUI> _scoreTexts = new Dictionary<int, TextMeshProUGUI>();
        static readonly List<KeyValuePair<GameObject, bool>> _hiddenObjects = new List<KeyValuePair<GameObject, bool>>();

        static void Postfix(TabScreen __instance)
        {
            if (PauseManager.Instance == null || PauseManager.Instance.inMainMenu || ScoreManager.Instance == null) return;

            // Hide vanilla score row once
            if (!_vanillaHidden)
            {
                var ts = Traverse.Create(__instance);
                HideVanillaScore(ts.Field("scoreOne").GetValue<TextMeshProUGUI>());
                HideVanillaScore(ts.Field("scoreTwo").GetValue<TextMeshProUGUI>());
                HideVanillaScore(ts.Field("scoreThree").GetValue<TextMeshProUGUI>());
                HideVanillaScore(ts.Field("scoreFour").GetValue<TextMeshProUGUI>());
                var s1 = ts.Field("scoreOne").GetValue<TextMeshProUGUI>();
                if (s1 != null)
                {
                    var parent = s1.transform.parent;
                    for (int i = 0; i < parent.childCount; i++)
                    {
                        var tmp = parent.GetChild(i).GetComponent<TextMeshProUGUI>();
                        if (tmp != null && tmp.text.ToLower().Contains("score"))
                            HideVanillaScore(tmp);
                    }
                }
                _vanillaHidden = true;
            }

            // One-time setup per tab item: hide ready text, create score text with initial value
            var lc = LobbyController.Instance;
            if (lc == null) return;
            var tabItems = GridLayout.GetTabItems(lc);
            foreach (int id in _scoreTexts.Where(pair => pair.Value == null).Select(pair => pair.Key).ToArray())
            {
                _scoreTexts.Remove(id);
                _setupItems.Remove(id);
            }
            _hiddenObjects.RemoveAll(pair => pair.Key == null);

            foreach (var item in tabItems)
            {
                if (item == null) continue;
                int id = item.GetInstanceID();
                if (_setupItems.Contains(id)) continue;
                _setupItems.Add(id);

                // Hide ready text — score replaces it
                if (item.PlayerReadyText != null)
                    HideObject(item.PlayerReadyText.gameObject);

                // Create score text once with current value
                var go = new GameObject("PlayerScore");
                go.transform.SetParent(item.transform, false);
                var st = go.AddComponent<TextMeshProUGUI>();
                st.fontSize = 30f;
                st.fontStyle = FontStyles.Bold;
                st.alignment = TextAlignmentOptions.Center;
                st.color = new Color(0f, 1f, 1f);
                var rt = st.GetComponent<RectTransform>();
                rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0.5f, 0.5f);
                rt.anchoredPosition = new Vector2(0f, 34f);
                rt.sizeDelta = new Vector2(150f, 40f);
                _scoreTexts[id] = st;

                int teamId = ScoreManager.Instance.GetTeamId(item.PlayerIdNumber);
                st.text = ScoreManager.Instance.GetPoints(teamId).ToString();
            }
        }

        /// <summary>
        /// Updates all score text values. Called from NextRoundCall (round end event only).
        /// </summary>
        public static void UpdateScores()
        {
            if (ScoreManager.Instance == null) return;
            var lc = LobbyController.Instance;
            if (lc == null) return;
            var tabItems = GridLayout.GetTabItems(lc);

            foreach (var item in tabItems)
            {
                if (item == null) continue;
                int id = item.GetInstanceID();
                if (_scoreTexts.TryGetValue(id, out var st) && st != null)
                {
                    int teamId = ScoreManager.Instance.GetTeamId(item.PlayerIdNumber);
                    st.text = ScoreManager.Instance.GetPoints(teamId).ToString();
                }
            }
        }

        static void HideVanillaScore(TextMeshProUGUI t)
        {
            if (t != null) HideObject(t.gameObject);
        }

        static void HideObject(GameObject go)
        {
            if (go == null) return;
            if (!_hiddenObjects.Any(entry => entry.Key == go))
                _hiddenObjects.Add(new KeyValuePair<GameObject, bool>(go, go.activeSelf));
            go.SetActive(false);
        }

        public static void Reset()
        {
            foreach (var text in _scoreTexts.Values)
                if (text != null) UnityEngine.Object.Destroy(text.gameObject);
            foreach (var entry in _hiddenObjects)
                if (entry.Key != null) entry.Key.SetActive(entry.Value);
            _hiddenObjects.Clear();
            _vanillaHidden = false;
            _setupItems.Clear();
            _scoreTexts.Clear();
        }
    }

    // ===== END ROUND SCREEN: SHOW ALL PLAYERS =====
    [HarmonyPatch(typeof(RoundManager), "NextRoundCall")]
    static class RoundManagerPatch
    {
        static List<GameObject> _extraObjects = new List<GameObject>();

        static void Postfix()
        {
            // Update tab screen scores on every round end (event-driven, not per-frame)
            TabScreenScorePatch.UpdateScores();
        }

        static bool Prefix(RoundManager __instance, int playerId, bool won, int winningTeamId)
        {
            int pc = SteamLobby.Instance.players.Count;
            if (pc <= 4) return true;

            // Expand arrays
            __instance.names = new string[pc];
            __instance.scores = new int[pc];
            __instance.players = new ClientInstance[pc];

            if (won) Settings.Instance.IncreaseRoundsWon();
            else Settings.Instance.IncreaseRoundsLost();

            for (int i = 0; i < pc; i++)
                __instance.players[i] = SteamLobby.Instance.players[i].GetComponent<ClientInstance>();
            for (int j = 0; j < pc; j++)
            {
                if (ClientInstance.playerInstances.TryGetValue(j, out var value))
                    __instance.names[j] = value.PlayerName;
                else
                    __instance.names[j] = "";
            }
            for (int k = 0; k < pc; k++)
                __instance.scores[k] = ScoreManager.Instance.GetPoints(ScoreManager.Instance.GetTeamId(k));

            __instance.InterfaceSetupCoroutine = ExtendedInterfaceSetup(__instance, playerId, won, winningTeamId, pc);
            __instance.StartCoroutine(__instance.InterfaceSetupCoroutine);
            return false;
        }

        static IEnumerator ExtendedInterfaceSetup(RoundManager rm, int playerId, bool won, int winningTeamId, int pc)
        {
            var t = Traverse.Create(rm);
            PauseManager.Instance.onEndRoundScreen = true;
            yield return null;

            // Clean up previous extras
            foreach (var obj in _extraObjects)
                if (obj != null) UnityEngine.Object.Destroy(obj);
            _extraObjects.Clear();

            var container = t.Field("container").GetValue<GameObject>();
            var background = t.Field("background").GetValue<GameObject>();
            var winText = t.Field("winText").GetValue<TextMeshProUGUI>();
            var selfPlusOne = t.Field("selfPlusOne").GetValue<GameObject>();
            var enemyPlusOne = t.Field("enemyPlusOne").GetValue<GameObject[]>();
            var tweenTime = t.Field("tweenTime").GetValue<float>();

            selfPlusOne.transform.localScale = Vector3.zero;
            for (int i = 0; i < enemyPlusOne.Length; i++)
                enemyPlusOne[i].transform.localScale = Vector3.zero;

            // Play win/lose sound via reflection (avoids AudioClip compile dependency)
            var clipField = won ? "winClip" : "loseClip";
            var clip = t.Field(clipField).GetValue<UnityEngine.Object>();
            if (clip != null)
                AccessTools.Method(typeof(SoundManager), "PlaySound").Invoke(SoundManager.Instance, new object[] { clip });

            container.transform.localScale = Vector3.one;
            background.transform.localScale = Vector3.one;

            // Win/defeat text
            winText.color = won ? t.Field("winColor").GetValue<Color>() : t.Field("loseColor").GetValue<Color>();
            winText.text = won ? "victory" : "defeat";

            // Hide vanilla Score_Three through Score_Six (they only support 4 players)
            t.Field("nextRoundImageThree").GetValue<Transform>().localScale = Vector3.zero;
            t.Field("nextRoundImageFour").GetValue<Transform>().localScale = Vector3.zero;
            t.Field("nextRoundImageFive").GetValue<Transform>().localScale = Vector3.zero;
            t.Field("nextRoundImageSix").GetValue<Transform>().localScale = Vector3.zero;

            // Tween victory/round text panels
            var imgOne = t.Field("nextRoundImageOne").GetValue<Transform>();
            var imgTwo = t.Field("nextRoundImageTwo").GetValue<Transform>();

            var swooshClips = t.Field("swooshClip").GetValue<UnityEngine.Object[]>();
            if (swooshClips != null && swooshClips.Length > 0)
                AccessTools.Method(typeof(SoundManager), "PlaySound").Invoke(SoundManager.Instance, new object[] { swooshClips[0] });
            imgOne.DOMove(t.Field("nextRoundImageOneActivePos").GetValue<Transform>().position, tweenTime).SetEase(Ease.OutSine);
            imgTwo.DOMove(t.Field("nextRoundImageTwoActivePos").GetValue<Transform>().position, tweenTime).SetEase(Ease.OutSine);

            // Gather active player IDs
            var playerIds = new List<int>();
            for (int i = 0; i < pc; i++)
                if (ClientInstance.playerInstances.ContainsKey(i)) playerIds.Add(i);

            // Create 2-column layout for all players
            int halfCount = (playerIds.Count + 1) / 2;
            var scoreTextMap = new Dictionary<int, TextMeshProUGUI>();

            for (int idx = 0; idx < playerIds.Count; idx++)
            {
                int pid = playerIds[idx];
                int col = idx < halfCount ? 0 : 1;
                int row = idx < halfCount ? idx : idx - halfCount;
                float xBase = col == 0 ? -250f : 250f;
                float yBase = 120f - row * 70f;

                // Name
                var nameGo = new GameObject($"RoundEndName_{pid}");
                nameGo.transform.SetParent(container.transform, false);
                var nameText = nameGo.AddComponent<TextMeshProUGUI>();
                nameText.text = pid == playerId ? rm.names[pid].ToLower() : rm.names[pid];
                nameText.fontSize = pid == playerId ? 34f : 30f;
                nameText.fontStyle = pid == playerId ? FontStyles.Bold : FontStyles.Normal;
                nameText.alignment = TextAlignmentOptions.Center;
                nameText.color = Color.white;
                var nameRt = nameText.GetComponent<RectTransform>();
                nameRt.anchorMin = nameRt.anchorMax = nameRt.pivot = new Vector2(0.5f, 0.5f);
                nameRt.anchoredPosition = new Vector2(xBase, yBase);
                nameRt.sizeDelta = new Vector2(400f, 40f);
                _extraObjects.Add(nameGo);

                // Score (show pre-increment for winning team)
                var scoreGo = new GameObject($"RoundEndScore_{pid}");
                scoreGo.transform.SetParent(container.transform, false);
                var scoreText = scoreGo.AddComponent<TextMeshProUGUI>();
                bool isWinTeam = ScoreManager.Instance.GetTeamId(pid) == winningTeamId;
                int preScore = isWinTeam ? Math.Max(0, rm.scores[pid] - 1) : rm.scores[pid];
                scoreText.text = preScore.ToString();
                scoreText.fontSize = 26f;
                scoreText.alignment = TextAlignmentOptions.Center;
                scoreText.color = new Color(0f, 1f, 1f);
                var scoreRt = scoreText.GetComponent<RectTransform>();
                scoreRt.anchorMin = scoreRt.anchorMax = scoreRt.pivot = new Vector2(0.5f, 0.5f);
                scoreRt.anchoredPosition = new Vector2(xBase, yBase - 32f);
                scoreRt.sizeDelta = new Vector2(100f, 30f);
                scoreTextMap[pid] = scoreText;
                _extraObjects.Add(scoreGo);
            }

            // +1 animation timing
            yield return new WaitForSeconds(0.75f);
            var plusClip = t.Field("plusOneClip").GetValue<UnityEngine.Object>();
            if (plusClip != null)
                AccessTools.Method(typeof(SoundManager), "PlaySound").Invoke(SoundManager.Instance, new object[] { plusClip });

            yield return new WaitForSeconds(1.0f);

            // Update to final scores
            foreach (var kvp in scoreTextMap)
            {
                if (kvp.Key < rm.scores.Length)
                    kvp.Value.text = rm.scores[kvp.Key].ToString();
            }

            yield return new WaitForSeconds(1.25f);
            if (swooshClips != null && swooshClips.Length > 1)
                AccessTools.Method(typeof(SoundManager), "PlaySound").Invoke(SoundManager.Instance, new object[] { swooshClips[1] });
            imgOne.DOMove(t.Field("nextRoundImageOneRestPos").GetValue<Transform>().position, tweenTime).SetEase(Ease.OutSine);
            imgTwo.DOMove(t.Field("nextRoundImageTwoRestPos").GetValue<Transform>().position, tweenTime).SetEase(Ease.OutSine);

            yield return new WaitForSeconds(1f);
            container.transform.localScale = Vector3.zero;
            background.transform.localScale = Vector3.zero;

            foreach (var obj in _extraObjects)
                if (obj != null) UnityEngine.Object.Destroy(obj);
            _extraObjects.Clear();

            SceneMotor.Instance.ShowLoadingScreen();
            PauseManager.Instance.onEndRoundScreen = false;
        }
    }

    // ===== VICTORY SCREEN: SHOW ALL PLAYERS =====
    [HarmonyPatch(typeof(VictoryMenuUI), "Start")]
    static class VictoryMenuUIPatch
    {
        static bool Prefix(VictoryMenuUI __instance)
        {
            int pc = 0;
            if (SteamLobby.Instance?.players != null)
                pc = SteamLobby.Instance.players.Count;
            if (pc <= 4) return true;

            var t = Traverse.Create(__instance);
            var positionCell = t.Field("positionCell").GetValue<GameObject>();
            var cellParent = t.Field("cellParent").GetValue<GameObject>();
            var victoryDefeatText = t.Field("victoryDefeatText").GetValue<TMP_Text>();
            var victoryColor = t.Field("victoryColor").GetValue<Color>();
            var defeatColor = t.Field("defeatColor").GetValue<Color>();

            // Sort teams by points (descending)
            var teamIds = new List<int>(ScoreManager.Instance.TeamIdToPlayerIds.Keys);
            teamIds.Sort((a, b) => ScoreManager.Instance.GetPoints(b).CompareTo(ScoreManager.Instance.GetPoints(a)));

            int num = 0;
            int winningTeamIdx = -1;
            for (int ti = 0; ti < teamIds.Count; ti++)
            {
                int teamId = teamIds[ti];
                int points = ScoreManager.Instance.GetPoints(teamId);
                var playerIds = ScoreManager.Instance.GetPlayerIdsForTeam(teamId);
                foreach (int pid in playerIds)
                {
                    // Try playerInstances first, fall back to SteamLobby players
                    string playerName = "";
                    ulong steamId = 0;
                    if (ClientInstance.playerInstances.TryGetValue(pid, out var ci))
                    {
                        playerName = ci.PlayerName;
                        steamId = ci.PlayerSteamID;
                    }
                    else
                    {
                        // Try to find from SteamLobby players list
                        if (SteamLobby.Instance?.players != null)
                        {
                            foreach (var p in SteamLobby.Instance.players)
                            {
                                var c = p.GetComponent<ClientInstance>();
                                if (c != null && c.PlayerId == pid)
                                {
                                    playerName = c.PlayerName;
                                    steamId = c.PlayerSteamID;
                                    break;
                                }
                            }
                        }
                        if (string.IsNullOrEmpty(playerName)) continue;
                    }

                    var cell = UnityEngine.Object.Instantiate(positionCell, cellParent.transform);
                    cell.SetActive(true);

                    // Two-column layout for many players
                    int col = num < (pc + 1) / 2 ? 0 : 1;
                    int row = num < (pc + 1) / 2 ? num : num - (pc + 1) / 2;
                    cell.transform.localPosition = new Vector3(col * 6f - 3f, row * -3f, 0f);

                    num++;
                    bool isFirst = ti == 0;
                    cell.transform.GetChild(0).gameObject.SetActive(isFirst);
                    cell.transform.GetChild(1).GetComponent<TMP_Text>().text = VictoryMenuUI.ToOrdinal(num);
                    cell.transform.GetChild(2).GetComponent<TMP_Text>().text = playerName;
                    cell.transform.GetChild(3).GetComponent<TMP_Text>().text = "Won " + points + " rounds!";

                    if (steamId != 0)
                    {
                        int avatar = SteamFriends.GetLargeFriendAvatar((CSteamID)steamId);
                        var tex = GetSteamImage(avatar);
                        if (tex != null)
                            cell.transform.GetChild(4).GetChild(0).GetComponent<UnityEngine.UI.RawImage>().texture = tex;
                    }

                    if (winningTeamIdx < 0) winningTeamIdx = teamId;
                }
            }

            Settings.Instance.IncreaseGamesPlayed();
            int localTeam = ScoreManager.Instance.GetTeamId(LobbyController.Instance.LocalPlayerController.PlayerId);
            if (localTeam == winningTeamIdx)
            {
                Settings.Instance.IncreaseGamesWon();
                victoryDefeatText.color = victoryColor;
                victoryDefeatText.text = "Victory";
            }
            else
            {
                Settings.Instance.IncreaseGamesLost();
                victoryDefeatText.color = defeatColor;
                victoryDefeatText.text = "Defeat";
            }

            return false;
        }

        static Texture2D GetSteamImage(int iImage)
        {
            if (!SteamUtils.GetImageSize(iImage, out var w, out var h)) return null;
            byte[] data = new byte[w * h * 4];
            if (!SteamUtils.GetImageRGBA(iImage, data, (int)(w * h * 4))) return null;
            var tex = new Texture2D((int)w, (int)h, TextureFormat.RGBA32, false, true);
            tex.LoadRawTextureData(data);
            tex.Apply();
            return tex;
        }
    }
}