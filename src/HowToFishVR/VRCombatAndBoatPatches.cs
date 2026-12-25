using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.UI;

namespace HowToFishVR;

public static class VRCombatAndBoatPatches
{
    public static bool IsPhysicalMouthEating { get; private set; }

    public static bool IsOffHandBusyWithCombatOrBoat =>
        _isPhysicalBowDrawing ||
        _wasGrabbingWheel ||
        _isGrabbingThrottle ||
        VRManualReload.IsBusy ||
        VRPlayerAndHandsPatches.IsTwoHandingWeapon;

    // Weapon / Attachments / RedDotSight reflection
    private static readonly FieldInfo WeaponAimPercentField = AccessTools.Field(typeof(Weapon), "_aimPercent");
    private static readonly FieldInfo WeaponIsReloadingField = AccessTools.Field(typeof(Weapon), "_isReloading");
    private static readonly FieldInfo WeaponQueueReloadField = AccessTools.Field(typeof(Weapon), "_queueReload");
    private static readonly FieldInfo WeaponHasCoolDownField = AccessTools.Field(typeof(Weapon), "_hasCoolDown");
    private static readonly FieldInfo WeaponTimeBetweenShotsField = AccessTools.Field(typeof(Weapon), "_timeBetweenShots");

    private static readonly FieldInfo RedDotCanvasField = AccessTools.Field(typeof(RedDotSight), "_redDotCanvas");
    private static readonly FieldInfo RedDotImgField = AccessTools.Field(typeof(RedDotSight), "_redDot");
    private static readonly FieldInfo RedDotZeroDistField = AccessTools.Field(typeof(RedDotSight), "_zeroDistance");

    // Bow reflection
    private static readonly FieldInfo BowIsChargingField = AccessTools.Field(typeof(Bow), "_isCharging");
    private static readonly FieldInfo BowCurChargeField = AccessTools.Field(typeof(Bow), "_curCharge");
    private static readonly FieldInfo BowChargeAnimField = AccessTools.Field(typeof(Bow), "_chargeAnimation");
    private static readonly FieldInfo ToolAnimField = AccessTools.Field(typeof(Tool), "_anim");
    private static readonly MethodInfo BowBeginChargeMethod = AccessTools.Method(typeof(Bow), "BeginCharge");
    private static readonly MethodInfo BowSendChargeMethod = AccessTools.Method(typeof(Bow), "SendChargeState");

    // Melee & Punching reflection
    private static readonly FieldInfo MeleeHoldingPrimaryField = AccessTools.Field(typeof(Melee), "_holdingPrimaryInput");
    private static readonly FieldInfo MeleeQueuedAttackField = AccessTools.Field(typeof(Melee), "_queuedAttack");
    private static readonly MethodInfo MeleeCanAttackMethod = AccessTools.Method(typeof(Melee), "CanAttack");
    private static readonly MethodInfo MeleeFindTargetMethod = AccessTools.Method(typeof(Melee), "FindAttackTarget");

    private static readonly FieldInfo PunchPlayerField = AccessTools.Field(typeof(PlayerPunching), "_player");
    private static readonly FieldInfo PunchLastSideField = AccessTools.Field(typeof(PlayerPunching), "_lastPunchSide");
    private static readonly FieldInfo PunchHoldingInputField = AccessTools.Field(typeof(PlayerPunching), "_holdingPunchInput");
    private static readonly FieldInfo PunchQueuedField = AccessTools.Field(typeof(PlayerPunching), "_queuedPunch");
    private static readonly MethodInfo PunchCanPunchMethod = AccessTools.Method(typeof(PlayerPunching), "CanPunch");
    private static readonly MethodInfo PunchFindTargetMethod = AccessTools.Method(typeof(PlayerPunching), "FindPunchTarget");

    // PlayerEating reflection
    private static readonly FieldInfo EatPlayerField = AccessTools.Field(typeof(PlayerEating), "_player");
    private static readonly FieldInfo EatLocalIsEatingField = AccessTools.Field(typeof(PlayerEating), "_localIsEating");
    private static readonly MethodInfo StartEatingMethod = AccessTools.Method(typeof(PlayerEating), "StartEating");
    private static readonly MethodInfo StopEatingMethod = AccessTools.Method(typeof(PlayerEating), "StopEating");

    // Boat reflection
    private static readonly FieldInfo BoatSteeringWheelField = AccessTools.Field(typeof(Boat), "_steeringWheel");
    private static readonly FieldInfo BoatThrottleField = AccessTools.Field(typeof(Boat), "_throttle");
    private static readonly FieldInfo BoatLocalDriveInputField = AccessTools.Field(typeof(Boat), "_localDriveInput");

    // Active RedDotSights for per-eye stereo collimation
    private static readonly HashSet<RedDotSight> ActiveRedDots = new HashSet<RedDotSight>();
    private static bool _renderHookRegistered;

    private static bool _isPhysicalBowDrawing;
    private static float _nextBowHapticTime;
    private static float _nextDryFireClickTime;

    // Physical melee / punch state
    private static float _nextMeleeSwingTime;
    private static Vector3 _pendingVRMeleeSwingDir;
    private static float _nextPunchTimeLeft;
    private static float _nextPunchTimeRight;
    private static int _pendingVRPunchSide = -1;
    private static Vector3 _pendingVRPunchDir;

    // Physical boat state
    private static bool _wasGrabbingWheel;
    private static bool _isGrabbingThrottle;
    private static int _wheelHandIdx = -1; // 0=Left, 1=Right
    private static float _lastWheelHandAngle;
    private static float _accumWheelSteer;
    private static float _nextBoatHapticTime;

    public static void RegisterRenderHooks()
    {
        if (_renderHookRegistered) return;
        RenderPipelineManager.beginCameraRendering += OnBeginCameraRendering;
        _renderHookRegistered = true;
    }

    private static void OnBeginCameraRendering(ScriptableRenderContext context, Camera cam)
    {
        if (VRRigManager.Instance == null || !VRRigManager.Instance.IsVRActive) return;
        if (cam != VRRigManager.Instance.LeftEyeCamera && cam != VRRigManager.Instance.RightEyeCamera) return;
        if (ActiveRedDots.Count == 0) return;

        Vector3 eyePos = cam.transform.position;
        ActiveRedDots.RemoveWhere(s => s == null);

        foreach (RedDotSight sight in ActiveRedDots)
        {
            if (!sight.isActiveAndEnabled) continue;
            RectTransform canvas = RedDotCanvasField?.GetValue(sight) as RectTransform;
            Image dot = RedDotImgField?.GetValue(sight) as Image;
            if (canvas == null || dot == null) continue;

            float zeroDist = (float)(RedDotZeroDistField?.GetValue(sight) ?? 5f);
            Vector3 zeroWorldPoint = sight.transform.position + sight.transform.up * zeroDist;
            Vector3 rayDir = (zeroWorldPoint - eyePos).normalized;

            Plane glassPlane = new Plane(canvas.forward, canvas.position);
            if (glassPlane.Raycast(new Ray(eyePos, rayDir), out float enter) && enter > 0.01f)
            {
                Vector3 hitWorld = eyePos + rayDir * enter;
                Vector3 localPos = canvas.InverseTransformPoint(hitWorld);
                localPos.z = 0f;

                Rect r = canvas.rect;
                bool insideGlass = r.width <= 0.0001f || r.Contains(new Vector2(localPos.x, localPos.y));
                dot.enabled = insideGlass;
                if (insideGlass)
                {
                    dot.rectTransform.localPosition = localPos;
                }
            }
        }
    }

    private static bool IsLocalVRItem(Item item)
    {
        return VRRigManager.Instance != null && VRRigManager.Instance.IsVRActive &&
               item != null && item.Holder != null && item.Holder.Owner != null && item.Holder.Owner.IsLocalClient;
    }

    // =========================================================================
    // 1. Weapon, 3D PiP Scope & Stereo RedDot Patches (manual reloading is in VRManualReload.cs)
    // =========================================================================
    [HarmonyPatch(typeof(RedDotSight), "LateUpdate")]
    public static class RedDotSightLateUpdatePatch
    {
        public static bool Prefix(RedDotSight __instance)
        {
            ActiveRedDots.Add(__instance);
            if (VRRigManager.Instance != null && VRRigManager.Instance.IsVRActive)
            {
                return false;
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(Weapon))]
    public static class WeaponPatches
    {
        /// <summary>
        /// Manual mode replaces the game's timed reload, so both ways into it are closed: the reload key and the automatic one at 0 ammo.
        /// </summary>
        private static bool AllowsTimedReload(Weapon weapon)
        {
            return !IsLocalVRItem(weapon) || (weapon is Bow) || !VRManualReload.Enabled;
        }

        [HarmonyPatch("ReloadInput")]
        [HarmonyPrefix]
        public static bool ReloadInputPrefix(Weapon __instance)
        {
            return AllowsTimedReload(__instance);
        }

        [HarmonyPatch("LocalReload")]
        [HarmonyPrefix]
        public static bool LocalReloadPrefix(Weapon __instance)
        {
            if (AllowsTimedReload(__instance)) return true;
            WeaponQueueReloadField?.SetValue(__instance, false);
            return false;
        }

        [HarmonyPatch("Shoot")]
        [HarmonyPrefix]
        public static void ShootPrefix(Weapon __instance, out (float aim, int prevAmmo, bool restore) __state)
        {
            __state = (0f, 0, false);
            if (!IsLocalVRItem(__instance)) return;

            int prevAmmo = __instance.Ammo;
            float curAim = 0f;
            if (WeaponAimPercentField != null)
            {
                curAim = (float)WeaponAimPercentField.GetValue(__instance);
                WeaponAimPercentField.SetValue(__instance, 0f);
            }
            __state = (curAim, prevAmmo, true);
        }

        [HarmonyPatch("Shoot")]
        [HarmonyPostfix]
        public static void ShootPostfix(Weapon __instance, (float aim, int prevAmmo, bool restore) __state)
        {
            if (!__state.restore) return;
            WeaponAimPercentField?.SetValue(__instance, __state.aim);

            bool didFireShot = __state.prevAmmo > 0 && __instance.Ammo < __state.prevAmmo;
            if (!didFireShot) return;

            if (!AllowsTimedReload(__instance) && __instance.Ammo <= 0)
            {
                // The game queues a reload instead of a cooldown on the last shot. Cancel one, supply the other.
                WeaponQueueReloadField?.SetValue(__instance, false);
                WeaponHasCoolDownField?.SetValue(__instance, true);
                float shotCooldown = Mathf.Max(0.02f, (float)(WeaponTimeBetweenShotsField?.GetValue(__instance) ?? 0.1f));
                __instance.Invoke("CoolDown", shotCooldown);
            }

            OpenXRBridge.TriggerDominantHaptic(0.85f, 0.065f, 155f);
            if (VRPlayerAndHandsPatches.IsTwoHandingWeapon)
            {
                OpenXRBridge.TriggerOffHandHaptic(0.55f, 0.055f, 145f);
            }
        }

        [HarmonyPatch("OnDrop")]
        [HarmonyPrefix]
        public static void OnDropPrefix(Weapon __instance)
        {
            if (IsLocalVRItem(__instance)) VRManualReload.Stop();
        }

        [HarmonyPatch("OnDrop")]
        [HarmonyPostfix]
        public static void OnDropPostfix(Weapon __instance)
        {
            // Whoever picks it up next gets a normal-looking gun; its ammo count is what carries over.
            if (GunRig.TryGetExisting(__instance, out GunRig rig)) rig.Release();
        }

        [HarmonyPatch("PrimaryInput")]
        [HarmonyPrefix]
        public static void PrimaryInputPrefix(Weapon __instance)
        {
            if (AllowsTimedReload(__instance) || __instance.Ammo > 0) return;
            if (__instance.Holder == null || __instance.Holder.BlockInputs) return;
            if (Time.unscaledTime < _nextDryFireClickTime) return;

            _nextDryFireClickTime = Time.unscaledTime + 0.22f;
            AudioManager.PlayGlobalClip("Click", variation: true, 0.72f);
            OpenXRBridge.TriggerDominantHaptic(0.28f, 0.02f, 210f);
        }

        [HarmonyPatch("Update")]
        [HarmonyPostfix]
        public static void UpdatePostfix(Weapon __instance)
        {
            if (!IsLocalVRItem(__instance) || (__instance is Bow)) return;

            if (VRManualReload.Enabled)
            {
                WeaponQueueReloadField?.SetValue(__instance, false);
                return;
            }

            // Switching to automatic with an empty gun in hand: the game only queues a reload on the shot that empties it.
            if (__instance.Ammo > 0 || __instance.IsInInventory || __instance.Holder.BlockInputs) return;
            bool isReloading = (bool)(WeaponIsReloadingField?.GetValue(__instance) ?? false);
            bool hasCoolDown = (bool)(WeaponHasCoolDownField?.GetValue(__instance) ?? false);
            if (!isReloading && !hasCoolDown) WeaponQueueReloadField?.SetValue(__instance, true);
        }

        [HarmonyPatch("GunClippingRay")]
        [HarmonyPrefix]
        public static bool GunClippingRayPrefix(Weapon __instance, ref RaycastHit __result)
        {
            if (!IsLocalVRItem(__instance)) return true;

            Attachments att = __instance.Attachments;
            if (att == null || att.FirePoint == null) return true;

            Vector3 origin = __instance.SwayRotAroundTransform != null
                ? __instance.SwayRotAroundTransform.position
                : VRRigManager.Instance.DominantGripWorldPos;
            Vector3 target = att.FirePoint.position + att.FirePoint.forward * 0.08f;
            Vector3 dir = target - origin;

            int mask = (int)GameInfo.LevelLayer | (int)GameInfo.PlayerLayer | (int)GameInfo.ItemLayer | (int)GameInfo.NpcLayer;
            Physics.Raycast(origin, dir, out __result, dir.magnitude, mask);
            return false;
        }

        [HarmonyPatch("HandleAiming")]
        [HarmonyPostfix]
        public static void HandleAimingPostfix(Weapon __instance)
        {
            if (!IsLocalVRItem(__instance) || __instance.Attachments == null) return;

            if (__instance.Attachments.UseSniperUi)
            {
                PlayerUI.ToggleSniperUI(to: false);
                __instance.Attachments.ToggleSightModels(to: true);

                Transform scopePos = __instance.Attachments.SniperUiPos;
                if (scopePos != null)
                {
                    var pip = scopePos.GetComponent<VRSniperScopePiP>();
                    if (pip == null)
                    {
                        pip = scopePos.gameObject.AddComponent<VRSniperScopePiP>();
                    }
                    pip.Configure(__instance);
                }
            }
        }
    }

    public class VRSniperScopePiP : MonoBehaviour
    {
        private Weapon _weapon;
        private Camera _scopeCam;
        private RenderTexture _scopeRT;
        private GameObject _lensDisc;
        private Material _lensMat;

        public void Configure(Weapon weapon)
        {
            _weapon = weapon;
            if (_scopeRT == null)
            {
                _scopeRT = new RenderTexture(512, 512, 24, RenderTextureFormat.ARGB32)
                {
                    name = "HTFVR_SniperScopeRT",
                    antiAliasing = 2,
                    filterMode = FilterMode.Bilinear
                };
                _scopeRT.Create();

                GameObject camGo = new GameObject("HTFVR_ScopeCamera");
                camGo.transform.SetParent(transform, false);
                _scopeCam = camGo.AddComponent<Camera>();
                _scopeCam.targetTexture = _scopeRT;
                _scopeCam.nearClipPlane = 0.15f;
                _scopeCam.farClipPlane = 1500f;
                _scopeCam.enabled = false;

                var urp = camGo.GetComponent<UniversalAdditionalCameraData>() ?? camGo.AddComponent<UniversalAdditionalCameraData>();
                urp.renderPostProcessing = false;
                urp.renderShadows = false;

                _lensDisc = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                _lensDisc.name = "HTFVR_ScopeLens";
                _lensDisc.transform.SetParent(transform, false);
                Destroy(_lensDisc.GetComponent<Collider>());
                _lensDisc.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
                _lensDisc.transform.localScale = new Vector3(0.044f, 0.001f, 0.044f);
                _lensDisc.transform.localPosition = new Vector3(0f, 0f, -0.004f);

                Shader unlit = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Unlit/Texture");
                _lensMat = new Material(unlit) { mainTexture = _scopeRT };
                if (_lensMat.HasProperty("_BaseMap")) _lensMat.SetTexture("_BaseMap", _scopeRT);
                _lensDisc.GetComponent<MeshRenderer>().sharedMaterial = _lensMat;

                CreateCrosshairBar("HTFVR_CrosshairH", new Vector3(0.040f, 0.0007f, 0.0005f));
                CreateCrosshairBar("HTFVR_CrosshairV", new Vector3(0.0007f, 0.040f, 0.0005f));
            }
        }

        private void CreateCrosshairBar(string barName, Vector3 scale)
        {
            GameObject bar = GameObject.CreatePrimitive(PrimitiveType.Cube);
            bar.name = barName;
            bar.transform.SetParent(transform, false);
            Destroy(bar.GetComponent<Collider>());
            bar.transform.localPosition = new Vector3(0f, 0f, -0.0055f);
            bar.transform.localRotation = Quaternion.identity;
            bar.transform.localScale = scale;
            Shader sh = Shader.Find("Sprites/Default") ?? Shader.Find("Universal Render Pipeline/Unlit");
            bar.GetComponent<MeshRenderer>().sharedMaterial = new Material(sh) { color = Color.black };
        }

        private void LateUpdate()
        {
            if (_weapon == null || !_weapon.Attachments || !_weapon.Attachments.UseSniperUi ||
                _weapon.Holder == null || !_weapon.Holder.Owner.IsLocalClient ||
                VRRigManager.Instance == null || !VRRigManager.Instance.IsVRActive)
            {
                if (_lensDisc != null && _lensDisc.activeSelf) _lensDisc.SetActive(false);
                return;
            }

            float eyeDist = Vector3.Distance(VRRigManager.Instance.HeadWorldPos, transform.position);
            bool active = eyeDist < 0.75f && !_weapon.IsInInventory;
            if (_lensDisc != null && _lensDisc.activeSelf != active)
            {
                _lensDisc.SetActive(active);
            }
            if (!active || _scopeCam == null) return;

            Transform fp = _weapon.Attachments.FirePoint;
            if (fp != null)
            {
                _scopeCam.transform.SetPositionAndRotation(fp.position + fp.forward * 0.05f, fp.rotation);
            }
            _scopeCam.fieldOfView = Mathf.Clamp(_weapon.Attachments.AdsFov, 5f, 30f);
            if (VRRigManager.Instance.ActiveBaseCamera != null)
            {
                _scopeCam.cullingMask = VRRigManager.Instance.ActiveBaseCamera.cullingMask;
                _scopeCam.clearFlags = VRRigManager.Instance.ActiveBaseCamera.clearFlags;
                _scopeCam.backgroundColor = VRRigManager.Instance.ActiveBaseCamera.backgroundColor;
            }
            _scopeCam.Render();
        }

        private void OnDestroy()
        {
            if (_scopeRT != null)
            {
                _scopeRT.Release();
                Destroy(_scopeRT);
            }
        }
    }

    // =========================================================================
    // 2. Two-Handed Physical Bow Draw
    // =========================================================================
    [HarmonyPatch(typeof(Bow), "Update")]
    public static class BowUpdatePatch
    {
        public static void Postfix(Bow __instance)
        {
            if (!IsLocalVRItem(__instance) || !VRConfig.TwoHandedWeapons.Value) return;

            var vr = VRRigManager.Instance;
            var offState = vr.OffHandState;
            bool offPulling = offState.IsActive && (offState.squeeze > 0.55f || offState.trigger > 0.55f);
            float handDist = Vector3.Distance(vr.DominantGripWorldPos, vr.OffHandGripWorldPos);

            if (!_isPhysicalBowDrawing)
            {
                bool alreadyCharging = (bool)(BowIsChargingField?.GetValue(__instance) ?? false);
                if (offPulling && handDist < 0.28f && !alreadyCharging && __instance.Ammo > 0 && !__instance.Holder.BlockInputs)
                {
                    _isPhysicalBowDrawing = true;
                    BowBeginChargeMethod?.Invoke(__instance, null);
                    BowSendChargeMethod?.Invoke(__instance, new object[] { true });
                    OpenXRBridge.TriggerOffHandHaptic(0.35f, 0.03f, 170f);
                }
            }
            else
            {
                if (!offPulling)
                {
                    _isPhysicalBowDrawing = false;
                    __instance.PrimaryInputCancel(default);
                    OpenXRBridge.TriggerDominantHaptic(0.7f, 0.05f, 180f);
                    OpenXRBridge.TriggerOffHandHaptic(0.5f, 0.04f, 160f);
                    return;
                }

                float charge = Mathf.Clamp01((handDist - 0.12f) / 0.45f);
                BowCurChargeField?.SetValue(__instance, charge);

                AnimationState chargeAnim = BowChargeAnimField?.GetValue(__instance) as AnimationState;
                Animation anim = ToolAnimField?.GetValue(__instance) as Animation;
                if (chargeAnim != null && anim != null)
                {
                    chargeAnim.normalizedTime = charge;
                    anim.Sample();
                }

                if (handDist > 0.15f)
                {
                    Vector3 arrowDir = (vr.DominantGripWorldPos - vr.OffHandGripWorldPos).normalized;
                    __instance.SwayTransform.rotation = Quaternion.LookRotation(arrowDir, vr.DominantAimWorldRot * Vector3.up);
                }

                if (Time.unscaledTime >= _nextBowHapticTime && charge > 0.05f)
                {
                    OpenXRBridge.TriggerOffHandHaptic(charge * 0.4f, 0.035f, Mathf.Lerp(70f, 180f, charge));
                    _nextBowHapticTime = Time.unscaledTime + 0.04f;
                }
            }
        }
    }

    // =========================================================================
    // 3. Physical Arm-Swing Melee (Manual Mode) vs Trigger-Attack (Automatic Mode)
    // =========================================================================
    [HarmonyPatch(typeof(Melee))]
    public static class MeleePatches
    {
        [HarmonyPatch("PrimaryInput")]
        [HarmonyPrefix]
        public static bool PrimaryInputPrefix(Melee __instance)
        {
            if (!IsLocalVRItem(__instance)) return true;

            // In Manual VR Mode (!AutoReloadWeapons), knives/melee MUST be swung physically in real life!
            // In Automatic Mode (AutoReloadWeapons == true), pulling Trigger attacks like desktop mode!
            if (!VRConfig.AutoReloadWeapons.Value && VRConfig.PhysicalMeleeAndPunch.Value)
            {
                MeleeHoldingPrimaryField?.SetValue(__instance, false);
                MeleeQueuedAttackField?.SetValue(__instance, false);
                return false;
            }
            return true;
        }

        [HarmonyPatch("LateUpdate")]
        [HarmonyPrefix]
        public static void LateUpdatePrefix(Melee __instance)
        {
            if (!IsLocalVRItem(__instance)) return;

            if (!VRConfig.AutoReloadWeapons.Value && VRConfig.PhysicalMeleeAndPunch.Value)
            {
                MeleeHoldingPrimaryField?.SetValue(__instance, false);
                MeleeQueuedAttackField?.SetValue(__instance, false);
            }

            if (!VRConfig.PhysicalMeleeAndPunch.Value) return;
            if (__instance.Holder.BlockInputs || Time.unscaledTime < _nextMeleeSwingTime) return;

            var vr = VRRigManager.Instance;
            Vector3 playerVel = __instance.Holder.Movement != null ? __instance.Holder.Movement.Velocity : Vector3.zero;
            Vector3 handLinVel = vr.DominantHandVelocity - playerVel;
            Vector3 bladeTipOffset = (vr.DominantAimWorldRot * Vector3.forward) * 0.30f;
            Vector3 bladeTipVel = handLinVel + Vector3.Cross(vr.DominantHandAngularVelocity, bladeTipOffset);

            float effectiveSpeed = Mathf.Max(handLinVel.magnitude, bladeTipVel.magnitude * 0.85f);
            if (effectiveSpeed > 1.85f)
            {
                bool canAttack = (bool)(MeleeCanAttackMethod?.Invoke(__instance, null) ?? false);
                if (canAttack)
                {
                    _nextMeleeSwingTime = Time.unscaledTime + 0.25f;
                    _pendingVRMeleeSwingDir = bladeTipVel.sqrMagnitude > 0.1f ? bladeTipVel.normalized : (vr.DominantAimWorldRot * Vector3.forward);
                    MeleeFindTargetMethod?.Invoke(__instance, new object[] { false, 0 });
                    _pendingVRMeleeSwingDir = Vector3.zero;
                    OpenXRBridge.TriggerDominantHaptic(0.48f, 0.04f, 140f);
                }
            }
        }

        [HarmonyPatch("FindAttackTarget")]
        [HarmonyPrefix]
        public static void FindTargetPrefix(Melee __instance, out (Vector3 pos, Quaternion rot, bool restore) __state)
        {
            __state = default;
            if (!IsLocalVRItem(__instance) || __instance.Holder.CamObject == null) return;

            Transform camObj = __instance.Holder.CamObject;
            __state = (camObj.position, camObj.rotation, true);

            var vr = VRRigManager.Instance;
            Vector3 aimFwd = vr.DominantAimWorldRot * Vector3.forward;
            Vector3 castDir = _pendingVRMeleeSwingDir.sqrMagnitude > 0.2f
                ? Vector3.Slerp(aimFwd, _pendingVRMeleeSwingDir, 0.38f).normalized
                : aimFwd;
            Quaternion castRot = castDir.sqrMagnitude > 0.1f
                ? Quaternion.LookRotation(castDir, vr.DominantAimWorldRot * Vector3.up)
                : vr.DominantAimWorldRot;

            // Pull SphereCast origin slightly behind the hand so fish/creatures touching the blade are NEVER missed by SphereCastAll!
            Vector3 origin = vr.DominantGripWorldPos - castDir * 0.26f;
            camObj.SetPositionAndRotation(origin, castRot);
        }

        [HarmonyPatch("FindAttackTarget")]
        [HarmonyPostfix]
        public static void FindTargetPostfix(Melee __instance, (Vector3 pos, Quaternion rot, bool restore) __state)
        {
            if (__state.restore && __instance.Holder != null && __instance.Holder.CamObject != null)
            {
                __instance.Holder.CamObject.SetPositionAndRotation(__state.pos, __state.rot);
            }
        }

        [HarmonyPatch("HitTarget")]
        [HarmonyPrefix]
        public static void HitTargetPrefix(Melee __instance, out (Vector3 pos, Quaternion rot, bool restore) __state)
        {
            __state = default;
            if (!IsLocalVRItem(__instance) || __instance.Holder.CamObject == null) return;

            Transform camObj = __instance.Holder.CamObject;
            __state = (camObj.position, camObj.rotation, true);

            var vr = VRRigManager.Instance;
            camObj.SetPositionAndRotation(vr.DominantGripWorldPos, vr.DominantAimWorldRot);
            OpenXRBridge.TriggerDominantHaptic(0.88f, 0.07f, 115f);
        }

        [HarmonyPatch("HitTarget")]
        [HarmonyPostfix]
        public static void HitTargetPostfix(Melee __instance, (Vector3 pos, Quaternion rot, bool restore) __state)
        {
            if (__state.restore && __instance.Holder != null && __instance.Holder.CamObject != null)
            {
                __instance.Holder.CamObject.SetPositionAndRotation(__state.pos, __state.rot);
            }
        }
    }

    // =========================================================================
    // 4. Physical Left/Right Bare-Handed VR Punching (Manual vs Automatic Mode)
    // =========================================================================
    [HarmonyPatch(typeof(PlayerPunching))]
    public static class PlayerPunchingPatches
    {
        private static bool IsLocalVRPunch(PlayerPunching instance, out Player player)
        {
            player = PunchPlayerField?.GetValue(instance) as Player;
            return VRRigManager.Instance != null && VRRigManager.Instance.IsVRActive &&
                   player != null && player.Owner != null && player.Owner.IsLocalClient;
        }

        [HarmonyPatch("PunchInput")]
        [HarmonyPrefix]
        public static bool PunchInputPrefix(PlayerPunching __instance)
        {
            if (!IsLocalVRPunch(__instance, out _)) return true;

            // In Manual VR Mode (!AutoReloadWeapons), punches require physically swinging your arms in real life!
            // In Automatic Mode (AutoReloadWeapons == true), pulling Trigger punches like desktop mode!
            if (!VRConfig.AutoReloadWeapons.Value && VRConfig.PhysicalMeleeAndPunch.Value)
            {
                PunchHoldingInputField?.SetValue(__instance, false);
                PunchQueuedField?.SetValue(__instance, false);
                return false;
            }
            return true;
        }

        [HarmonyPatch("Update")]
        [HarmonyPrefix]
        public static void UpdatePrefix(PlayerPunching __instance)
        {
            if (!IsLocalVRPunch(__instance, out Player player)) return;

            if (!VRConfig.AutoReloadWeapons.Value && VRConfig.PhysicalMeleeAndPunch.Value)
            {
                PunchHoldingInputField?.SetValue(__instance, false);
                PunchQueuedField?.SetValue(__instance, false);
            }

            if (!VRConfig.PhysicalMeleeAndPunch.Value) return;
            if (player.BlockInputs || player.Holding.HeldItem != null || Boat.IsDrivingLocally || Boat.WantToDrive) return;

            var vr = VRRigManager.Instance;
            Vector3 baseVel = player.Movement != null ? player.Movement.Velocity : Vector3.zero;
            bool canPunch = (bool)(PunchCanPunchMethod?.Invoke(__instance, null) ?? false);
            if (!canPunch) return;

            // Check Right Fist (side = 0)
            Vector3 rightRelVel = vr.RightHandVelocity - baseVel;
            if (vr.CurrentFrame.handRight.IsActive && rightRelVel.magnitude > 1.95f && Time.unscaledTime >= _nextPunchTimeRight)
            {
                if (Vector3.Dot(rightRelVel.normalized, vr.HeadWorldRot * Vector3.forward) > 0.05f)
                {
                    _nextPunchTimeRight = Time.unscaledTime + 0.25f;
                    PunchLastSideField?.SetValue(__instance, 1);
                    _pendingVRPunchSide = 0;
                    _pendingVRPunchDir = rightRelVel.normalized;
                    PunchFindTargetMethod?.Invoke(__instance, new object[] { false, 0 });
                    _pendingVRPunchSide = -1;
                    _pendingVRPunchDir = Vector3.zero;
                    OpenXRBridge.TriggerHaptic(true, 0.48f, 0.04f, 140f);
                    return;
                }
            }

            // Check Left Fist (side = 1)
            Vector3 leftRelVel = vr.LeftHandVelocity - baseVel;
            if (vr.CurrentFrame.handLeft.IsActive && leftRelVel.magnitude > 1.95f && Time.unscaledTime >= _nextPunchTimeLeft)
            {
                if (Vector3.Dot(leftRelVel.normalized, vr.HeadWorldRot * Vector3.forward) > 0.05f)
                {
                    _nextPunchTimeLeft = Time.unscaledTime + 0.25f;
                    PunchLastSideField?.SetValue(__instance, 0);
                    _pendingVRPunchSide = 1;
                    _pendingVRPunchDir = leftRelVel.normalized;
                    PunchFindTargetMethod?.Invoke(__instance, new object[] { false, 1 });
                    _pendingVRPunchSide = -1;
                    _pendingVRPunchDir = Vector3.zero;
                    OpenXRBridge.TriggerHaptic(false, 0.48f, 0.04f, 140f);
                }
            }
        }

        [HarmonyPatch("FindPunchTarget")]
        [HarmonyPrefix]
        public static void FindPunchPrefix(PlayerPunching __instance, int side, out (Vector3 pos, Quaternion rot, bool restore) __state)
        {
            __state = default;
            if (!IsLocalVRPunch(__instance, out Player player) || player.CamObject == null) return;

            Transform camObj = player.CamObject;
            __state = (camObj.position, camObj.rotation, true);

            var vr = VRRigManager.Instance;
            int actualSide = _pendingVRPunchSide >= 0 ? _pendingVRPunchSide : side;
            Vector3 fistPos = actualSide == 1 ? vr.LeftGripWorldPos : vr.RightGripWorldPos;
            Vector3 punchDir = _pendingVRPunchDir.sqrMagnitude > 0.2f
                ? _pendingVRPunchDir
                : ((actualSide == 1 ? vr.LeftAimWorldRot : vr.RightAimWorldRot) * Vector3.forward);
            Quaternion aimRot = Quaternion.LookRotation(punchDir, Vector3.up);

            // Offset SphereCast start 0.24m behind the fist so point-blank punches connect reliably!
            camObj.SetPositionAndRotation(fistPos - punchDir * 0.24f, aimRot);
        }

        [HarmonyPatch("FindPunchTarget")]
        [HarmonyPostfix]
        public static void FindPunchPostfix(PlayerPunching __instance, (Vector3 pos, Quaternion rot, bool restore) __state)
        {
            if (__state.restore && IsLocalVRPunch(__instance, out Player player) && player.CamObject != null)
            {
                player.CamObject.SetPositionAndRotation(__state.pos, __state.rot);
            }
        }

        [HarmonyPatch("HitTarget")]
        [HarmonyPrefix]
        public static void HitTargetPrefix(PlayerPunching __instance, int side, out (Vector3 pos, Quaternion rot, bool restore) __state)
        {
            __state = default;
            if (!IsLocalVRPunch(__instance, out Player player) || player.CamObject == null) return;

            Transform camObj = player.CamObject;
            __state = (camObj.position, camObj.rotation, true);

            var vr = VRRigManager.Instance;
            Vector3 origin = side == 1 ? vr.LeftGripWorldPos : vr.RightGripWorldPos;
            Quaternion aimRot = side == 1 ? vr.LeftAimWorldRot : vr.RightAimWorldRot;
            camObj.SetPositionAndRotation(origin, aimRot);

            OpenXRBridge.TriggerHaptic(side == 0, 0.85f, 0.065f, 115f);
        }

        [HarmonyPatch("HitTarget")]
        [HarmonyPostfix]
        public static void HitTargetPostfix(PlayerPunching __instance, (Vector3 pos, Quaternion rot, bool restore) __state)
        {
            if (__state.restore && IsLocalVRPunch(__instance, out Player player) && player.CamObject != null)
            {
                player.CamObject.SetPositionAndRotation(__state.pos, __state.rot);
            }
        }
    }

    // =========================================================================
    // 5. Physical Mouth Proximity Eating & Drinking
    // =========================================================================
    [HarmonyPatch(typeof(PlayerEating), "Update")]
    public static class PlayerEatingUpdatePatch
    {
        public static void Prefix(PlayerEating __instance)
        {
            if (VRRigManager.Instance == null || !VRRigManager.Instance.IsVRActive || !VRConfig.PhysicalMouthEating.Value)
            {
                IsPhysicalMouthEating = false;
                return;
            }

            Player player = EatPlayerField?.GetValue(__instance) as Player;
            if (player == null || player.Owner == null || !player.Owner.IsLocalClient) return;

            Item held = player.Holding != null ? player.Holding.HeldItem : null;
            if (held == null || held.Creature == null || player.BlockInputs)
            {
                if (IsPhysicalMouthEating)
                {
                    IsPhysicalMouthEating = false;
                    StopEatingMethod?.Invoke(__instance, null);
                }
                return;
            }

            Vector3 mouthPos = VRRigManager.Instance.HeadWorldPos + (VRRigManager.Instance.HeadWorldRot * new Vector3(0f, -0.09f, 0.08f));
            float distHand = Vector3.Distance(VRRigManager.Instance.DominantGripWorldPos, mouthPos);
            float distItem = Vector3.Distance(held.transform.position, mouthPos);
            float minDist = Mathf.Min(distHand, distItem);

            bool localEating = (bool)(EatLocalIsEatingField?.GetValue(__instance) ?? false);

            if (minDist < 0.25f)
            {
                if (!localEating)
                {
                    IsPhysicalMouthEating = true;
                    StartEatingMethod?.Invoke(__instance, null);
                }
                if (IsPhysicalMouthEating)
                {
                    OpenXRBridge.TriggerDominantHaptic(0.18f, 0.03f, 95f);
                }
            }
            else if (minDist > 0.34f && IsPhysicalMouthEating)
            {
                IsPhysicalMouthEating = false;
                StopEatingMethod?.Invoke(__instance, null);
            }
        }
    }

    // =========================================================================
    // 6. Physical Boat Steering Wheel & Throttle Lever
    // =========================================================================
    [HarmonyPatch(typeof(Boat), "TickUpdate")]
    public static class BoatTickUpdatePatch
    {
        public static void Prefix(Boat __instance)
        {
            if (VRRigManager.Instance == null || !VRRigManager.Instance.IsVRActive || !VRConfig.PhysicalBoatControls.Value)
            {
                _wasGrabbingWheel = false;
                _isGrabbingThrottle = false;
                return;
            }

            if (!Boat.IsDrivingLocally || __instance.Driver == null || !__instance.Driver.Owner.IsLocalClient)
            {
                _wasGrabbingWheel = false;
                _isGrabbingThrottle = false;
                return;
            }

            var vr = VRRigManager.Instance;
            Transform wheel = BoatSteeringWheelField?.GetValue(__instance) as Transform;
            Transform throttle = BoatThrottleField?.GetValue(__instance) as Transform;
            if (BoatLocalDriveInputField == null) return;

            half2 driveInput = (half2)BoatLocalDriveInputField.GetValue(__instance);
            float outSteer = (float)driveInput.x;
            float outThrottle = (float)driveInput.y;
            bool modified = false;

            // 1) Physical Steering Wheel
            if (wheel != null)
            {
                bool leftGrab = vr.CurrentFrame.handLeft.IsActive && vr.CurrentFrame.handLeft.squeeze > 0.5f &&
                                Vector3.Distance(vr.LeftGripWorldPos, wheel.position) < 0.38f;
                bool rightGrab = vr.CurrentFrame.handRight.IsActive && vr.CurrentFrame.handRight.squeeze > 0.5f &&
                                 Vector3.Distance(vr.RightGripWorldPos, wheel.position) < 0.38f;

                int activeHand = rightGrab ? 1 : (leftGrab ? 0 : -1);
                if (activeHand >= 0)
                {
                    Vector3 handPos = activeHand == 1 ? vr.RightGripWorldPos : vr.LeftGripWorldPos;
                    Vector3 localOnBoat = __instance.VisualBoat.InverseTransformPoint(handPos) - __instance.VisualBoat.InverseTransformPoint(wheel.position);
                    float angleDeg = Mathf.Atan2(localOnBoat.y, localOnBoat.x) * Mathf.Rad2Deg;

                    if (!_wasGrabbingWheel || _wheelHandIdx != activeHand)
                    {
                        _wasGrabbingWheel = true;
                        _wheelHandIdx = activeHand;
                        _lastWheelHandAngle = angleDeg;
                        _accumWheelSteer = outSteer;
                    }
                    else
                    {
                        float delta = -Mathf.DeltaAngle(_lastWheelHandAngle, angleDeg);
                        _lastWheelHandAngle = angleDeg;
                        _accumWheelSteer = Mathf.Clamp(_accumWheelSteer + delta / 95f, -1f, 1f);
                        outSteer = _accumWheelSteer;
                        modified = true;
                    }
                }
                else
                {
                    _wasGrabbingWheel = false;
                    _wheelHandIdx = -1;
                }
            }

            // 2) Physical Throttle Lever
            _isGrabbingThrottle = false;
            if (throttle != null)
            {
                bool leftThrottle = _wheelHandIdx != 0 && vr.CurrentFrame.handLeft.IsActive && vr.CurrentFrame.handLeft.squeeze > 0.5f &&
                                    Vector3.Distance(vr.LeftGripWorldPos, throttle.position) < 0.34f;
                bool rightThrottle = _wheelHandIdx != 1 && vr.CurrentFrame.handRight.IsActive && vr.CurrentFrame.handRight.squeeze > 0.5f &&
                                     Vector3.Distance(vr.RightGripWorldPos, throttle.position) < 0.34f;

                if (leftThrottle || rightThrottle)
                {
                    _isGrabbingThrottle = true;
                    Vector3 handPos = rightThrottle ? vr.RightGripWorldPos : vr.LeftGripWorldPos;
                    Vector3 offset = handPos - throttle.position;
                    float forwardPush = Vector3.Dot(offset, __instance.VisualBoat.forward);
                    outThrottle = Mathf.Clamp(forwardPush / 0.16f, -1f, 1f);
                    modified = true;

                    if (Time.unscaledTime >= _nextBoatHapticTime && Mathf.Abs(outThrottle) > 0.15f)
                    {
                        OpenXRBridge.TriggerHaptic(rightThrottle, Mathf.Abs(outThrottle) * 0.25f, 0.04f, 65f);
                        _nextBoatHapticTime = Time.unscaledTime + 0.05f;
                    }
                }
            }

            if (modified)
            {
                BoatLocalDriveInputField.SetValue(__instance, new half2((half)outSteer, (half)outThrottle));
            }
        }
    }
}
