using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace HowToFishVR;

// =============================================================================
// Harmony Patches for all WorldToScreenPoint UI Scripts
// =============================================================================
public static class VRWorldToScreenUIPatches
{
    private static bool IsVRActive => VRRigManager.Instance != null && VRRigManager.Instance.IsVRActive;

    // 1. ItemUI (Look-at hover prompt)
    private static readonly FieldInfo ItemUILookTargetField = AccessTools.Field(typeof(ItemUI), "_lookAtTarget");
    private static readonly FieldInfo ItemUITextOffsetField = AccessTools.Field(typeof(ItemUI), "_textOffset");
    private static readonly FieldInfo ItemUILookingTextField = AccessTools.Field(typeof(ItemUI), "_lookingAtText");

    [HarmonyPatch(typeof(ItemUI), "LateUpdate")]
    public static class ItemUILateUpdatePatch
    {
        public static bool Prefix(ItemUI __instance)
        {
            if (!IsVRActive) return true;
            Transform target = ItemUILookTargetField?.GetValue(__instance) as Transform;
            TextMeshProUGUI text = ItemUILookingTextField?.GetValue(__instance) as TextMeshProUGUI;
            if (target == null || text == null) return false;

            Vector3 offset = (Vector3)(ItemUITextOffsetField?.GetValue(__instance) ?? Vector3.zero);
            Vector3 projected = VRUIManager.ProjectWorldOntoCanvas(text.transform, target.position + offset, out bool inFront);
            if (inFront)
            {
                text.transform.position = projected;
            }
            return false;
        }
    }

    // 2. CloseItemsUI (Nearby item indicator dots)
    private static readonly FieldInfo CloseDotsEnabledField = AccessTools.Field(typeof(CloseItemsUI), "_dotsEnabled");
    private static readonly FieldInfo CloseDotsListField = AccessTools.Field(typeof(CloseItemsUI), "_closeItemsDots");
    private static readonly FieldInfo ClosestItemsArrField = AccessTools.Field(typeof(CloseItemsUI), "_closestItems");
    private static readonly FieldInfo NextRefreshTimeField = AccessTools.Field(typeof(CloseItemsUI), "_nextClosestItemsRefreshTime");
    private static readonly FieldInfo AliveColorField = AccessTools.Field(typeof(CloseItemsUI), "_aliveColor");
    private static readonly MethodInfo RefreshClosestMethod = AccessTools.Method(typeof(CloseItemsUI), "RefreshClosestItems");
    private static readonly MethodInfo HideDotsMethod = AccessTools.Method(typeof(CloseItemsUI), "HideDots");
    private static readonly MethodInfo ShouldHideItemMethod = AccessTools.Method(typeof(CloseItemsUI), "ShouldHideItem");

    [HarmonyPatch(typeof(CloseItemsUI), "LateUpdate")]
    public static class CloseItemsUILateUpdatePatch
    {
        public static bool Prefix(CloseItemsUI __instance)
        {
            if (!IsVRActive) return true;

            bool dotsEnabled = (bool)(CloseDotsEnabledField?.GetValue(null) ?? false);
            if (!Player.LocalPlayer || !dotsEnabled || EndGameEffects.IsShowingEndGame)
            {
                HideDotsMethod?.Invoke(__instance, null);
                return false;
            }

            float nextTime = (float)(NextRefreshTimeField?.GetValue(__instance) ?? 0f);
            if (Time.unscaledTime >= nextTime)
            {
                RefreshClosestMethod?.Invoke(__instance, null);
            }

            var dots = CloseDotsListField?.GetValue(__instance) as List<Image>;
            var items = ClosestItemsArrField?.GetValue(__instance) as Item[];
            if (dots == null || items == null) return false;

            Color aliveColor = (Color)(AliveColorField?.GetValue(__instance) ?? Color.red);
            int count = Mathf.Min(dots.Count, items.Length);

            for (int i = 0; i < count; i++)
            {
                Item item = items[i];
                bool shouldHide = item == null || (bool)(ShouldHideItemMethod?.Invoke(null, new object[] { item }) ?? true);
                if (shouldHide)
                {
                    dots[i].color = Color.clear;
                    continue;
                }

                Vector3 proj = VRUIManager.ProjectWorldOntoCanvas(dots[i].transform, item.transform.position, out bool inFront);
                if (!inFront)
                {
                    dots[i].color = Color.clear;
                    continue;
                }

                bool isAliveCreature = item.Creature != null && !item.Creature.IsDead;
                bool isWeaponOrMelee = item.Melee != null || item.Weapon != null;
                Color c = isAliveCreature
                    ? aliveColor
                    : (isWeaponOrMelee ? GameInfo.OrangeColor : (item.DeadPlayer ? Color.cyan : Color.white));

                dots[i].color = c;
                dots[i].transform.position = proj;
            }

            for (int j = count; j < dots.Count; j++)
            {
                dots[j].color = Color.clear;
            }
            return false;
        }
    }

    // 3. OnHitUI (Hitmarkers & floating damage numbers)
    private static readonly FieldInfo HitMarkersListField = AccessTools.Field(typeof(OnHitUI), "_hitMarkers");
    private static readonly FieldInfo HitMarkerPosListField = AccessTools.Field(typeof(OnHitUI), "_hitMarkerPositions");
    private static readonly FieldInfo DamageTextsListField = AccessTools.Field(typeof(OnHitUI), "_damageTexts");
    private static readonly FieldInfo DamagePosListField = AccessTools.Field(typeof(OnHitUI), "_damageTextPositions");
    private static readonly FieldInfo DamageUpsListField = AccessTools.Field(typeof(OnHitUI), "_damageUps");

    [HarmonyPatch(typeof(OnHitUI))]
    public static class OnHitUIPatches
    {
        [HarmonyPatch("LateUpdate")]
        [HarmonyPrefix]
        public static bool LateUpdatePrefix(OnHitUI __instance)
        {
            if (!IsVRActive) return true;

            var markers = HitMarkersListField?.GetValue(__instance) as List<Image>;
            var markerPos = HitMarkerPosListField?.GetValue(__instance) as List<Vector3>;
            if (markers != null && markerPos != null)
            {
                for (int i = 0; i < markers.Count; i++)
                {
                    if (markers[i].transform.localScale.x > 0.01f)
                    {
                        Vector3 p = VRUIManager.ProjectWorldOntoCanvas(markers[i].transform, markerPos[i], out bool inFront);
                        if (!inFront)
                        {
                            LeanTween.cancel(markers[i].gameObject);
                            markers[i].transform.localScale = Vector3.zero;
                        }
                        else
                        {
                            markers[i].transform.position = p;
                        }
                    }
                }
            }

            var dmgTexts = DamageTextsListField?.GetValue(__instance) as List<TextMeshProUGUI>;
            var dmgPos = DamagePosListField?.GetValue(__instance) as List<Vector3>;
            var dmgUps = DamageUpsListField?.GetValue(__instance) as List<float>;
            if (dmgTexts != null && dmgPos != null && dmgUps != null)
            {
                for (int j = 0; j < dmgTexts.Count; j++)
                {
                    if (dmgTexts[j].transform.localScale.x > 0.01f)
                    {
                        Vector3 p = VRUIManager.ProjectWorldOntoCanvas(dmgTexts[j].transform, dmgPos[j], out bool inFront);
                        if (!inFront)
                        {
                            LeanTween.cancel(dmgTexts[j].gameObject);
                            dmgTexts[j].transform.localScale = Vector3.zero;
                        }
                        else
                        {
                            dmgTexts[j].transform.position = p + dmgTexts[j].transform.up * (dmgUps[j] * 0.001f);
                        }
                    }
                }
            }
            return false;
        }

        [HarmonyPatch("AddDamageNumber")]
        [HarmonyPostfix]
        public static void AddDamageNumberPostfix(OnHitUI __instance, Vector3 pos, bool killed)
        {
            if (!IsVRActive) return;
            var dmgTexts = DamageTextsListField?.GetValue(__instance) as List<TextMeshProUGUI>;
            if (dmgTexts == null || dmgTexts.Count == 0) return;

            int curIdx = (int)(AccessTools.Field(typeof(OnHitUI), "_curDamageText")?.GetValue(__instance) ?? 0);
            if (curIdx >= 0 && curIdx < dmgTexts.Count)
            {
                Vector3 p = VRUIManager.ProjectWorldOntoCanvas(dmgTexts[curIdx].transform, pos, out bool inFront);
                dmgTexts[curIdx].color = inFront ? (killed ? GameInfo.RedColor : Color.white) : Color.clear;
                if (inFront) dmgTexts[curIdx].transform.position = p;
            }
        }
    }

    // 4. FishingUI (CaughtFishUI popup)
    private static readonly FieldInfo CaughtFishPosField = AccessTools.Field(typeof(FishingUI), "_caughtFishPos");
    private static readonly FieldInfo CaughtFishTextField = AccessTools.Field(typeof(FishingUI), "_caughtFishText");
    private static readonly FieldInfo CaughtFishHolderField = AccessTools.Field(typeof(FishingUI), "_caughtFishHolder");

    [HarmonyPatch(typeof(FishingUI))]
    public static class FishingUIPatches
    {
        [HarmonyPatch("LateUpdate")]
        [HarmonyPrefix]
        public static bool LateUpdatePrefix(FishingUI __instance)
        {
            if (!IsVRActive) return true;
            TextMeshProUGUI txt = CaughtFishTextField?.GetValue(__instance) as TextMeshProUGUI;
            if (txt == null) return false;

            Vector3 worldPos = (Vector3)(CaughtFishPosField?.GetValue(__instance) ?? Vector3.zero);
            Vector3 proj = VRUIManager.ProjectWorldOntoCanvas(txt.transform, worldPos, out bool inFront);
            txt.transform.position = proj;
            txt.color = inFront ? Color.white : Color.clear;
            return false;
        }

        [HarmonyPatch("CaughtFishUI")]
        [HarmonyPostfix]
        public static void CaughtFishUIPostfix(FishingUI __instance, Vector3 pos)
        {
            if (!IsVRActive) return;
            GameObject holder = CaughtFishHolderField?.GetValue(__instance) as GameObject;
            if (holder != null)
            {
                Vector3 proj = VRUIManager.ProjectWorldOntoCanvas(holder.transform, pos, out _);
                holder.transform.position = proj;
            }
        }
    }

    // 5. NpcUI (NPC speech bubbles)
    private static readonly FieldInfo NpcTargetField = AccessTools.Field(typeof(NpcUI), "_npcTarget");
    private static readonly FieldInfo NpcBgField = AccessTools.Field(typeof(NpcUI), "_npcBackground");
    private static readonly MethodInfo HideNpcCanvasMethod = AccessTools.Method(typeof(NpcUI), "HideNpcCanvas");

    [HarmonyPatch(typeof(NpcUI))]
    public static class NpcUIPatches
    {
        [HarmonyPatch("SetNpcText")]
        [HarmonyPostfix]
        public static void SetNpcTextPostfix(NpcUI __instance, Transform target)
        {
            if (!IsVRActive || target == null) return;
            Image bg = NpcBgField?.GetValue(__instance) as Image;
            if (bg != null)
            {
                bg.transform.position = VRUIManager.ProjectWorldOntoCanvas(bg.transform, target.position, out _);
            }
        }

        [HarmonyPatch("UpdateNpcTextPosition")]
        [HarmonyPrefix]
        public static bool UpdatePosPrefix(NpcUI __instance)
        {
            if (!IsVRActive) return true;
            if (!NpcUI.NPCDialougeOpen) return false;

            Transform target = NpcTargetField?.GetValue(__instance) as Transform;
            Image bg = NpcBgField?.GetValue(__instance) as Image;
            if (target == null || bg == null)
            {
                HideNpcCanvasMethod?.Invoke(__instance, null);
                return false;
            }

            Vector3 proj = VRUIManager.ProjectWorldOntoCanvas(bg.transform, target.position, out bool inFront);
            if (!inFront)
            {
                HideNpcCanvasMethod?.Invoke(__instance, null);
            }
            else
            {
                bg.transform.position = proj;
            }
            return false;
        }
    }

    // 6. SwapOutfitButtons (Main Menu Character Customizer arrows)
    private static readonly FieldInfo HatRectField = AccessTools.Field(typeof(SwapOutfitButtons), "_hatRect");
    private static readonly FieldInfo AccRectField = AccessTools.Field(typeof(SwapOutfitButtons), "_accessoryRect");
    private static readonly FieldInfo OutfitRectField = AccessTools.Field(typeof(SwapOutfitButtons), "_outfitRect");

    [HarmonyPatch(typeof(SwapOutfitButtons), "Update")]
    public static class SwapOutfitButtonsUpdatePatch
    {
        public static bool Prefix(SwapOutfitButtons __instance)
        {
            if (!IsVRActive) return true;

            RectTransform hat = HatRectField?.GetValue(__instance) as RectTransform;
            RectTransform acc = AccRectField?.GetValue(__instance) as RectTransform;
            RectTransform outfit = OutfitRectField?.GetValue(__instance) as RectTransform;

            if (hat != null && LocalSkin.HatTarget != null)
                hat.position = VRUIManager.ProjectWorldOntoCanvas(hat, LocalSkin.HatTarget.position, out _);
            if (acc != null && LocalSkin.AccessoryTarget != null)
                acc.position = VRUIManager.ProjectWorldOntoCanvas(acc, LocalSkin.AccessoryTarget.position, out _);
            if (outfit != null && LocalSkin.OutfitTarget != null)
                outfit.position = VRUIManager.ProjectWorldOntoCanvas(outfit, LocalSkin.OutfitTarget.position, out _);

            return false;
        }
    }

    // 7. WeaponUI (Suppress fullscreen Sniper UI in VR)
    [HarmonyPatch(typeof(WeaponUI), "ToggleSniperUI")]
    public static class WeaponUIToggleSniperPatch
    {
        public static void Prefix(ref bool to)
        {
            if (IsVRActive && to)
            {
                to = false;
            }
        }
    }
}
