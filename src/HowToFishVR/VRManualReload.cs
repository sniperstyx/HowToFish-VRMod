using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;

namespace HowToFishVR;

/// <summary>
/// Hands-on reloading: what the off-hand is doing with the gun right now, plus the sounds, haptics and hints around it.
/// Ammo rules live in <see cref="GunCycle"/>, model geometry in <see cref="GunRig"/>.
/// </summary>
public static class VRManualReload
{
    private enum Job
    {
        None,
        HoldingAmmo,
        PullingMag,
        WorkingAction,
        ClosingBarrels
    }

    private enum Stage
    {
        Out,
        ShellsOut,
        In,
        ActionBack,
        Action
    }

    private const float GripPress = 0.60f;
    private const float GripRelease = 0.35f;

    private const float ShellInsertRadius = 0.15f;
    private const float MagInsertRadius = 0.11f;
    private const float RackRadius = 0.16f;
    private const float PressCheckRadius = 0.055f;
    private const float DryMagRadius = 0.14f;
    private const float PartialMagRadius = 0.08f;
    private const float MagPullOut = 0.07f;

    private static readonly MethodInfo AmmoSetter = AccessTools.PropertySetter(typeof(Weapon), "Ammo");
    private static readonly MethodInfo CasingMethod = AccessTools.Method(typeof(Weapon), "PlayCasingParticle");
    private static readonly FieldInfo IsReloadingField = AccessTools.Field(typeof(Weapon), "_isReloading");
    private static readonly FieldInfo QueueReloadField = AccessTools.Field(typeof(Weapon), "_queueReload");
    private static readonly FieldInfo ReloadSeqField = AccessTools.Field(typeof(Weapon), "_reloadAudioSeq");
    private static readonly FieldInfo ReloadLastSeqField = AccessTools.Field(typeof(Weapon), "_reloadLastAudioSeq");

    private static GunRig _rig;
    private static Job _job;
    private static bool _gripHeld;
    private static bool _releaseBeforeForegrip;

    private static GameObject _heldAmmo;
    private static int _heldRounds;
    private static bool _heldArmed;
    private static Vector3 _heldFrom;

    private static Vector3 _grabStartInGun;
    private static float _grabStartValue;
    private static bool _reachedRear;
    private static float _barrelsOpenedAt;
    private static bool _freshAmmoLoaded;

    private static GameObject _pouchAmmo;
    private static GameObject _marker;
    private static Material _markerMat;

    public static bool Enabled => !VRConfig.AutoReloadWeapons.Value;

    /// <summary>The off-hand is mid-reload, so it must not steady the barrel, open menus or interact with the world.</summary>
    public static bool IsBusy => _job != Job.None;

    public static bool BlocksForegrip => _job != Job.None || _releaseBeforeForegrip;

    private static bool IsManualGun(Weapon weapon) =>
        weapon != null && !(weapon is Bow) && weapon.Attachments != null;

    // -------------------------------------------------------------------------
    // Per-frame
    // -------------------------------------------------------------------------
    /// <summary>Runs every LateUpdate while a gun is held, right after the gun has been placed in the hand.</summary>
    public static void Tick(Weapon weapon)
    {
        VRRigManager vr = VRRigManager.Instance;
        if (vr == null || !IsManualGun(weapon))
        {
            Stop();
            return;
        }

        if (!Enabled)
        {
            Stop();
            if (GunRig.TryGetExisting(weapon, out GunRig autoRig)) autoRig.Release();
            // Switched over with the gun empty: the game only starts a reload on the last shot, which has been and gone.
            if (weapon.Ammo <= 0 && weapon.Holder != null && !weapon.Holder.BlockInputs &&
                !(bool)IsReloadingField.GetValue(weapon) && !(bool)QueueReloadField.GetValue(weapon))
            {
                weapon.ReloadInput(default);
            }
            return;
        }

        if (_rig == null || _rig.Weapon != weapon)
        {
            Stop();
            _rig = GunRig.For(weapon);
            _rig.Cycle.SyncFromAmmoIfChanged(weapon.Ammo);
            _rig.SnapToState();
        }

        GunCycle cycle = _rig.Cycle;
        cycle.SetCapacity(weapon.Attachments.AmmoPerMag);
        cycle.SyncFromAmmoIfChanged(weapon.Ammo);

        ControllerStateData off = vr.OffHandState;
        bool wasHeld = _gripHeld;
        _gripHeld = off.IsActive && off.squeeze > (wasHeld ? GripRelease : GripPress);
        bool pressed = _gripHeld && !wasHeld;
        if (!_gripHeld) _releaseBeforeForegrip = false;

        if (weapon.Holder == null || weapon.Holder.BlockInputs)
        {
            CancelJob();
        }
        else
        {
            RunJob(vr, pressed);
        }

        _rig.Pose(
            actionInHand: _job == Job.WorkingAction,
            magInHand: _job == Job.PullingMag,
            barrelsInHand: _job == Job.ClosingBarrels);
        SnapOffHandToGun(vr);
        UpdateHints(vr);
    }

    /// <summary>Called when no gun is in hand. Cheap when there is nothing to clean up.</summary>
    public static void Stop()
    {
        if (_job != Job.None) CancelJob();
        _rig = null;
        SetActive(_pouchAmmo, false);
        SetActive(_marker, false);
    }

    private static void RunJob(VRRigManager vr, bool pressed)
    {
        Vector3 hand = vr.OffHandGripWorldPos;
        switch (_job)
        {
            case Job.None:
                if (pressed) StartJob(vr, hand);
                break;
            case Job.HoldingAmmo:
                HoldAmmo(vr, hand);
                break;
            case Job.PullingMag:
                PullMagazine(vr, hand);
                break;
            case Job.WorkingAction:
                WorkAction(hand);
                break;
            case Job.ClosingBarrels:
                SwingBarrels(hand);
                break;
        }

        if (_job != Job.ClosingBarrels && _rig.Cycle.Kind == GunCycle.GunKind.BreakAction)
        {
            CloseBarrelsOnFlick(vr);
        }
    }

    // -------------------------------------------------------------------------
    // Deciding what a grab means
    // -------------------------------------------------------------------------
    private static void StartJob(VRRigManager vr, Vector3 hand)
    {
        GunCycle cycle = _rig.Cycle;
        Job best = Job.None;
        float bestScore = 1f;

        void Consider(Job job, Vector3 point, float radius)
        {
            float score = Vector3.Distance(hand, point) / radius;
            if (score >= bestScore) return;
            bestScore = score;
            best = job;
        }

        if (cycle.Kind == GunCycle.GunKind.BreakAction)
        {
            if (cycle.ActionOpen && cycle.MissingShells == 0) Consider(Job.ClosingBarrels, _rig.BarrelGripPoint, 0.2f);
        }
        else
        {
            if (cycle.NeedsRack)
            {
                // A fresh magazine is in and the chamber is empty: any grab near the gun means "rack it".
                Consider(Job.WorkingAction, _rig.ActionGripPoint, RackRadius);
            }
            else if (cycle.MagIn && !cycle.IsFull)
            {
                Consider(Job.PullingMag, _rig.MagHoldPoint, cycle.LiveAmmo == 0 ? DryMagRadius : PartialMagRadius);
            }

            if (_rig.HasAction && cycle.Chambered && _rig.ActionReadyAt < 0.5f)
            {
                Consider(Job.WorkingAction, _rig.ActionGripPoint, PressCheckRadius);
            }
        }

        if (best == Job.None && WantsAmmo && IsAtPouch(vr, hand))
        {
            TakeAmmo(hand, FreshRounds, armed: false);
            Haptic(0.38f, 0.03f, 155f);
            return;
        }

        if (best == Job.None) return;

        _job = best;
        _grabStartInGun = InGun(hand);
        if (best == Job.WorkingAction)
        {
            _grabStartValue = _rig.ActionPosition;
            _reachedRear = _rig.Cycle.ActionOpen && _rig.ActionReadyAt < 0.5f;
        }
        else if (best == Job.ClosingBarrels)
        {
            _grabStartValue = _rig.BarrelsOpen;
        }
        Haptic(0.28f, 0.025f, 160f);
    }

    private static bool WantsAmmo
    {
        get
        {
            GunCycle cycle = _rig.Cycle;
            return cycle.Kind == GunCycle.GunKind.BreakAction
                ? cycle.ActionOpen && cycle.MissingShells > 0
                : !cycle.MagIn;
        }
    }

    private static int FreshRounds =>
        _rig.Cycle.Kind == GunCycle.GunKind.BreakAction ? _rig.Cycle.MissingShells : _rig.Cycle.Capacity;

    /// <summary>Anywhere around the belt or lower chest. Works seated, because it only looks at height below the head.</summary>
    private static bool IsAtPouch(VRRigManager vr, Vector3 hand)
    {
        Vector3 fromHead = hand - vr.HeadWorldPos;
        if (fromHead.y > -0.28f) return false;
        fromHead.y = 0f;
        return fromHead.magnitude < 0.5f;
    }

    private static Vector3 InGun(Vector3 world) =>
        Quaternion.Inverse(_rig.Basis.rotation) * (world - _rig.Basis.position);

    // -------------------------------------------------------------------------
    // Magazine and shells
    // -------------------------------------------------------------------------
    private static void TakeAmmo(Vector3 hand, int rounds, bool armed)
    {
        _heldAmmo = _rig.CreateAmmoProp(rounds);
        _heldRounds = rounds;
        _heldArmed = armed;
        _heldFrom = hand;
        _job = Job.HoldingAmmo;
        PlaceHeldAmmo(VRRigManager.Instance);
    }

    private static void HoldAmmo(VRRigManager vr, Vector3 hand)
    {
        if (!_gripHeld)
        {
            DropHeldAmmo(vr.OffHandVelocity);
            _job = Job.None;
            return;
        }

        PlaceHeldAmmo(vr);

        bool breakAction = _rig.Cycle.Kind == GunCycle.GunKind.BreakAction;
        float insertRadius = breakAction ? ShellInsertRadius : MagInsertRadius;
        float distance = breakAction
            ? Vector3.Distance(hand, _rig.BreechPoint)
            : DistanceToSegment(hand, _rig.MagHoldPoint, _rig.MagHoldPoint + _rig.MagDown * 0.05f);

        if (!_heldArmed)
        {
            // Stops a magazine that was grabbed (or pulled out) right next to the gun from jumping straight in.
            _heldArmed = distance > insertRadius + 0.05f || Vector3.Distance(hand, _heldFrom) > 0.16f;
            return;
        }

        if (!WantsAmmo || distance > insertRadius) return;

        if (breakAction)
        {
            _rig.Cycle.InsertShells(_heldRounds);
        }
        else
        {
            _rig.Cycle.InsertMagazine(_heldRounds);
            _rig.MagOffset = 0.05f;
        }
        UnityEngine.Object.Destroy(_heldAmmo);
        _heldAmmo = null;
        _freshAmmoLoaded = true;
        FinishJob();
        PushAmmo();
        Play(Stage.In);
        Haptic(0.68f, 0.05f, 175f);
        OpenXRBridge.TriggerDominantHaptic(0.50f, 0.04f, 160f);
    }

    /// <summary>A magazine stands up out of the fist (thumb side), facing the way the controller points.</summary>
    private static void PlaceHeldAmmo(VRRigManager vr)
    {
        if (_heldAmmo == null) return;
        Vector3 thumb = vr.OffHandGripWorldRot * Vector3.forward;
        Vector3 ahead = Vector3.ProjectOnPlane(vr.OffHandAimWorldRot * Vector3.forward, thumb);
        if (ahead.sqrMagnitude < 0.0001f) ahead = vr.OffHandGripWorldRot * Vector3.down;

        Quaternion rot = _rig.Cycle.Kind == GunCycle.GunKind.BreakAction
            ? Quaternion.LookRotation(thumb, -ahead)
            : Quaternion.LookRotation(ahead, thumb);
        _heldAmmo.transform.SetPositionAndRotation(vr.OffHandGripWorldPos, rot);
    }

    private static void PullMagazine(VRRigManager vr, Vector3 hand)
    {
        if (!_gripHeld)
        {
            _job = Job.None;
            return;
        }

        Vector3 downInGun = Quaternion.Inverse(_rig.Basis.rotation) * _rig.MagDown;
        float pull = Vector3.Dot(InGun(hand) - _grabStartInGun, downInGun);
        _rig.MagOffset = Mathf.Clamp(pull, 0f, MagPullOut);
        if (pull < MagPullOut) return;

        int left = _rig.Cycle.RemoveMagazine();
        _rig.MagOffset = 0f;
        TakeAmmo(hand, left, armed: false);
        PushAmmo();
        Play(Stage.Out);
        Haptic(0.45f, 0.04f, 150f);
        OpenXRBridge.TriggerDominantHaptic(0.40f, 0.03f, 145f);
    }

    /// <summary>
    /// The magazine button: drops the magazine, drops a locked slide once a fresh one is in, or works the shotgun's lever.
    /// </summary>
    public static void OnReleaseButton(Weapon weapon)
    {
        if (!Enabled || !IsManualGun(weapon) || weapon.IsInInventory) return;
        if (weapon.Holder == null || weapon.Holder.BlockInputs) return;

        if (_rig == null || _rig.Weapon != weapon) return;
        GunCycle cycle = _rig.Cycle;
        if (_job != Job.None && _job != Job.HoldingAmmo) CancelJob();

        if (cycle.Kind == GunCycle.GunKind.BreakAction)
        {
            if (cycle.ActionOpen) CloseBarrels();
            else OpenBarrels();
            return;
        }

        if (cycle.NeedsRack && cycle.ActionOpen && _rig.HasSlideRelease)
        {
            ActionCameHome();
            return;
        }

        if (!cycle.MagIn)
        {
            OpenXRBridge.TriggerDominantHaptic(0.2f, 0.02f, 120f);
            return;
        }

        Vector3 from = _rig.MagHoldPoint;
        Quaternion facing = Quaternion.LookRotation(
            Vector3.ProjectOnPlane(_rig.Basis.forward, _rig.MagDown), -_rig.MagDown);
        Vector3 velocity = _rig.MagDown * 0.9f + (VRRigManager.Instance != null ? VRRigManager.Instance.DominantHandVelocity : Vector3.zero);
        cycle.RemoveMagazine();
        SpawnFalling(_rig.CreateAmmoProp(1), from, facing, velocity);
        PushAmmo();
        Play(Stage.Out);
        OpenXRBridge.TriggerDominantHaptic(0.48f, 0.04f, 145f);
    }

    private static void DropHeldAmmo(Vector3 velocity)
    {
        if (_heldAmmo == null) return;
        SpawnFalling(_heldAmmo, _heldAmmo.transform.position, _heldAmmo.transform.rotation, velocity);
        _heldAmmo = null;
    }

    private static void SpawnFalling(GameObject prop, Vector3 pos, Quaternion rot, Vector3 velocity)
    {
        if (prop == null) return;
        prop.transform.SetPositionAndRotation(pos, rot);
        FallingAmmo fall = prop.AddComponent<FallingAmmo>();
        fall.Velocity = velocity;
        fall.Spin = UnityEngine.Random.insideUnitSphere * 260f;
    }

    // -------------------------------------------------------------------------
    // Slide, bolt and charging handle
    // -------------------------------------------------------------------------
    private static void WorkAction(Vector3 hand)
    {
        float pull = _grabStartInGun.z - InGun(hand).z;
        _rig.ActionPosition = Mathf.Clamp01(_grabStartValue + pull / Mathf.Max(0.03f, _rig.ActionTravel));

        // Open-bolt SMG: pulling the bolt to the rear is the whole job, the sear holds it there.
        if (_rig.ActionReadyAt > 0.5f)
        {
            if (_rig.ActionPosition >= 0.92f) ActionCameHome();
            else if (!_gripHeld) _job = Job.None;
            return;
        }

        if (!_reachedRear && _rig.ActionPosition >= 0.92f)
        {
            _reachedRear = true;
            if (_rig.Cycle.PullActionOpen()) EjectLiveRound();
            PushAmmo();
            Play(Stage.ActionBack);
            Haptic(0.55f, 0.035f, 185f);
            OpenXRBridge.TriggerDominantHaptic(0.35f, 0.025f, 170f);
        }

        if (!_reachedRear)
        {
            if (!_gripHeld) _job = Job.None;
            return;
        }

        bool pushedHome = _rig.ActionPosition <= 0.08f;
        bool letGo = !_gripHeld && (_rig.ActionSprings || _rig.ActionPosition < 0.35f);
        if (pushedHome || letGo) ActionCameHome();
        else if (!_gripHeld) _job = Job.None;
    }

    private static void ActionCameHome()
    {
        _rig.Cycle.CloseAction();
        FinishJob();
        PushAmmo();
        Play(Stage.Action);
        Haptic(0.75f, 0.055f, 180f);
        OpenXRBridge.TriggerDominantHaptic(0.65f, 0.05f, 165f);

        // The last-shot clip can still be running (the sniper's takes a second); it must not reopen a closed bolt.
        if (_rig.Anim == null) return;
        _rig.Anim.Stop();
        _rig.Anim.Play("Idle");
    }

    private static void EjectLiveRound()
    {
        try
        {
            CasingMethod?.Invoke(_rig.Weapon, null);
        }
        catch (Exception)
        {
            // Cosmetic only: some guns have no casing particle.
        }
    }

    // -------------------------------------------------------------------------
    // Break-action barrels
    // -------------------------------------------------------------------------
    private static void OpenBarrels()
    {
        int spent = _rig.Cycle.OpenBarrels();
        _barrelsOpenedAt = Time.unscaledTime;
        PushAmmo();
        Play(Stage.Out);
        OpenXRBridge.TriggerDominantHaptic(0.52f, 0.04f, 150f);
        if (spent <= 0) return;

        Play(Stage.ShellsOut);
        SpawnFalling(
            _rig.CreateAmmoProp(spent),
            _rig.BreechPoint - _rig.Basis.forward * 0.05f + _rig.Basis.up * 0.02f,
            _rig.Basis.rotation,
            (_rig.Basis.up * 1.1f - _rig.Basis.forward * 0.9f) + VRRigManager.Instance.DominantHandVelocity);
    }

    private static void CloseBarrels()
    {
        _rig.Cycle.CloseBarrels();
        FinishJob();
        PushAmmo();
        Play(Stage.Action);
        OpenXRBridge.TriggerDominantHaptic(0.75f, 0.055f, 175f);
        Haptic(0.45f, 0.04f, 165f);
    }

    private static void SwingBarrels(Vector3 hand)
    {
        float lift = InGun(hand).y - _grabStartInGun.y;
        _rig.BarrelsOpen = Mathf.Clamp01(_grabStartValue - lift / 0.14f);
        if (_rig.BarrelsOpen <= 0.12f) CloseBarrels();
        else if (!_gripHeld) _job = Job.None;
    }

    private static void CloseBarrelsOnFlick(VRRigManager vr)
    {
        GunCycle cycle = _rig.Cycle;
        if (!cycle.ActionOpen || cycle.Reserve <= 0 || _job != Job.None) return;
        if (Time.unscaledTime - _barrelsOpenedAt < 0.35f) return;

        // Only a sharp muzzle-up snap counts, not any fast wrist movement.
        float muzzleUp = -Vector3.Dot(vr.DominantHandAngularVelocity, _rig.Basis.right);
        if (muzzleUp > 5f) CloseBarrels();
    }

    // -------------------------------------------------------------------------
    // Shared plumbing
    // -------------------------------------------------------------------------
    private static void FinishJob()
    {
        _job = Job.None;
        _releaseBeforeForegrip = true;
    }

    private static void CancelJob()
    {
        if (_job == Job.HoldingAmmo) DropHeldAmmo(Vector3.zero);
        _job = Job.None;
    }

    private static void PushAmmo()
    {
        Weapon weapon = _rig.Weapon;
        int live = _rig.Cycle.LiveAmmo;
        AmmoSetter?.Invoke(weapon, new object[] { live });
        if (live == 0 || !_freshAmmoLoaded) return;
        _freshAmmoLoaded = false;

        // Other players only track our ammo through the game's reload message, so send it once the gun is ready.
        try
        {
            if (Server.Instance != null) Server.Instance.ReloadWeapon(weapon);
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"Could not tell other players about the reload: {ex.Message}");
        }
    }

    private static void SnapOffHandToGun(VRRigManager vr)
    {
        Vector3 at;
        switch (_job)
        {
            case Job.PullingMag: at = _rig.MagHoldPoint + _rig.MagDown * _rig.MagOffset; break;
            case Job.WorkingAction: at = _rig.ActionGripPoint; break;
            case Job.ClosingBarrels: at = _rig.BarrelGripPoint; break;
            default: return;
        }
        VRPlayerAndHandsPatches.OffHandSnapActive = true;
        VRPlayerAndHandsPatches.OffHandSnapPos = at;
        VRPlayerAndHandsPatches.OffHandSnapRot = vr.OffHandGripWorldRot;
        VRPlayerAndHandsPatches.OffHandSnapIsRawBoneRot = false;
    }

    private static void Haptic(float amplitude, float seconds, float hz) =>
        OpenXRBridge.TriggerOffHandHaptic(amplitude, seconds, hz);

    private static float DistanceToSegment(Vector3 p, Vector3 a, Vector3 b)
    {
        Vector3 ab = b - a;
        float t = Mathf.Clamp01(Vector3.Dot(p - a, ab) / Mathf.Max(0.0001f, ab.sqrMagnitude));
        return Vector3.Distance(p, a + ab * t);
    }

    private static void SetActive(GameObject go, bool to)
    {
        if (go != null && go.activeSelf != to) go.SetActive(to);
    }

    // -------------------------------------------------------------------------
    // Hints: spare ammo on the belt, and a marker on the part to grab next
    // -------------------------------------------------------------------------
    private static Weapon _pouchFor;

    private static void UpdateHints(VRRigManager vr)
    {
        bool hints = VRConfig.ReloadHints.Value && !_rig.Weapon.IsInInventory;
        bool showPouch = hints && WantsAmmo && _job != Job.HoldingAmmo;

        if (showPouch)
        {
            if (_pouchAmmo == null || _pouchFor != _rig.Weapon)
            {
                if (_pouchAmmo != null) UnityEngine.Object.Destroy(_pouchAmmo);
                _pouchAmmo = _rig.CreateAmmoProp(2);
                _pouchFor = _rig.Weapon;
            }
            if (_pouchAmmo != null)
            {
                Quaternion body = BodyYaw(vr.HeadWorldRot);
                float side = vr.IsRightDominant ? -1f : 1f;
                Vector3 at = vr.HeadWorldPos + body * new Vector3(0.2f * side, -0.55f, 0.14f);
                _pouchAmmo.transform.SetPositionAndRotation(at, body * Quaternion.Euler(-18f, 0f, 0f));
            }
        }
        SetActive(_pouchAmmo, showPouch);

        Vector3 target = Vector3.zero;
        bool showMarker = hints;
        if (_job == Job.HoldingAmmo)
        {
            target = _rig.Cycle.Kind == GunCycle.GunKind.BreakAction ? _rig.BreechPoint : _rig.MagHoldPoint + _rig.MagDown * 0.05f;
        }
        else if (_job == Job.None && _rig.Cycle.NeedsRack)
        {
            target = _rig.ActionGripPoint;
        }
        else if (_job == Job.None && _rig.Cycle.Kind == GunCycle.GunKind.BreakAction && _rig.Cycle.ActionOpen && _rig.Cycle.MissingShells == 0)
        {
            target = _rig.BarrelGripPoint;
        }
        else
        {
            showMarker = false;
        }

        if (showMarker)
        {
            EnsureMarker();
            float pulse = 0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * 6f);
            // The grab points are inside the gun model, so float the dot just in front of the part instead.
            Vector3 toEyes = vr.HeadWorldPos - target;
            _marker.transform.position = target + toEyes.normalized * Mathf.Min(0.055f, toEyes.magnitude * 0.3f);
            _marker.transform.localScale = Vector3.one * Mathf.Lerp(0.014f, 0.022f, pulse);
            _markerMat.color = new Color(0.28f, 0.90f, 1f, Mathf.Lerp(0.35f, 0.8f, pulse));
        }
        SetActive(_marker, showMarker);
    }

    private static Quaternion BodyYaw(Quaternion head)
    {
        // Looking down at your belt points "forward" at the floor, so fall back to where the top of the head points.
        Vector3 forward = head * Vector3.forward;
        if (forward.y < -0.7f) forward = head * Vector3.up;
        forward.y = 0f;
        return forward.sqrMagnitude > 0.0001f ? Quaternion.LookRotation(forward, Vector3.up) : Quaternion.identity;
    }

    private static void EnsureMarker()
    {
        if (_marker != null) return;
        Shader unlit = Shader.Find("Sprites/Default") ?? Shader.Find("Universal Render Pipeline/Unlit");
        _markerMat = new Material(unlit) { renderQueue = 4090 };
        _marker = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        _marker.name = "HTFVR_ReloadMarker";
        _marker.hideFlags = HideFlags.HideAndDontSave;
        UnityEngine.Object.Destroy(_marker.GetComponent<Collider>());
        MeshRenderer mr = _marker.GetComponent<MeshRenderer>();
        mr.sharedMaterial = _markerMat;
        mr.shadowCastingMode = ShadowCastingMode.Off;
        UnityEngine.Object.DontDestroyOnLoad(_marker);
    }

    /// <summary>What to do next, for the wrist menu and the spectator HUD. Null when the gun is ready.</summary>
    public static string NextStep(Weapon weapon)
    {
        if (!Enabled || !IsManualGun(weapon)) return null;
        if (!GunRig.TryGetExisting(weapon, out GunRig rig)) return null;
        GunCycle cycle = rig.Cycle;
        string button = "[X]";

        if (cycle.Kind == GunCycle.GunKind.BreakAction)
        {
            if (!cycle.ActionOpen) return cycle.LiveAmmo == 0 ? $"{button} open barrels" : null;
            return cycle.MissingShells > 0 ? "Grab shells from belt" : "Flick up to close";
        }

        if (!cycle.MagIn) return _job == Job.HoldingAmmo ? "Push magazine in" : "Grab magazine from belt";
        if (cycle.NeedsRack)
        {
            if (!rig.ActionSprings) return "Push bolt forward";
            if (rig.HasSlideRelease && cycle.ActionOpen) return $"Rack slide or press {button}";
            return rig.ActionReadyAt > 0.5f ? "Pull bolt back" : "Pull charging handle";
        }
        return cycle.LiveAmmo == 0 ? $"{button} drop magazine" : null;
    }

    // -------------------------------------------------------------------------
    // Sound: the game's own reload clips, one step at a time
    // -------------------------------------------------------------------------
    private static void Play(Stage stage)
    {
        // The reload after the last shot has every step in it. The shotgun only has the one reload.
        var seq = ReloadLastSeqField?.GetValue(_rig.Weapon) as AudioSequence;
        if (seq?.Steps == null || seq.Steps.Length == 0) seq = ReloadSeqField?.GetValue(_rig.Weapon) as AudioSequence;
        int steps = seq?.Steps?.Length ?? 0;
        int index = StepIndex(stage, steps, _rig.Cycle.Kind == GunCycle.GunKind.BreakAction);
        AudioSequenceStep step = index >= 0 && index < steps ? seq.Steps[index] : null;
        AudioClip clip = step?.GetRandomClip();
        if (clip == null)
        {
            if (stage != Stage.ActionBack && stage != Stage.ShellsOut) AudioManager.PlayGlobalClip("Click", variation: true, 0.6f);
            return;
        }
        // Through the game's own player, so its effects volume and muting apply.
        AudioManager.PlayPlayerClip(clip.name, Player.LocalPlayer, false, seq.Distance, seq.Volume * step.Volume, 0f);
    }

    /// <summary>
    /// Shotgun: lever, shells out, shells in, close. The others: magazine out, magazine in, then the action, which only
    /// the pistol has in two parts.
    /// </summary>
    private static int StepIndex(Stage stage, int steps, bool breakAction) => stage switch
    {
        Stage.Out => 0,
        Stage.ShellsOut => breakAction ? 1 : -1,
        Stage.In => breakAction ? 2 : 1,
        Stage.ActionBack => !breakAction && steps >= 4 ? 2 : -1,
        _ => steps - 1
    };

    /// <summary>Tumbles to the ground, lies there for a moment, then disappears. Purely visual, so it has no collider.</summary>
    private sealed class FallingAmmo : MonoBehaviour
    {
        public Vector3 Velocity;
        public Vector3 Spin;
        private float _dieAt;
        private bool _landed;

        private void Start()
        {
            _dieAt = Time.time + 6f;
        }

        private void Update()
        {
            if (Time.time >= _dieAt)
            {
                Destroy(gameObject);
                return;
            }
            if (_landed) return;

            float dt = Time.deltaTime;
            Velocity += Physics.gravity * dt;
            Vector3 step = Velocity * dt;
            if (Physics.Raycast(transform.position, step.normalized, out RaycastHit hit, step.magnitude + 0.02f, (int)GameInfo.LevelLayer))
            {
                transform.position = hit.point + hit.normal * 0.015f;
                transform.rotation = Quaternion.FromToRotation(transform.right, hit.normal) * transform.rotation;
                _landed = true;
                return;
            }
            transform.position += step;
            transform.Rotate(Spin * dt, Space.World);
        }
    }
}
