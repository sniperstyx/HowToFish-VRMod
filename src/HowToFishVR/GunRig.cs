using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace HowToFishVR;

/// <summary>
/// The moving parts of one gun model: where the magazine, slide/bolt and hinged barrels are, and how far they travel.
/// Everything is measured from the game's own animation clips, so no distances are hardcoded per weapon.
/// </summary>
public sealed class GunRig
{
    private struct BonePose
    {
        public Vector3 Pos;
        public Quaternion Rot;
        public Vector3 Scale;

        public static BonePose Read(Transform t) => new BonePose
        {
            Pos = t.localPosition,
            Rot = t.localRotation,
            Scale = t.localScale
        };

        public void Apply(Transform t)
        {
            t.localPosition = Pos;
            t.localRotation = Rot;
            t.localScale = Scale;
        }
    }

    private static readonly FieldInfo ToolAnimField = AccessTools.Field(typeof(Tool), "_anim");
    private static readonly string[] HandlingClips = { "Reload", "ReloadLast", "Fire", "FireLast" };

    /// <summary>Share of a bolt's travel spent lifting the handle before it slides back.</summary>
    private const float BoltLiftShare = 0.2f;

    public Weapon Weapon { get; }
    public Animation Anim { get; }
    public Transform Basis { get; }
    public GunCycle Cycle { get; }

    private Transform _mag;
    private Transform _magEnd;
    private BonePose _magRest;
    private Vector3 _magDownLocal;
    private Vector3 _magTopLocal;
    private Vector3 _magBottomLocal;

    private Transform _action;
    private Transform _actionEnd;
    private BonePose _actionFront;
    private BonePose _actionRear;
    private bool _boltLifts;

    private Transform _barrels;
    private Transform _latch;
    private BonePose _barrelsRest;
    private BonePose _latchRest;
    private Quaternion _barrelsOpenRot;
    private Quaternion _latchOpenRot;
    private readonly List<Transform> _shells = new List<Transform>(2);
    private readonly List<BonePose> _shellRest = new List<BonePose>(2);
    private readonly List<Vector3> _shellInBarrelsPos = new List<Vector3>(2);
    private readonly List<Quaternion> _shellInBarrelsRot = new List<Quaternion>(2);

    private GameObject _ammoPropTemplate;
    private bool _overriding;

    /// <summary>Metres the slide, bolt or charging handle moves between its two stops.</summary>
    public float ActionTravel { get; private set; }

    /// <summary>Where the action sits when the gun is ready: 0 = front stop, 1 = rear stop (open-bolt SMG).</summary>
    public float ActionReadyAt { get; private set; }

    /// <summary>Where the action sits after the last shot.</summary>
    public float ActionEmptyAt { get; private set; }

    /// <summary>A bolt handle has to be pushed home by hand; slides and charging handles spring back.</summary>
    public bool ActionSprings => !_boltLifts;

    /// <summary>The pistol locks its slide to the rear, so a button can drop it.</summary>
    public bool HasSlideRelease => _action != null && ActionSprings && ActionReadyAt < 0.5f && ActionEmptyAt > 0.5f;

    /// <summary>Current action position, 0 (front) to 1 (rear).</summary>
    public float ActionPosition;

    /// <summary>How far the seated magazine is pulled out of the gun, in metres.</summary>
    public float MagOffset;

    /// <summary>0 = barrels closed, 1 = fully hinged open.</summary>
    public float BarrelsOpen;

    public bool HasAction => _action != null;

    private GunRig(Weapon weapon)
    {
        Weapon = weapon;
        Basis = weapon.SwayTransform != null ? weapon.SwayTransform : weapon.transform;
        Anim = ToolAnimField?.GetValue(weapon) as Animation;

        Transform root = Anim != null ? Anim.transform : Basis;
        Transform[] all = root.GetComponentsInChildren<Transform>(true);
        FindBones(all);

        BonePose[] before = new BonePose[all.Length];
        for (int i = 0; i < all.Length; i++) before[i] = BonePose.Read(all[i]);
        try
        {
            MeasureRestPose(root);
            MeasureTravel(root);
            Sample(root, "Idle", 0f);
            _ammoPropTemplate = BuildAmmoProp(root);
        }
        finally
        {
            for (int i = 0; i < all.Length; i++)
            {
                if (all[i] != null) before[i].Apply(all[i]);
            }
        }

        int capacity = weapon.Attachments != null ? weapon.Attachments.AmmoPerMag : 1;
        Cycle = new GunCycle(
            _barrels != null ? GunCycle.GunKind.BreakAction : GunCycle.GunKind.Magazine,
            capacity,
            staysOpenWhenEmpty: _action != null && Mathf.Abs(ActionEmptyAt - ActionReadyAt) > 0.5f,
            hasAction: _action != null,
            ammo: weapon.Ammo);
        SnapToState();
    }

    // -------------------------------------------------------------------------
    // Cache
    // -------------------------------------------------------------------------
    private static readonly Dictionary<Weapon, GunRig> Rigs = new Dictionary<Weapon, GunRig>();

    public static GunRig For(Weapon weapon)
    {
        if (weapon == null) return null;
        if (Rigs.TryGetValue(weapon, out GunRig rig)) return rig;

        List<Weapon> dead = null;
        foreach (var kv in Rigs)
        {
            if (kv.Key != null) continue;
            (dead ??= new List<Weapon>()).Add(kv.Key);
        }
        if (dead != null)
        {
            foreach (Weapon key in dead)
            {
                if (Rigs[key]._ammoPropTemplate != null) UnityEngine.Object.Destroy(Rigs[key]._ammoPropTemplate);
                Rigs.Remove(key);
            }
        }

        rig = new GunRig(weapon);
        Rigs[weapon] = rig;
        Plugin.Log.LogInfo(rig.Describe());
        return rig;
    }

    public static bool TryGetExisting(Weapon weapon, out GunRig rig)
    {
        rig = null;
        return weapon != null && Rigs.TryGetValue(weapon, out rig);
    }

    public string Describe()
    {
        return $"Manual reload rig for '{Weapon.name}': {Cycle.Kind}, capacity={Cycle.Capacity}, mag={(_mag != null)}, " +
               $"action={(_action != null ? _action.name : "none")} travel={ActionTravel * 100f:F1}cm ready={ActionReadyAt:F0} empty={ActionEmptyAt:F0} " +
               $"boltLift={_boltLifts}, shells={_shells.Count}, ammoModel={(_ammoPropTemplate != null)}";
    }

    // -------------------------------------------------------------------------
    // Measuring the model
    // -------------------------------------------------------------------------
    private void FindBones(Transform[] all)
    {
        foreach (Transform t in all)
        {
            switch (t.name)
            {
                case "Mag": _mag = t; break;
                case "Mag_end": _magEnd = t; break;
                case "Slide":
                case "Bolt": _action ??= t; break;
                case "Slide_end":
                case "Bolt_end": _actionEnd ??= t; break;
                case "Barrels": _barrels = t; break;
                case "Latch": _latch = t; break;
                case "ShellL":
                case "ShellR": _shells.Add(t); break;
            }
        }
    }

    private bool Sample(Transform root, string clipName, float time)
    {
        AnimationClip clip = Anim != null ? Anim.GetClip(clipName) : null;
        if (clip == null) return false;
        clip.SampleAnimation(root.gameObject, time);
        return true;
    }

    private void MeasureRestPose(Transform root)
    {
        Sample(root, "Idle", 0f);

        if (_mag != null)
        {
            _magRest = BonePose.Read(_mag);
            Vector3 a = _mag.position;
            Vector3 b = _magEnd != null ? _magEnd.position : a - Basis.up * 0.1f;
            // Some models have the bone root at the top of the magazine, others at the floorplate.
            bool rootIsBottom = Vector3.Dot(b - a, Basis.up) > 0f;
            Vector3 top = rootIsBottom ? b : a;
            Vector3 bottom = rootIsBottom ? a : b;
            _magTopLocal = _mag.parent.InverseTransformPoint(top);
            _magBottomLocal = _mag.parent.InverseTransformPoint(bottom);
            _magDownLocal = _mag.parent.InverseTransformDirection((bottom - top).normalized);
        }

        if (_action != null) _actionFront = _actionRear = BonePose.Read(_action);

        if (_barrels != null)
        {
            _barrelsRest = BonePose.Read(_barrels);
            _barrelsOpenRot = _barrelsRest.Rot;
            if (_latch != null)
            {
                _latchRest = BonePose.Read(_latch);
                _latchOpenRot = _latchRest.Rot;
            }
            foreach (Transform shell in _shells)
            {
                _shellRest.Add(BonePose.Read(shell));
                _shellInBarrelsPos.Add(_barrels.InverseTransformPoint(shell.position));
                _shellInBarrelsRot.Add(Quaternion.Inverse(_barrels.rotation) * shell.rotation);
            }
        }
    }

    private void MeasureTravel(Transform root)
    {
        BonePose actionRest = _actionFront;
        BonePose actionFar = _actionFront;
        BonePose actionEmpty = _actionFront;
        float farthest = 0f;
        float widest = 0f;
        float latchWidest = 0f;

        foreach (string clipName in HandlingClips)
        {
            AnimationClip clip = Anim != null ? Anim.GetClip(clipName) : null;
            if (clip == null) continue;

            for (float t = 0f; t <= clip.length + 0.001f; t += 1f / 60f)
            {
                clip.SampleAnimation(root.gameObject, Mathf.Min(t, clip.length));
                if (_action != null)
                {
                    float d = (_action.localPosition - actionRest.Pos).sqrMagnitude;
                    if (d > farthest)
                    {
                        farthest = d;
                        actionFar = BonePose.Read(_action);
                    }
                }
                if (_barrels != null)
                {
                    float angle = Quaternion.Angle(_barrels.localRotation, _barrelsRest.Rot);
                    if (angle > widest)
                    {
                        widest = angle;
                        _barrelsOpenRot = _barrels.localRotation;
                    }
                }
                if (_latch != null)
                {
                    float angle = Quaternion.Angle(_latch.localRotation, _latchRest.Rot);
                    if (angle > latchWidest)
                    {
                        latchWidest = angle;
                        _latchOpenRot = _latch.localRotation;
                    }
                }
            }

            if (clipName == "FireLast" && _action != null)
            {
                clip.SampleAnimation(root.gameObject, clip.length);
                actionEmpty = BonePose.Read(_action);
            }
        }

        if (_action == null) return;

        Sample(root, "Idle", 0f);
        Vector3 restWorld = _action.parent.TransformPoint(actionRest.Pos);
        Vector3 farWorld = _action.parent.TransformPoint(actionFar.Pos);
        ActionTravel = Vector3.Distance(restWorld, farWorld);
        if (ActionTravel < 0.01f)
        {
            // Nothing in the clips moves it, so there is nothing to rack.
            _action = null;
            return;
        }

        bool farIsBehind = Vector3.Dot(farWorld - restWorld, -Basis.forward) > 0f;
        _actionFront = farIsBehind ? actionRest : actionFar;
        _actionRear = farIsBehind ? actionFar : actionRest;
        ActionReadyAt = farIsBehind ? 0f : 1f;

        bool emptyIsAtRest = (actionEmpty.Pos - actionRest.Pos).sqrMagnitude < (actionEmpty.Pos - actionFar.Pos).sqrMagnitude;
        ActionEmptyAt = emptyIsAtRest ? ActionReadyAt : 1f - ActionReadyAt;
        _boltLifts = Quaternion.Angle(actionRest.Rot, actionFar.Rot) > 10f;
    }

    // -------------------------------------------------------------------------
    // World-space points the hands interact with
    // -------------------------------------------------------------------------
    public Vector3 MagDown => _mag != null ? _mag.parent.TransformDirection(_magDownLocal) : -Basis.up;

    /// <summary>Where a hand holds the magazine when it is fully seated: the lower third.</summary>
    public Vector3 MagHoldPoint
    {
        get
        {
            if (_mag == null)
            {
                Transform grip = Weapon.HandModelRight != null ? Weapon.HandModelRight : Basis;
                return grip.position + Basis.forward * 0.05f - Basis.up * 0.06f;
            }
            return _mag.parent.TransformPoint(Vector3.Lerp(_magBottomLocal, _magTopLocal, 0.35f));
        }
    }

    public Vector3 ActionGripPoint
    {
        get
        {
            if (_action == null) return Basis.position;
            // A bolt is worked by its knob; a slide by the serrations at its back end.
            if (_boltLifts && _actionEnd != null) return _actionEnd.position;
            return _action.position - Basis.forward * 0.02f;
        }
    }

    public Vector3 BreechPoint
    {
        get
        {
            if (_barrels == null || _shells.Count == 0) return Basis.position;
            Vector3 sum = Vector3.zero;
            for (int i = 0; i < _shells.Count; i++) sum += _barrels.TransformPoint(_shellInBarrelsPos[i]);
            return sum / _shells.Count;
        }
    }

    /// <summary>A point along the barrels a hand can lift to swing them shut.</summary>
    public Vector3 BarrelGripPoint
    {
        get
        {
            Transform fire = Weapon.Attachments != null ? Weapon.Attachments.FirePoint : null;
            return fire != null ? Vector3.Lerp(BreechPoint, fire.position, 0.45f) : BreechPoint + Basis.forward * 0.2f;
        }
    }

    // -------------------------------------------------------------------------
    // Posing the model
    // -------------------------------------------------------------------------
    private bool ClipIsMovingParts => Anim != null &&
        (Anim.IsPlaying("Fire") || Anim.IsPlaying("FireLast") || Anim.IsPlaying("Inspect"));

    private float RestingActionPosition => Cycle.ActionOpen ? ActionEmptyAt : ActionReadyAt;

    public void SnapToState()
    {
        ActionPosition = RestingActionPosition;
        BarrelsOpen = Cycle.ActionOpen ? 1f : 0f;
        MagOffset = 0f;
    }

    /// <summary>
    /// Moves every part to match the ammo state. Must run after the Animation component has written its pose (LateUpdate).
    /// </summary>
    public void Pose(bool actionInHand, bool magInHand, bool barrelsInHand)
    {
        _overriding = true;
        float dt = Time.deltaTime;
        bool clipOwnsParts = ClipIsMovingParts;

        if (!magInHand) MagOffset = Mathf.MoveTowards(MagOffset, 0f, dt * 0.6f);
        if (_mag != null)
        {
            if (!Cycle.MagIn)
            {
                _mag.localScale = Vector3.zero;
            }
            else
            {
                if (!clipOwnsParts || MagOffset > 0f)
                {
                    _magRest.Apply(_mag);
                    if (MagOffset > 0f) _mag.position += MagDown * MagOffset;
                }
                _mag.localScale = _magRest.Scale;
            }
        }

        if (_action != null)
        {
            if (!actionInHand)
            {
                ActionPosition = clipOwnsParts
                    ? RestingActionPosition
                    : Mathf.MoveTowards(ActionPosition, RestingActionPosition, dt * (ActionSprings ? 16f : 6f));
            }
            if (actionInHand || !clipOwnsParts)
            {
                float turn = _boltLifts ? Mathf.Clamp01(ActionPosition / BoltLiftShare) : ActionPosition;
                float slide = _boltLifts ? Mathf.Clamp01((ActionPosition - BoltLiftShare) / (1f - BoltLiftShare)) : ActionPosition;
                _action.localPosition = Vector3.LerpUnclamped(_actionFront.Pos, _actionRear.Pos, slide);
                _action.localRotation = Quaternion.SlerpUnclamped(_actionFront.Rot, _actionRear.Rot, turn);
            }
        }

        if (_barrels != null)
        {
            if (!barrelsInHand) BarrelsOpen = Mathf.MoveTowards(BarrelsOpen, Cycle.ActionOpen ? 1f : 0f, dt * 7f);
            PoseBarrels();
        }
    }

    private void PoseBarrels()
    {
        _barrels.localPosition = _barrelsRest.Pos;
        _barrels.localRotation = Quaternion.Slerp(_barrelsRest.Rot, _barrelsOpenRot, BarrelsOpen);
        if (_latch != null)
        {
            // The lever kicks over as the barrels drop, then falls back.
            float kick = Mathf.Sin(Mathf.Clamp01(BarrelsOpen) * Mathf.PI);
            _latch.localPosition = _latchRest.Pos;
            _latch.localRotation = Quaternion.Slerp(_latchRest.Rot, _latchOpenRot, kick);
        }
        for (int i = 0; i < _shells.Count; i++)
        {
            bool visible = !Cycle.ActionOpen || i < Cycle.Reserve;
            _shells[i].SetPositionAndRotation(
                _barrels.TransformPoint(_shellInBarrelsPos[i]),
                _barrels.rotation * _shellInBarrelsRot[i]);
            _shells[i].localScale = visible ? _shellRest[i].Scale : Vector3.zero;
        }
    }

    /// <summary>Hands the model back to the game's animations (automatic mode, or somebody else holding the gun).</summary>
    public void Release()
    {
        if (!_overriding) return;
        _overriding = false;
        if (_mag != null) _magRest.Apply(_mag);
        if (_action != null) (ActionReadyAt < 0.5f ? _actionFront : _actionRear).Apply(_action);
        if (_barrels != null) _barrelsRest.Apply(_barrels);
        if (_latch != null) _latchRest.Apply(_latch);
        for (int i = 0; i < _shells.Count; i++) _shellRest[i].Apply(_shells[i]);
    }

    // -------------------------------------------------------------------------
    // Loose magazine / shells, cut out of the gun's own skinned mesh
    // -------------------------------------------------------------------------
    /// <summary>
    /// A standalone copy of this gun's magazine (or shells). The meshes are not CPU-readable, so instead of cutting
    /// triangles out, the copy skins every other part of the gun to a zero-scale bone, which collapses it to nothing.
    /// Root origin is where a hand holds it; root forward/up match the gun when it is seated.
    /// </summary>
    public GameObject CreateAmmoProp(int shellCount)
    {
        if (_ammoPropTemplate == null) return null;
        GameObject prop = UnityEngine.Object.Instantiate(_ammoPropTemplate);
        prop.name = "HTFVR_LooseAmmo";
        if (_barrels != null)
        {
            for (int i = 0; i < _shells.Count; i++)
            {
                Transform bone = prop.transform.Find(_shells[i].name);
                if (bone != null && i >= shellCount) bone.localScale = Vector3.zero;
            }
        }
        prop.SetActive(true);
        return prop;
    }

    private GameObject BuildAmmoProp(Transform root)
    {
        List<Transform> keep = new List<Transform>();
        if (_barrels != null) keep.AddRange(_shells);
        else if (_mag != null) keep.Add(_mag);
        if (keep.Count == 0) return null;

        SkinnedMeshRenderer body = null;
        foreach (SkinnedMeshRenderer smr in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            if (Weapon.HandsMesh == smr || smr.name == "Hands") continue;
            if (Array.IndexOf(smr.bones, keep[0]) < 0) continue;
            body = smr;
            break;
        }
        if (body == null) return null;

        Vector3 origin = _barrels != null ? BreechPoint : MagHoldPoint;
        Vector3 up = _barrels != null ? Basis.up : -MagDown;
        Vector3 forward = Vector3.ProjectOnPlane(Basis.forward, up).normalized;

        GameObject prop = new GameObject("HTFVR_LooseAmmoTemplate");
        prop.hideFlags = HideFlags.HideAndDontSave;
        prop.transform.SetPositionAndRotation(origin, Quaternion.LookRotation(forward, up));

        Transform collapsed = new GameObject("Collapsed").transform;
        collapsed.SetParent(prop.transform, false);
        collapsed.localScale = Vector3.zero;

        Transform[] bones = body.bones;
        for (int i = 0; i < bones.Length; i++)
        {
            Transform source = bones[i];
            if (source == null || !keep.Contains(source))
            {
                bones[i] = collapsed;
                continue;
            }
            Transform copy = new GameObject(source.name).transform;
            copy.SetPositionAndRotation(source.position, source.rotation);
            copy.localScale = source.lossyScale;
            copy.SetParent(prop.transform, true);
            bones[i] = copy;
        }

        GameObject skin = UnityEngine.Object.Instantiate(body.gameObject, prop.transform);
        skin.name = "Skin";
        skin.SetActive(true);
        for (int i = skin.transform.childCount - 1; i >= 0; i--)
        {
            UnityEngine.Object.Destroy(skin.transform.GetChild(i).gameObject);
        }
        SkinnedMeshRenderer skinRenderer = skin.GetComponent<SkinnedMeshRenderer>();
        skinRenderer.bones = bones;
        skinRenderer.rootBone = prop.transform;
        skinRenderer.localBounds = new Bounds(Vector3.zero, Vector3.one * 0.4f);
        skinRenderer.enabled = true;

        UnityEngine.Object.DontDestroyOnLoad(prop);
        prop.SetActive(false);
        return prop;
    }
}
