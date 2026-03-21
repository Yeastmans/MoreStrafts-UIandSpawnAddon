using BepInEx;
using HarmonyLib;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using FishNet;
using FishNet.Object;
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
            harmony.PatchAll();

            // Remove moreStrafts' PlayerListItem.Update prefix — it fights our positioning for 5+ players
            var updateMethod = AccessTools.Method(typeof(PlayerListItem), "Update");
            if (updateMethod != null)
                harmony.Unpatch(updateMethod, HarmonyPatchType.Prefix, "com.nitrogenia.morestrafts");

            // Remove moreStrafts' RemoveExtraPlayerItem prefix — it removes by index, we remove by ConnectionID
            var removeExtraMethod = AccessTools.Method(typeof(LobbyController), "RemoveExtraPlayerItem");
            if (removeExtraMethod != null)
                harmony.Unpatch(removeExtraMethod, HarmonyPatchType.Prefix, "com.nitrogenia.morestrafts");

            // Remove moreStrafts' CreateClientPlayerItem prefix — we handle our own item creation for 5+
            var createClientMethod = AccessTools.Method(typeof(LobbyController), "CreateClientPlayerItem");
            if (createClientMethod != null)
                harmony.Unpatch(createClientMethod, HarmonyPatchType.Prefix, "com.nitrogenia.morestrafts");

            // Remove moreStrafts' RPC guards — they block cosmetics/animations for id >= previews.Length
            // Our addon expands previews to 10, so these guards are unnecessary and cause missing players
            var dressMethod = AccessTools.Method(typeof(ClientInstance), "RpcLogic___DressAboubiObservers_2497120398");
            if (dressMethod != null)
                harmony.Unpatch(dressMethod, HarmonyPatchType.Prefix, "com.nitrogenia.morestrafts");

            var runIntoMethod = AccessTools.Method(typeof(ClientInstance), "RpcLogic___RunIntoLobby_3316948804");
            if (runIntoMethod != null)
                harmony.Unpatch(runIntoMethod, HarmonyPatchType.Prefix, "com.nitrogenia.morestrafts");

            var menuAnimMethod = AccessTools.Method(typeof(ClientInstance), "RpcLogic___MenuAnimationObservers_1692629761");
            if (menuAnimMethod != null)
                harmony.Unpatch(menuAnimMethod, HarmonyPatchType.Prefix, "com.nitrogenia.morestrafts");

            Logger.LogInfo("MoreStrafts UI and Spawn Fixes Addon v2.0.0 loaded!");
        }
    }

    public static class GridLayout
    {
        static bool _previewsExpanded;
        static bool _pedestalsHidden;
        static bool _customLayoutActive;
        static int _lastPreviewCount;
        static HashSet<int> _laidOut = new HashSet<int>();
        static AboubiPreviewLobby[] _originalPreviews;

        // 3D preview cached values (set once per game session, never reset)
        static bool _3dCached;
        static float _3dMinX, _3dMaxX, _3dBaseY, _3dBaseZ;
        static float _3dColSpacing;
        static Vector3[] _originalPreviewPositions;

        public static bool IsCustomLayoutActive() => _customLayoutActive;

        /// <summary>
        /// Returns actual player count from Steam + FishNet.
        /// </summary>
        public static int PlayerCount()
        {
            int count = 0;
            try
            {
                if (SteamLobby.Instance?.players != null)
                    count = SteamLobby.Instance.players.Count;
                var id = new CSteamID(SteamLobby.Instance.CurrentLobbyID);
                if (id.IsValid())
                {
                    int n = SteamMatchmaking.GetNumLobbyMembers(id);
                    if (n > count) count = n;
                }
            }
            catch { }
            return count;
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

        /// <summary>
        /// Applies grid layout styling to a PlayerListItem once.
        /// </summary>
        public static void ApplyItemLayout(PlayerListItem item, int playerCount)
        {
            int id = item.GetInstanceID();
            if (_laidOut.Contains(id)) return;
            _laidOut.Add(id);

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
                for (int i = 1; i <= playerCount; i++) opts.Add(i.ToString());
                dd.AddOptions(opts);
                int teamId = ScoreManager.Instance.GetTeamId(item.PlayerIdNumber);
                if (teamId >= 0 && teamId < opts.Count) dd.value = teamId;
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

            AboubiPreviewLobby template = null;

            if (!_3dCached)
            {
                _3dMinX = float.MaxValue; _3dMaxX = float.MinValue;
                _originalPreviewPositions = new Vector3[previews.Length];
                for (int i = 0; i < previews.Length; i++)
                {
                    if (previews[i] != null)
                    {
                        var p = previews[i].transform.position;
                        _originalPreviewPositions[i] = p;
                        if (p.x < _3dMinX) _3dMinX = p.x;
                        if (p.x > _3dMaxX) _3dMaxX = p.x;
                        _3dBaseY = p.y;
                        _3dBaseZ = p.z;
                    }
                }
                _3dColSpacing = (_3dMaxX - _3dMinX) / 4f;
                _3dCached = true;
            }

            for (int i = 0; i < previews.Length; i++)
                if (previews[i] != null && template == null) template = previews[i];
            if (template == null) return;

            // Save original array so Reset() can restore it
            _originalPreviews = (AboubiPreviewLobby[])previews.Clone();

            var expanded = new AboubiPreviewLobby[10];
            for (int i = 0; i < 10; i++)
            {
                if (i < previews.Length && previews[i] != null)
                    expanded[i] = previews[i];
                else
                {
                    var go = UnityEngine.Object.Instantiate(template.gameObject, template.transform.parent);
                    go.name = $"LobbyPreview_P{i}";
                    expanded[i] = go.GetComponent<AboubiPreviewLobby>();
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
            if (lc == null || lc.previews == null) return;

            // Get sorted list of active player IDs
            var activeIds = new List<int>();
            var mgr = SteamLobby.Instance;
            if (mgr?.players != null)
            {
                foreach (var player in mgr.players)
                {
                    var ci = player.GetComponent<ClientInstance>();
                    if (ci != null) activeIds.Add(ci.PlayerId);
                }
            }
            activeIds.Sort();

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
            for (int slot = 0; slot < activeIds.Count; slot++)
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

            _lastPreviewCount = pc;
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

        /// <summary>
        /// Removes items for disconnected players, then repositions all remaining items.
        /// Called from RemovePlayerItem and RemoveExtraPlayerItem patches.
        /// </summary>
        public static void CleanupAndRelayout(LobbyController lc)
        {
            var items = Traverse.Create(lc).Field("PlayerListItems").GetValue<List<PlayerListItem>>();
            var tabItems = Traverse.Create(lc).Field("PlayerListItemsTab").GetValue<List<PlayerListItem>>();
            var mgr = Traverse.Create(lc).Field("manager").GetValue<SteamLobby>();
            if (items == null || mgr?.players == null) return;

            // Remove disconnected items by ConnectionID
            RemoveDisconnected(items, mgr.players);
            if (tabItems != null) RemoveDisconnected(tabItems, mgr.players);

            // Use FishNet player count directly — Steam lobby count may lag on disconnects
            int pc = mgr.players.Count;

            // If dropped to <=4, revert to vanilla
            if (pc <= 4)
            {
                RevertToVanilla(lc);
                return;
            }

            // Relayout remaining items with compacted sequential indices
            _laidOut.Clear();
            RelayoutItems(items, lc.clientPosition, pc);
            if (tabItems != null) RelayoutItems(tabItems, lc.tabclientPosition, pc);

            // Update previews for new count
            RepositionPreviews(lc, pc);
        }

        static void RemoveDisconnected(List<PlayerListItem> items, List<NetworkObject> players)
        {
            for (int i = items.Count - 1; i >= 0; i--)
            {
                var item = items[i];
                if (item == null || !players.Any(p =>
                {
                    var ci = p.GetComponent<ClientInstance>();
                    return ci != null && ci.ConnectionID == item.ConnectionID;
                }))
                {
                    if (item != null) UnityEngine.Object.Destroy(item.gameObject);
                    items.RemoveAt(i);
                }
            }
        }

        /// <summary>
        /// Sorts items by PlayerIdNumber and positions them in compacted grid slots.
        /// </summary>
        static void RelayoutItems(List<PlayerListItem> items, Transform[] positions, int pc)
        {
            var sorted = items.Where(i => i != null).OrderBy(i => i.PlayerIdNumber).ToList();
            for (int i = 0; i < sorted.Count; i++)
            {
                ApplyItemLayout(sorted[i], pc);
                sorted[i].transform.position = GetUIPosition(positions, i, pc);
            }
        }

        /// <summary>
        /// Full relayout of all items + previews. Called after join events.
        /// </summary>
        public static void FullRelayout(LobbyController lc)
        {
            int pc = PlayerCount();
            if (pc <= 4) return;
            _customLayoutActive = true;

            var items = Traverse.Create(lc).Field("PlayerListItems").GetValue<List<PlayerListItem>>();
            var tabItems = Traverse.Create(lc).Field("PlayerListItemsTab").GetValue<List<PlayerListItem>>();

            _laidOut.Clear();
            if (items != null) RelayoutItems(items, lc.clientPosition, pc);
            if (tabItems != null) RelayoutItems(tabItems, lc.tabclientPosition, pc);

            EnsurePreviewsExpanded(lc);
            RepositionPreviews(lc, pc);
            HidePedestals();
        }

        public static void RevertToVanilla(LobbyController lc)
        {
            var items = Traverse.Create(lc).Field("PlayerListItems").GetValue<List<PlayerListItem>>();
            var tabItems = Traverse.Create(lc).Field("PlayerListItemsTab").GetValue<List<PlayerListItem>>();

            if (items != null)
            {
                foreach (var item in items)
                    if (item != null) UnityEngine.Object.Destroy(item.gameObject);
                items.Clear();
            }
            if (tabItems != null)
            {
                foreach (var item in tabItems)
                    if (item != null) UnityEngine.Object.Destroy(item.gameObject);
                tabItems.Clear();
            }

            lc.PlayerItemCreated = false;
            _customLayoutActive = false;
            _laidOut.Clear();
            _lastPreviewCount = 0;

            // Restore previews using active player IDs (handles non-contiguous IDs like 0,1,3,4)
            if (_3dCached && lc.previews != null)
            {
                var activeIds = new List<int>();
                var mgr = SteamLobby.Instance;
                if (mgr?.players != null)
                {
                    foreach (var player in mgr.players)
                    {
                        var ci = player.GetComponent<ClientInstance>();
                        if (ci != null) activeIds.Add(ci.PlayerId);
                    }
                }
                activeIds.Sort();

                // Deactivate all first
                for (int i = 0; i < lc.previews.Length; i++)
                {
                    if (lc.previews[i] == null) continue;
                    lc.previews[i].transform.DOKill();
                    if (lc.previews[i].previewObject != null)
                        lc.previews[i].previewObject.SetActive(false);
                }

                // Position active players' previews at their original vanilla positions
                for (int slot = 0; slot < activeIds.Count && slot < 4; slot++)
                {
                    int playerId = activeIds[slot];
                    if (playerId < 0 || playerId >= lc.previews.Length) continue;
                    var preview = lc.previews[playerId];
                    if (preview == null) continue;

                    // Use exact original position for this preview's slot
                    Vector3 pos;
                    if (_originalPreviewPositions != null && playerId < _originalPreviewPositions.Length)
                        pos = _originalPreviewPositions[playerId];
                    else
                    {
                        float t = activeIds.Count <= 1 ? 0.5f : slot / (float)(activeIds.Count - 1);
                        float x = Mathf.Lerp(_3dMinX, _3dMaxX, t);
                        pos = new Vector3(x, _3dBaseY, _3dBaseZ);
                    }
                    preview.transform.position = pos;
                    preview.transform.localScale = Vector3.one;
                    Traverse.Create(preview).Field("initialPosition").SetValue(pos);
                    if (preview.previewObject != null)
                        preview.previewObject.SetActive(true);
                }
            }

            ShowPedestals();

            // Force immediate item recreation instead of waiting for next UpdatePlayerList
            var updateMethod = AccessTools.Method(typeof(LobbyController), "UpdatePlayerList");
            if (updateMethod != null) updateMethod.Invoke(lc, null);
        }

        public static void Reset()
        {
            var lc = LobbyController.Instance;
            if (lc != null)
            {
                // Destroy all player list items
                var items = Traverse.Create(lc).Field("PlayerListItems").GetValue<List<PlayerListItem>>();
                var tabItems = Traverse.Create(lc).Field("PlayerListItemsTab").GetValue<List<PlayerListItem>>();
                if (items != null)
                {
                    foreach (var item in items)
                        if (item != null) UnityEngine.Object.Destroy(item.gameObject);
                    items.Clear();
                }
                if (tabItems != null)
                {
                    foreach (var item in tabItems)
                        if (item != null) UnityEngine.Object.Destroy(item.gameObject);
                    tabItems.Clear();
                }
                lc.PlayerItemCreated = false;

                // Destroy cloned preview objects and restore original array
                if (_originalPreviews != null && lc.previews != null)
                {
                    for (int i = _originalPreviews.Length; i < lc.previews.Length; i++)
                        if (lc.previews[i] != null) UnityEngine.Object.Destroy(lc.previews[i].gameObject);
                    lc.previews = _originalPreviews;
                }

                // Reset ALL preview transforms to exact vanilla positions
                if (lc.previews != null)
                {
                    for (int i = 0; i < lc.previews.Length; i++)
                    {
                        if (lc.previews[i] == null) continue;
                        lc.previews[i].transform.DOKill();
                        lc.previews[i].transform.localScale = Vector3.one;
                        if (_originalPreviewPositions != null && i < _originalPreviewPositions.Length)
                        {
                            var pos = _originalPreviewPositions[i];
                            lc.previews[i].transform.position = pos;
                            Traverse.Create(lc.previews[i]).Field("initialPosition").SetValue(pos);
                        }
                        if (lc.previews[i].previewObject != null)
                            lc.previews[i].previewObject.SetActive(false);
                    }
                }

                ShowPedestals();
            }

            _originalPreviews = null;
            _previewsExpanded = false;
            _pedestalsHidden = false;
            _customLayoutActive = false;
            _lastPreviewCount = 0;
            _laidOut.Clear();
        }
    }

    // ===== EARLY PREVIEW EXPANSION (before RPCs fire) =====
    [HarmonyPatch(typeof(LobbyController), "UpdatePlayerList")]
    static class UpdatePlayerListPatch
    {
        static void Prefix(LobbyController __instance)
        {
            int pc = GridLayout.PlayerCount();
            if (pc > 4)
                GridLayout.EnsurePreviewsExpanded(__instance);
            else if (GridLayout.IsCustomLayoutActive())
                GridLayout.Reset(); // Clean up stale state from previous >4 session
        }
    }

    // ===== CREATE HOST PLAYER ITEM =====
    [HarmonyPatch(typeof(LobbyController), "CreateHostPlayerItem")]
    static class CreateHostPlayerItemPatch
    {
        static bool Prefix(LobbyController __instance)
        {
            if (GridLayout.PlayerCount() <= 4) return true;

            var items = Traverse.Create(__instance).Field("PlayerListItems").GetValue<List<PlayerListItem>>();
            var tabItems = Traverse.Create(__instance).Field("PlayerListItemsTab").GetValue<List<PlayerListItem>>();
            var mgr = Traverse.Create(__instance).Field("manager").GetValue<SteamLobby>();
            var tabScreen = Traverse.Create(__instance).Field("tabScreen").GetValue<Transform>();
            int pc = GridLayout.PlayerCount();

            foreach (var player in mgr.players)
            {
                var ci = player.GetComponent<ClientInstance>();
                if (ci == null) continue;

                var go = UnityEngine.Object.Instantiate(__instance.PlayerListItemPrefab);
                var comp = go.GetComponent<PlayerListItem>();
                comp.PlayerName = ci.PlayerName;
                comp.ConnectionID = ci.ConnectionID;
                comp.PlayerIdNumber = ci.PlayerId;
                comp.PlayerSteamID = ci.PlayerSteamID;
                comp.Ready = ci.Ready;
                comp.SetPlayerValues();
                go.transform.SetParent(__instance.PlayerListViewContent.transform);
                go.transform.localScale = Vector3.one;
                items.Add(comp);

                var go2 = UnityEngine.Object.Instantiate(__instance.PlayerListItemPrefab);
                var comp2 = go2.GetComponent<PlayerListItem>();
                comp2.PlayerName = ci.PlayerName;
                comp2.ConnectionID = ci.ConnectionID;
                comp2.PlayerIdNumber = ci.PlayerId;
                comp2.PlayerSteamID = ci.PlayerSteamID;
                comp2.Ready = ci.Ready;
                comp2.SetPlayerValues();
                go2.transform.SetParent(tabScreen);
                go2.transform.localScale = Vector3.one;
                tabItems.Add(comp2);
            }

            __instance.PlayerItemCreated = true;
            GridLayout.FullRelayout(__instance);

            return false;
        }
    }

    // ===== CREATE CLIENT PLAYER ITEM (new player joins) =====
    [HarmonyPatch(typeof(LobbyController), "CreateClientPlayerItem")]
    static class CreateClientPlayerItemPatch
    {
        static bool Prefix(LobbyController __instance)
        {
            if (GridLayout.PlayerCount() <= 4) return true;

            var items = Traverse.Create(__instance).Field("PlayerListItems").GetValue<List<PlayerListItem>>();
            var tabItems = Traverse.Create(__instance).Field("PlayerListItemsTab").GetValue<List<PlayerListItem>>();
            var mgr = Traverse.Create(__instance).Field("manager").GetValue<SteamLobby>();
            var tabScreen = Traverse.Create(__instance).Field("tabScreen").GetValue<Transform>();

            foreach (var player in mgr.players)
            {
                var ci = player.GetComponent<ClientInstance>();
                if (ci == null) continue;

                if (!items.Any(b => b.ConnectionID == player.Owner.ClientId))
                {
                    var go = UnityEngine.Object.Instantiate(__instance.PlayerListItemPrefab);
                    var comp = go.GetComponent<PlayerListItem>();
                    comp.PlayerName = ci.PlayerName;
                    comp.ConnectionID = ci.ConnectionID;
                    comp.PlayerIdNumber = ci.PlayerId;
                    comp.PlayerSteamID = ci.PlayerSteamID;
                    comp.Ready = ci.Ready;
                    comp.SetPlayerValues();
                    go.transform.SetParent(__instance.PlayerListViewContent.transform);
                    go.transform.localScale = Vector3.one;
                    items.Add(comp);
                }

                if (!tabItems.Any(b => b.ConnectionID == player.Owner.ClientId))
                {
                    var go = UnityEngine.Object.Instantiate(__instance.PlayerListItemPrefab);
                    var comp = go.GetComponent<PlayerListItem>();
                    comp.PlayerName = ci.PlayerName;
                    comp.ConnectionID = ci.ConnectionID;
                    comp.PlayerIdNumber = ci.PlayerId;
                    comp.PlayerSteamID = ci.PlayerSteamID;
                    comp.Ready = ci.Ready;
                    comp.SetPlayerValues();
                    go.transform.SetParent(tabScreen);
                    go.transform.localScale = Vector3.one;
                    tabItems.Add(comp);
                }
            }

            GridLayout.FullRelayout(__instance);

            return false;
        }
    }

    // ===== REMOVE PLAYER ITEM (player leave) =====
    [HarmonyPatch(typeof(LobbyController), "RemovePlayerItem")]
    static class RemovePlayerItemPatch
    {
        static bool Prefix(LobbyController __instance)
        {
            // If we never entered custom layout, let vanilla handle it
            if (!GridLayout.IsCustomLayoutActive()) return true;
            // Always go through our cleanup — handles both >4 relayout and <=4 revert
            GridLayout.CleanupAndRelayout(__instance);
            return false;
        }
    }

    // ===== REMOVE EXTRA PLAYER ITEMS =====
    [HarmonyPatch(typeof(LobbyController), "RemoveExtraPlayerItem")]
    static class RemoveExtraPlayerItemPatch
    {
        static bool Prefix(LobbyController __instance)
        {
            if (!GridLayout.IsCustomLayoutActive()) return true;
            GridLayout.CleanupAndRelayout(__instance);
            return false;
        }
    }

    // ===== PLAYER LIST ITEM UPDATE =====
    // We unpatched moreStrafts' Update, so we handle cosmetic button + dropdown for ALL counts.
    [HarmonyPatch(typeof(PlayerListItem), "Update")]
    static class PlayerListItemUpdatePatch
    {
        static bool Prefix(PlayerListItem __instance)
        {
            var t = Traverse.Create(__instance);

            // Cosmetic button visibility (moreStrafts handled this before we unpatched it)
            var cosmeticButton = t.Field("cosmeticbutton").GetValue<GameObject>();
            var pauseManager = t.Field("pauseManager").GetValue<PauseManager>();
            if (cosmeticButton != null && pauseManager != null)
                cosmeticButton.transform.localScale = pauseManager.inMainMenu ? Vector3.one : Vector3.zero;

            // Team dropdown visibility + interactability
            var gameManager = t.Field("gameManager").GetValue<GameManager>();
            var teamIdDropdown = t.Field("teamIdDropdown").GetValue<TMP_Dropdown>();
            if (gameManager != null && teamIdDropdown != null)
            {
                bool playingTeams = Traverse.Create(gameManager).Field("playingTeams").GetValue<bool>();
                teamIdDropdown.gameObject.SetActive(playingTeams);

                bool isTabScreen = __instance.transform.parent.gameObject.name == "-- TAB SCREEN --";
                if (InstanceFinder.NetworkManager.IsServer)
                    teamIdDropdown.interactable = !isTabScreen;
                else
                {
                    var localSteamId = t.Field("localSteamId").GetValue<ulong>();
                    if (localSteamId == __instance.PlayerSteamID)
                        teamIdDropdown.interactable = !isTabScreen;
                }
            }

            // <=4 and not in custom layout: let vanilla handle positioning
            if (GridLayout.PlayerCount() <= 4 && !GridLayout.IsCustomLayoutActive()) return true;

            // >4: skip vanilla (crashes on clientPosition[PlayerId-1])
            return false;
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
        static void Postfix(PlayerListItem __instance)
        {
            int pc = GridLayout.PlayerCount();
            int optionCount = Math.Max(pc, 4);

            // Always set plain numbers ("1", "2", ...) instead of vanilla "Team 1", "Team 2"
            var dd = Traverse.Create(__instance).Field("teamIdDropdown").GetValue<TMP_Dropdown>();
            if (dd != null)
            {
                dd.ClearOptions();
                var opts = new List<string>();
                for (int i = 1; i <= optionCount; i++) opts.Add(i.ToString());
                dd.AddOptions(opts);
                int teamId = ScoreManager.Instance.GetTeamId(__instance.PlayerIdNumber);
                if (teamId >= 0 && teamId < opts.Count) dd.value = teamId;
                dd.RefreshShownValue();
            }

            // Only apply grid layout styling for >4
            if (pc > 4)
                GridLayout.ApplyItemLayout(__instance, pc);
        }
    }

    // ===== RESET ON LOBBY LEAVE =====
    [HarmonyPatch(typeof(SteamLobby), "LeaveLobby")]
    static class ResetOnLeavePatch
    {
        static void Prefix()
        {
            GridLayout.Reset();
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
    // We unpatched moreStrafts' guards, so vanilla code runs — but it will crash
    // if previews isn't expanded yet. This prefix ensures expansion before access.
    [HarmonyPatch(typeof(ClientInstance), "RpcLogic___DressAboubiObservers_2497120398")]
    static class DressAboubiEnsurePreviewsPatch
    {
        static void Prefix(int id)
        {
            if (LobbyController.Instance != null)
                GridLayout.EnsurePreviewsExpanded(LobbyController.Instance);
        }
    }

    [HarmonyPatch(typeof(ClientInstance), "RpcLogic___RunIntoLobby_3316948804")]
    static class RunIntoLobbyEnsurePreviewsPatch
    {
        static void Prefix(int id)
        {
            if (LobbyController.Instance != null)
                GridLayout.EnsurePreviewsExpanded(LobbyController.Instance);
        }
    }

    [HarmonyPatch(typeof(ClientInstance), "RpcLogic___MenuAnimationObservers_1692629761")]
    static class MenuAnimationEnsurePreviewsPatch
    {
        static void Prefix(int id)
        {
            if (LobbyController.Instance != null)
                GridLayout.EnsurePreviewsExpanded(LobbyController.Instance);
        }
    }

    // ===== CLEAN RESET ON LOBBY CREATE =====
    [HarmonyPatch(typeof(LobbyController), "Start")]
    static class LobbyControllerStartPatch
    {
        static void Postfix()
        {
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

        static void Postfix(TabScreen __instance)
        {
            if (PauseManager.Instance == null || PauseManager.Instance.inMainMenu) return;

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
                            tmp.gameObject.SetActive(false);
                    }
                }
                _vanillaHidden = true;
            }

            // One-time setup per tab item: hide ready text, create score text with initial value
            var lc = LobbyController.Instance;
            if (lc == null) return;
            var tabItems = Traverse.Create(lc).Field("PlayerListItemsTab").GetValue<List<PlayerListItem>>();
            if (tabItems == null) return;

            foreach (var item in tabItems)
            {
                if (item == null) continue;
                int id = item.GetInstanceID();
                if (_setupItems.Contains(id)) continue;
                _setupItems.Add(id);

                // Hide ready text — score replaces it
                if (item.PlayerReadyText != null)
                    item.PlayerReadyText.gameObject.SetActive(false);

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
            var lc = LobbyController.Instance;
            if (lc == null) return;
            var tabItems = Traverse.Create(lc).Field("PlayerListItemsTab").GetValue<List<PlayerListItem>>();
            if (tabItems == null) return;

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
            if (t != null) t.gameObject.SetActive(false);
        }

        public static void Reset()
        {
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
