using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace HowToFishVR;

/// <summary>
/// Turns the game's flat screen UI into panels that float in the world.
/// This file tracks the game's canvases and decides where each one goes; the mod's own panels are in
/// VRUIManager.Panels.cs and the laser pointer is in VRUIManager.Laser.cs.
/// </summary>
[DefaultExecutionOrder(10010)]
public partial class VRUIManager : MonoBehaviour
{
    public static VRUIManager Instance { get; private set; }

    public int ConvertedCanvasLayerMask { get; } = (1 << 0) | (1 << 5);

    private static readonly FieldInfo CanvasInstanceField = AccessTools.Field(typeof(CanvasManager), "_instance");
    private static readonly FieldInfo HowToFishTitleField = AccessTools.Field(typeof(CanvasManager), "_howToFishTitle");
    private static readonly FieldInfo MainMenuListsField = AccessTools.Field(typeof(CanvasManager), "_allMainMenuButtons");
    private static readonly FieldInfo MainMenuGroupField = AccessTools.Field(typeof(CanvasManager), "_mainMenuCanvas");
    private static readonly FieldInfo PauseInstanceField = AccessTools.Field(typeof(PauseManager), "_instance");
    private static readonly FieldInfo PauseMainScreenField = AccessTools.Field(typeof(PauseManager), "_mainScreen");

    private enum CanvasRole
    {
        Hud,
        MainMenu,
        Pause,
        Journal,
        /// <summary>Version number and loading text. Only wanted on top of a menu.</summary>
        Corner,
        /// <summary>Full-screen tint, drawn as a sphere around the head by VRRigManager instead.</summary>
        Tint
    }

    private class TrackedCanvas
    {
        public Canvas Canvas;
        public CanvasRole Role;
        public RectTransform Rect;
        public CanvasScaler Scaler;
        public RenderMode OrigRenderMode;
        public Vector3 OrigLocalScale;
        public Vector2 OrigSizeDelta;
        public Vector2 OrigAnchorMin;
        public Vector2 OrigAnchorMax;
        public Vector2 OrigPivot;
        public Vector2 VirtualSize;
        public bool Converted;
    }

    /// <summary>The HUD hugs the screen corners. A smaller virtual screen of the same width makes everything on it bigger.</summary>
    private const float HudZoom = 1.25f;

    /// <summary>Metres per canvas pixel at the default 1.35 m.</summary>
    private const float HudPixel = 0.00090f;
    private const float MenuPixel = 0.00117f;
    private const float JournalPixel = 0.00103f;

    private readonly List<TrackedCanvas> _trackedCanvases = new List<TrackedCanvas>();
    private readonly Dictionary<GameObject, int> _savedObjectLayers = new Dictionary<GameObject, int>();
    private readonly Dictionary<Graphic, Material> _savedGraphicMaterials = new Dictionary<Graphic, Material>();
    private readonly Dictionary<TMP_Text, Material> _savedTmpMaterials = new Dictionary<TMP_Text, Material>();
    private readonly Dictionary<Material, Material> _onTopCopies = new Dictionary<Material, Material>();
    private readonly HashSet<Material> _onTopMaterials = new HashSet<Material>();
    private readonly List<(Material source, Material copy)> _animatedMaterials = new List<(Material, Material)>();
    private readonly List<Graphic> _tempGraphics = new List<Graphic>(128);
    private readonly List<TMP_SubMeshUI> _tempTmpSubMeshes = new List<TMP_SubMeshUI>(32);
    private float _nextCanvasScanTime;
    private int _nextCanvasToRefresh;

    // What is on screen right now
    private bool _inMainMenu;
    private bool _customizing;
    private bool _menuOpen;
    private bool _typingChat;
    private bool _mainListVisible;
    private bool _pauseListVisible;
    private bool _mainMenuOnWrist;

    // Where an open menu hangs. Kept relative to the play space, so it stays put when the head moves
    // but comes along when the player, or the boat under them, does.
    private bool _anchorValid;
    private bool _anchorIsMainMenu;
    private Vector3 _anchorLocalEye;
    private float _anchorLocalYaw;
    private Vector3 _menuEyePos;
    private Vector3 _menuAnchorPos;
    private Quaternion _menuAnchorRot = Quaternion.identity;

    // The HUD trails the head a little
    private Vector3 _hudSmoothedOffset = new Vector3(0f, 0f, 1.35f);
    private Quaternion _hudSmoothedRot = Quaternion.identity;
    private bool _hudInitialized;
    private bool _gazeOnInGameUI;

    private static float MenuDistance => Mathf.Clamp(VRConfig.HudDistance.Value, 0.7f, 2.5f);

    /// <summary>Panels keep the same apparent size whatever distance the player picked.</summary>
    private static float SizeFactor => VRConfig.HudScale.Value * (MenuDistance / 1.35f);

    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }
        Instance = this;
        DontDestroyOnLoad(gameObject);

        CreateLaser();
        CreatePanels();
    }

    private void OnDestroy()
    {
        RestoreAllCanvases();
    }

    private void LateUpdate()
    {
        if (VRRigManager.Instance == null || !VRRigManager.Instance.IsVRActive)
        {
            RestoreAllCanvases();
            HideAllPanels();
            HideLaser();
            return;
        }

        if (Time.unscaledTime >= _nextCanvasScanTime)
        {
            _nextCanvasScanTime = Time.unscaledTime + 0.25f;
            ScanForOverlayCanvases();
        }
        RefreshOneCanvas();
        SyncAnimatedMaterials();

        RefreshMenuState();
        UpdateGamePanels(advanceTimers: true);
        UpdateLaserPointerAndEvents();
        VRRigManager.Instance.UpdateWatch();
    }

    /// <summary>Moves everything again with the newest head pose, right before the eyes are drawn.</summary>
    public void SyncCanvasesImmediate()
    {
        if (VRRigManager.Instance == null || !VRRigManager.Instance.IsVRActive) return;
        RefreshMenuState();
        UpdateGamePanels(advanceTimers: false);
    }

    public void RequestMenuRecenter()
    {
        _anchorValid = false;
        _hudInitialized = false;
    }

    private void UpdateGamePanels(bool advanceTimers)
    {
        var vr = VRRigManager.Instance;
        UpdateMenuAnchor(vr);
        UpdateHudPose(vr);
        UpdateWristMenu(vr, advanceTimers);
        UpdateCanvasTransforms();
        UpdatePanels(vr, advanceTimers);
    }

    private void RefreshMenuState()
    {
        bool paused = PauseManager.IsPaused;
        _inMainMenu = MainMenuManager.IsInMenu && !Player.LocalPlayer;
        _customizing = _inMainMenu && LocalSkin.IsInSkinCustomization;
        _menuOpen = MainMenuManager.IsInMenu || paused || PlayerThinking.IsThinking;
        _typingChat = ChatManager.IsTyping && !_menuOpen;

        var cm = CanvasInstanceField?.GetValue(null) as CanvasManager;
        var lists = cm != null ? MainMenuListsField?.GetValue(cm) as List<GameObject> : null;
        _mainListVisible = _inMainMenu && !paused && lists != null && lists.Count > 0 &&
                           lists[0] != null && lists[0].activeInHierarchy;

        _pauseListVisible = paused && !MainMenuManager.IsInMenu && IsPauseListOpen();
        _mainMenuOnWrist = _mainListVisible && VRConfig.WristMainMenu.Value;
    }

    private static bool IsPauseListOpen()
    {
        var pause = PauseInstanceField?.GetValue(null) as PauseManager;
        var main = pause != null ? PauseMainScreenField?.GetValue(pause) as GameObject : null;
        return main != null && main.activeInHierarchy;
    }

    /// <summary>One step back in whatever menu is open. Returns false when there is nothing to go back from.</summary>
    public bool GoBack()
    {
        if (_keyboard.IsOpen)
        {
            _keyboard.Close(submit: false);
            return true;
        }

        if (PauseManager.IsPaused)
        {
            // Pausing again while paused is how the game returns to the first pause screen.
            bool onFirstScreen = MainMenuManager.IsInMenu || IsPauseListOpen();
            PauseManager.TogglePause(!onFirstScreen);
            return true;
        }

        if (!MainMenuManager.IsInMenu) return false;
        foreach (TrackedCanvas tc in _trackedCanvases)
        {
            if (tc.Role != CanvasRole.MainMenu || tc.Canvas == null) continue;
            foreach (Button b in tc.Canvas.GetComponentsInChildren<Button>(false))
            {
                if (b.name != "BackButton" || !b.IsInteractable()) continue;
                b.onClick.Invoke();
                return true;
            }
        }
        return false;
    }

    // -------------------------------------------------------------------------
    // Placement
    // -------------------------------------------------------------------------
    private void UpdateMenuAnchor(VRRigManager vr)
    {
        bool wanted = _menuOpen || _typingChat || _keyboard.IsOpen;
        if (wanted && (!_anchorValid || _anchorIsMainMenu != _inMainMenu))
        {
            Vector3 forward = Vector3.ProjectOnPlane(vr.HeadWorldRot * Vector3.forward, Vector3.up);
            float yaw = _inMainMenu ? vr.MenuReferenceYaw
                : forward.sqrMagnitude > 0.001f ? Quaternion.LookRotation(forward).eulerAngles.y
                : vr.RigWorldRot.eulerAngles.y;
            _anchorLocalEye = Quaternion.Inverse(vr.RigWorldRot) * (vr.HeadWorldPos - vr.RigWorldPos);
            _anchorLocalYaw = yaw - vr.RigWorldRot.eulerAngles.y;
            _anchorIsMainMenu = _inMainMenu;
            _anchorValid = true;
        }
        else if (!wanted)
        {
            // The last spot is kept, a closing menu fades out where it was.
            _anchorValid = false;
        }

        _menuEyePos = vr.RigWorldPos + vr.RigWorldRot * _anchorLocalEye;
        _menuAnchorRot = vr.RigWorldRot * Quaternion.Euler(0f, _anchorLocalYaw, 0f);
        _menuAnchorPos = _menuEyePos + _menuAnchorRot * new Vector3(0f, -0.05f, MenuDistance);
    }

    private void UpdateHudPose(VRRigManager vr)
    {
        Vector3 forward = vr.HeadWorldRot * Vector3.forward;
        Vector3 flat = new Vector3(forward.x, Mathf.Clamp(forward.y * 0.45f, -0.35f, 0.35f), forward.z).normalized;
        if (flat.sqrMagnitude < 0.01f) flat = Vector3.forward;
        Quaternion rot = Quaternion.LookRotation(flat, Vector3.up);
        Vector3 offset = flat * MenuDistance;

        float t = _hudInitialized ? Mathf.Clamp01(Time.unscaledDeltaTime * 11f) : 1f;
        _hudInitialized = true;
        _hudSmoothedOffset = Vector3.Lerp(_hudSmoothedOffset, offset, t);
        _hudSmoothedRot = Quaternion.Slerp(_hudSmoothedRot, rot, t);
    }

    private void UpdateCanvasTransforms()
    {
        var vr = VRRigManager.Instance;
        Vector3 hudPos = vr.HeadWorldPos + _hudSmoothedOffset;
        for (int i = _trackedCanvases.Count - 1; i >= 0; i--)
        {
            TrackedCanvas tc = _trackedCanvases[i];
            if (tc.Canvas == null || tc.Rect == null)
            {
                _trackedCanvases.RemoveAt(i);
                continue;
            }
            if (!tc.Converted || !tc.Canvas.gameObject.activeInHierarchy) continue;

            switch (tc.Role)
            {
                case CanvasRole.Tint:
                    tc.Rect.localScale = Vector3.zero;
                    break;
                case CanvasRole.MainMenu when _mainMenuOnWrist:
                    Put(tc, _wristMenuPos, _wristMenuRot, WristMenuAlpha > 0.005f ? WristListPixel * _wristPop : 0f);
                    break;
                case CanvasRole.MainMenu:
                case CanvasRole.Pause:
                    Put(tc, _menuAnchorPos, _menuAnchorRot, MenuPixel * SizeFactor);
                    break;
                case CanvasRole.Journal:
                    Put(tc, _menuAnchorPos, _menuAnchorRot, JournalPixel * SizeFactor);
                    break;
                case CanvasRole.Corner when _menuOpen:
                    Put(tc, _menuAnchorPos, _menuAnchorRot, MenuPixel * SizeFactor);
                    break;
                case CanvasRole.Corner when Player.LocalPlayer != null:
                    // Nobody needs a version number in the corner of their eye while playing.
                    tc.Rect.localScale = Vector3.zero;
                    break;
                default:
                    Put(tc, hudPos, _hudSmoothedRot, HudPixel * SizeFactor);
                    break;
            }
        }
    }

    private static void Put(TrackedCanvas tc, Vector3 pos, Quaternion rot, float pixel)
    {
        // Canvases the game stacks on top of each other sit a hair closer.
        float depth = -Mathf.Clamp(tc.Canvas.sortingOrder, -20, 50) * 0.0006f;
        tc.Rect.SetPositionAndRotation(pos + rot * new Vector3(0f, 0f, depth), rot);
        SetWorldAdjustedScale(tc.Rect, pixel * (1080f / Mathf.Max(240f, tc.VirtualSize.y)));
    }

    private static void SetWorldAdjustedScale(RectTransform rect, float desiredLossyScale)
    {
        Transform parent = rect.parent;
        if (parent != null)
        {
            Vector3 ps = parent.lossyScale;
            float sx = Mathf.Abs(ps.x) > 0.0001f ? desiredLossyScale / ps.x : desiredLossyScale;
            float sy = Mathf.Abs(ps.y) > 0.0001f ? desiredLossyScale / ps.y : desiredLossyScale;
            float sz = Mathf.Abs(ps.z) > 0.0001f ? desiredLossyScale / ps.z : desiredLossyScale;
            rect.localScale = new Vector3(sx, sy, sz);
        }
        else
        {
            rect.localScale = Vector3.one * desiredLossyScale;
        }
    }

    // -------------------------------------------------------------------------
    // Taking over the game's canvases
    // -------------------------------------------------------------------------
    private static CanvasRole RoleOf(string name)
    {
        bool Has(string part) => name.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0;
        if (Has("MainMenu")) return CanvasRole.MainMenu;
        if (Has("Pause")) return CanvasRole.Pause;
        if (Has("Thinking")) return CanvasRole.Journal;
        if (Has("Perma")) return CanvasRole.Corner;
        if (Has("Underwater")) return CanvasRole.Tint;
        return CanvasRole.Hud;
    }

    private static bool IsZoomedHud(string name) =>
        name == "MainCanvas" || name == "ChatCanvas" || name == "BossCanvas" || name == "NPCCanvas";

    private void ScanForOverlayCanvases()
    {
        _trackedCanvases.RemoveAll(t => t.Canvas == null);
        bool anyConvertedNow = false;

        foreach (Canvas c in FindObjectsByType<Canvas>(FindObjectsInactive.Include))
        {
            if (c == null || !c.isRootCanvas || c.transform.IsChildOf(transform)) continue;

            TrackedCanvas tc = _trackedCanvases.Find(t => t.Canvas == c);
            if (tc == null)
            {
                // World canvases (name tags, red dot sights, boat radar, signs) already work in VR.
                if (c.renderMode == RenderMode.WorldSpace) continue;

                RectTransform rt = c.GetComponent<RectTransform>();
                CanvasScaler scaler = c.GetComponent<CanvasScaler>();
                Vector2 virtualSize = ComputeVirtualCanvasSize(rt, scaler);
                if (IsZoomedHud(c.name)) virtualSize /= HudZoom;

                tc = new TrackedCanvas
                {
                    Canvas = c,
                    Role = RoleOf(c.name),
                    Rect = rt,
                    Scaler = scaler,
                    OrigRenderMode = c.renderMode,
                    OrigLocalScale = rt.localScale,
                    OrigSizeDelta = rt.sizeDelta,
                    OrigAnchorMin = rt.anchorMin,
                    OrigAnchorMax = rt.anchorMax,
                    OrigPivot = rt.pivot,
                    VirtualSize = virtualSize
                };
                _trackedCanvases.Add(tc);
            }

            if (!tc.Converted)
            {
                ConvertToWorldSpace(tc);
                anyConvertedNow = true;
            }
        }

        if (anyConvertedNow)
        {
            Canvas.ForceUpdateCanvases();
        }
    }

    /// <summary>Rows and icons get created while playing. One canvas per frame keeps the cost flat.</summary>
    private void RefreshOneCanvas()
    {
        if (_trackedCanvases.Count == 0) return;
        _nextCanvasToRefresh = (_nextCanvasToRefresh + 1) % _trackedCanvases.Count;
        TrackedCanvas tc = _trackedCanvases[_nextCanvasToRefresh];
        if (tc.Canvas == null || !tc.Converted || !tc.Canvas.gameObject.activeInHierarchy) return;
        tc.Canvas.worldCamera = _uiEventCamera;
        PrepareForVR(tc.Canvas.transform);
    }

    private static Vector2 ComputeVirtualCanvasSize(RectTransform rt, CanvasScaler scaler)
    {
        const float targetW = 1920f;
        const float targetH = 1080f;

        if (scaler != null && scaler.uiScaleMode == CanvasScaler.ScaleMode.ScaleWithScreenSize)
        {
            Vector2 refRes = scaler.referenceResolution;
            if (refRes.x > 50f && refRes.y > 50f)
            {
                float scaleFactor = 1f;
                switch (scaler.screenMatchMode)
                {
                    case CanvasScaler.ScreenMatchMode.MatchWidthOrHeight:
                        float logW = Mathf.Log(targetW / refRes.x, 2f);
                        float logH = Mathf.Log(targetH / refRes.y, 2f);
                        scaleFactor = Mathf.Pow(2f, Mathf.Lerp(logW, logH, scaler.matchWidthOrHeight));
                        break;
                    case CanvasScaler.ScreenMatchMode.Expand:
                        scaleFactor = Mathf.Min(targetW / refRes.x, targetH / refRes.y);
                        break;
                    case CanvasScaler.ScreenMatchMode.Shrink:
                        scaleFactor = Mathf.Max(targetW / refRes.x, targetH / refRes.y);
                        break;
                }

                if (scaleFactor > 0.001f)
                {
                    return new Vector2(targetW / scaleFactor, targetH / scaleFactor);
                }
            }
        }
        else if (scaler != null && scaler.uiScaleMode == CanvasScaler.ScaleMode.ConstantPixelSize)
        {
            float sf = Mathf.Max(0.1f, scaler.scaleFactor);
            return new Vector2(targetW / sf, targetH / sf);
        }

        if (rt != null && rt.rect.width > 100f && rt.rect.height > 100f)
        {
            return new Vector2(rt.rect.width, rt.rect.height);
        }

        return new Vector2(targetW, targetH);
    }

    private void ConvertToWorldSpace(TrackedCanvas tc)
    {
        if (tc.Scaler != null) tc.Scaler.enabled = false;

        tc.Canvas.renderMode = RenderMode.WorldSpace;
        tc.Canvas.worldCamera = _uiEventCamera;
        tc.Canvas.additionalShaderChannels |=
            AdditionalCanvasShaderChannels.TexCoord1 |
            AdditionalCanvasShaderChannels.Normal |
            AdditionalCanvasShaderChannels.Tangent;

        GraphicRaycaster gr = tc.Canvas.GetComponent<GraphicRaycaster>();
        if (gr != null) gr.blockingObjects = GraphicRaycaster.BlockingObjects.None;

        Vector2 middle = new Vector2(0.5f, 0.5f);
        tc.Rect.anchorMin = tc.Rect.anchorMax = tc.Rect.pivot = middle;
        tc.Rect.sizeDelta = tc.VirtualSize;

        PrepareForVR(tc.Canvas.transform);
        if (tc.Role == CanvasRole.MainMenu) ArrangeMainMenu(tc.Canvas.transform);
        if (tc.Role == CanvasRole.Corner) HideCornerVersion(tc.Canvas.transform);

        tc.Converted = true;
        Plugin.Log.LogInfo($"Converted canvas '{tc.Canvas.name}' for VR ({tc.Role}, {tc.VirtualSize.x:F0}x{tc.VirtualSize.y:F0})");
    }

    /// <summary>Default layer, so both eye cameras draw it, and materials that no wall can hide.</summary>
    private void PrepareForVR(Transform root)
    {
        EnsureHierarchyLayerFast(root, 0);

        _tempGraphics.Clear();
        root.GetComponentsInChildren(true, _tempGraphics);
        foreach (Graphic g in _tempGraphics)
        {
            if (g is TMP_SubMeshUI) continue;
            if (g is TMP_Text text)
            {
                PrepareText(text);
                continue;
            }

            Material mat = g.material;
            if (mat != null && _onTopMaterials.Contains(mat)) continue;
            if (!_savedGraphicMaterials.ContainsKey(g)) _savedGraphicMaterials[g] = mat;
            g.material = mat == null || mat == g.defaultMaterial ? OnTopDefault() : OnTopCopy(mat, animated: true);
        }

        _tempTmpSubMeshes.Clear();
        root.GetComponentsInChildren(true, _tempTmpSubMeshes);
        foreach (TMP_SubMeshUI sub in _tempTmpSubMeshes)
        {
            Material mat = sub.sharedMaterial;
            if (mat == null || mat == VRControllerIcons.OverlaySpriteMaterial || _onTopMaterials.Contains(mat)) continue;
            sub.sharedMaterial = OnTopCopy(mat, animated: false);
        }
    }

    private void PrepareText(TMP_Text text)
    {
        VRControllerIcons.EnsureRegisteredOnText(text);
        if (!VRUIKit.HasFont && text.font != null) VRUIKit.SetFont(text.font);

        Material mat = text.fontSharedMaterial;
        if (mat == null || _onTopMaterials.Contains(mat)) return;
        if (!_savedTmpMaterials.ContainsKey(text)) _savedTmpMaterials[text] = mat;
        text.fontSharedMaterial = OnTopCopy(mat, animated: false);
        text.SetAllDirty();
    }

    private Material OnTopDefault()
    {
        _onTopMaterials.Add(VRUIKit.Material);
        return VRUIKit.Material;
    }

    private Material OnTopCopy(Material source, bool animated)
    {
        if (_onTopCopies.TryGetValue(source, out Material copy) && copy != null) return copy;
        copy = new Material(source) { name = source.name + "_HTFVR" };
        VRUIKit.DrawOnTop(copy);
        _onTopCopies[source] = copy;
        _onTopMaterials.Add(copy);
        if (animated) _animatedMaterials.Add((source, copy));
        return copy;
    }

    /// <summary>
    /// The game drives some of its UI through material values (health, hunger, damage vignette, the journal opening).
    /// It keeps writing to the material it knows, so pass that on to the copy that is actually shown.
    /// </summary>
    private void SyncAnimatedMaterials()
    {
        for (int i = _animatedMaterials.Count - 1; i >= 0; i--)
        {
            (Material source, Material copy) = _animatedMaterials[i];
            if (source == null || copy == null)
            {
                _animatedMaterials.RemoveAt(i);
                continue;
            }
            copy.CopyPropertiesFromMaterial(source);
            VRUIKit.DrawOnTop(copy);
        }
    }

    private void EnsureHierarchyLayerFast(Transform root, int targetLayer)
    {
        if (root == null) return;
        GameObject go = root.gameObject;
        if (go.layer != targetLayer)
        {
            if (!_savedObjectLayers.ContainsKey(go))
            {
                _savedObjectLayers[go] = go.layer;
            }
            go.layer = targetLayer;
        }

        int childCount = root.childCount;
        for (int i = 0; i < childCount; i++)
        {
            EnsureHierarchyLayerFast(root.GetChild(i), targetLayer);
        }
    }

    private void RestoreAllCanvases()
    {
        if (_trackedCanvases.Count == 0) return;
        RestorePanelsTakenFromGame();

        foreach (var kv in _savedGraphicMaterials)
        {
            if (kv.Key != null) kv.Key.material = kv.Value;
        }
        _savedGraphicMaterials.Clear();

        foreach (var kv in _savedTmpMaterials)
        {
            if (kv.Key != null && kv.Value != null) kv.Key.fontSharedMaterial = kv.Value;
        }
        _savedTmpMaterials.Clear();

        foreach (TrackedCanvas tc in _trackedCanvases)
        {
            if (!tc.Converted || tc.Canvas == null) continue;
            tc.Canvas.renderMode = tc.OrigRenderMode;
            tc.Canvas.worldCamera = null;
            if (tc.Scaler != null) tc.Scaler.enabled = true;
            tc.Rect.anchorMin = tc.OrigAnchorMin;
            tc.Rect.anchorMax = tc.OrigAnchorMax;
            tc.Rect.pivot = tc.OrigPivot;
            tc.Rect.localScale = tc.OrigLocalScale;
            tc.Rect.sizeDelta = tc.OrigSizeDelta;
        }
        _trackedCanvases.Clear();

        foreach (var kv in _savedObjectLayers)
        {
            if (kv.Key != null) kv.Key.layer = kv.Value;
        }
        _savedObjectLayers.Clear();
        _anchorValid = false;
        _hudInitialized = false;
    }

    private static void SetWidgetActiveSafe(GameObject go, bool active)
    {
        if (go != null && go.activeSelf != active)
        {
            go.SetActive(active);
        }
    }

    // -------------------------------------------------------------------------
    // Helpers for the rest of the mod
    // -------------------------------------------------------------------------
    /// <summary>
    /// Is the player looking at any of their UI? The desktop spectator overlay hides while they are, so viewers
    /// don't see everything twice.
    /// </summary>
    public bool IsPlayerLookingAtInGameUI()
    {
        var vr = VRRigManager.Instance;
        if (vr == null || !vr.IsVRActive) return false;

        Vector3 head = vr.HeadWorldPos;
        Vector3 forward = vr.HeadWorldRot * Vector3.forward;
        float AngleTo(Vector3 point) => Vector3.Angle(forward, point - head);

        if (WristMenuAlpha > (_gazeOnInGameUI ? 0.08f : 0.16f)) return _gazeOnInGameUI = true;
        if (_menuOpen || _typingChat || NpcUI.NPCDialougeOpen)
        {
            Vector3 panel = _menuOpen || _typingChat ? _menuAnchorPos : head + _hudSmoothedOffset;
            return _gazeOnInGameUI = AngleTo(panel) < (_gazeOnInGameUI ? 46f : 38f);
        }
        if (VRConfig.WristHud.Value) return _gazeOnInGameUI = _wristHudAlpha > 0.3f;

        // The floating HUD: inventory along the bottom, boss bar along the top.
        float px = HudPixel * SizeFactor;
        Vector3 centre = head + _hudSmoothedOffset;
        float limit = _gazeOnInGameUI ? 19.5f : 14.5f;
        bool looking = AngleTo(centre + _hudSmoothedRot * new Vector3(0f, -415f * px, 0f)) < limit;
        try
        {
            looking |= PlayerUI.BossCanvasActive && BossManager.Boss != null &&
                       AngleTo(centre + _hudSmoothedRot * new Vector3(0f, 430f * px, 0f)) < limit;
        }
        catch { /* no boss set up on this island */ }
        return _gazeOnInGameUI = looking;
    }

    /// <summary>Where on an element's canvas something in the world appears to be, seen from the head.</summary>
    public static Vector3 ProjectWorldOntoCanvas(Transform uiElement, Vector3 worldTargetPos, out bool isInFront)
    {
        isInFront = false;
        if (VRRigManager.Instance == null || uiElement == null) return Vector3.zero;

        Vector3 eyeOrigin = VRRigManager.Instance.HeadWorldPos;
        Vector3 headFwd = VRRigManager.Instance.HeadWorldRot * Vector3.forward;
        Vector3 toTarget = worldTargetPos - eyeOrigin;
        if (toTarget.sqrMagnitude < 0.0001f) return uiElement.position;

        Vector3 dir = toTarget.normalized;
        if (Vector3.Dot(dir, headFwd) <= 0.08f)
        {
            return eyeOrigin - headFwd * 2f;
        }

        Canvas parentCanvas = uiElement.GetComponentInParent<Canvas>();
        if (parentCanvas != null)
        {
            Canvas rootCanvas = parentCanvas.rootCanvas != null ? parentCanvas.rootCanvas : parentCanvas;
            Plane plane = new Plane(rootCanvas.transform.forward, rootCanvas.transform.position);
            if (plane.Raycast(new Ray(eyeOrigin, dir), out float enter) && enter > 0.05f && enter < 12f)
            {
                isInFront = true;
                return eyeOrigin + dir * enter;
            }
        }

        isInFront = true;
        return eyeOrigin + dir * VRConfig.HudDistance.Value;
    }
}
