using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace HowToFishVR;

/// <summary>The mod's own panels: title, VR settings, wrist menu, wrist HUD, journal buttons, keyboard.</summary>
public partial class VRUIManager
{
    public bool IsLeftMenuWrist { get; private set; } = true;
    public float WristMenuAlpha { get; private set; }

    private const float WristListPixel = 0.00038f;
    private const float WristMenuPixel = 0.00028f;
    private const float WristHudPixel = 0.00024f;
    private const float WristOpenDelay = 0.3f;

    // Title floating above the main menu
    private Canvas _titleCanvas;
    private RectTransform _titleHolder;
    private TextMeshProUGUI _titleFallback;
    private TextMeshProUGUI _titleHint;
    private GameObject _titleClone;
    private GameObject _gameTitle;
    private Vector3 _gameTitleScale = Vector3.one;
    private bool _gameTitleHidden;

    // VR settings next to the main and pause menus
    private Canvas _settingsCanvas;
    private readonly List<(VRButton button, Func<string> text)> _settings = new List<(VRButton, Func<string>)>();

    // Wrist menu
    private Canvas _wristCanvas;
    private Canvas _listPad;
    private TextMeshProUGUI _wristStatus;
    private VRButton _wristReload;
    private VRButton _wristDrop;
    private VRButton _wristChat;
    private bool _wristMenuOpen;
    private float _wristGlanceTime;
    private bool _wristPoseValid;
    private Vector3 _wristMenuPos;
    private Quaternion _wristMenuRot = Quaternion.identity;
    private float _wristPop = 1f;

    // Wrist HUD option
    private Canvas _wristHudCanvas;
    private readonly List<RectOverride> _wristHudItems = new List<RectOverride>();
    private CanvasGroup _hudGroup;
    private float _wristHudAlpha;

    private Canvas _journalBar;

    // "Your menu is over there"
    private Canvas _fetchCanvas;
    private CanvasGroup _fetchGroup;
    private VRButton _fetchButton;
    private bool _fetchShown;
    private Vector3 _fetchOffset;

    private readonly List<RectOverride> _mainMenuMoves = new List<RectOverride>();
    private VRKeyboard _keyboard;

    // -------------------------------------------------------------------------
    // Construction
    // -------------------------------------------------------------------------
    private void CreatePanels()
    {
        CreateTitle();
        CreateSettingsPanel();
        CreateWristMenu();
        CreateJournalBar();
        CreateFetchButton();
        _wristHudCanvas = VRUIKit.NewCanvas(transform, "HTFVR_WristHud", new Vector2(1040f, 230f), 55, _uiEventCamera, clickable: false);
        _keyboard = new VRKeyboard(transform, _uiEventCamera);
    }

    private void CreateTitle()
    {
        _titleCanvas = VRUIKit.NewCanvas(transform, "HTFVR_Title", new Vector2(1600f, 880f), -3, _uiEventCamera, clickable: false);
        Transform root = _titleCanvas.transform;

        var holder = new GameObject("TitleHolder", typeof(RectTransform));
        holder.transform.SetParent(root, false);
        _titleHolder = (RectTransform)holder.transform;
        VRUIKit.Place(_titleHolder, new Vector2(0f, 155f), new Vector2(1400f, 340f));

        _titleFallback = VRUIKit.Label(_titleHolder, "Fallback", Vector2.zero, new Vector2(1400f, 340f), "HOW TO FISH", 116f);

        Image pill = VRUIKit.Box(root, "Hint", new Vector2(0f, -205f), new Vector2(1240f, 100f), VRUIKit.PanelColor, VRUIKit.Accent);
        _titleHint = VRUIKit.Label(pill.transform, "Text", Vector2.zero, new Vector2(1200f, 90f), "", 48f);
        VRUIKit.Label(root, "Version", new Vector2(0f, -290f), new Vector2(1200f, 56f),
            $"Game {Application.version}  \u2022  VR mod v{Plugin.PluginVersion}", 38f);
    }

    private void CreateSettingsPanel()
    {
        const float w = 470f, rowH = 66f, gap = 10f;
        var rows = new (string name, Func<string> text, Action click)[]
        {
            ("Reload", () => "Reloading: " + (VRConfig.AutoReloadWeapons.Value ? Value("AUTOMATIC") : Value("MANUAL")), ToggleReloadMode),
            ("Hints", () => "Reload hints: " + OnOff(VRConfig.ReloadHints.Value), () => Toggle(VRConfig.ReloadHints)),
            ("Turn", () => "Turning: " + Value(VRConfig.TurnMode.Value == VRTurnMode.Snap ? $"SNAP {VRConfig.SnapTurnAngle.Value:F0}\u00B0" : "SMOOTH"), ToggleTurning),
            ("Hand", () => "Main hand: " + Value(VRConfig.DominantHand.Value == VRDominantHand.Right ? "RIGHT" : "LEFT"), ToggleMainHand),
            ("Seat", () => "Playing: " + Value(VRConfig.SeatedMode.Value ? "SEATED" : "STANDING"), ToggleSeated),
            ("Hud", () => "HUD: " + Value(VRConfig.WristHud.Value ? "ON WRIST" : "FLOATING"), () => Toggle(VRConfig.WristHud)),
            ("Recenter", () => "Recenter view", () => VRRigManager.Instance?.Recenter())
        };

        float h = 92f + rows.Length * (rowH + gap) + 14f;
        _settingsCanvas = VRUIKit.NewCanvas(transform, "HTFVR_Settings", new Vector2(w, h), 40, _uiEventCamera, clickable: true);
        Transform root = _settingsCanvas.transform;
        VRUIKit.Box(root, "Panel", Vector2.zero, new Vector2(w, h), VRUIKit.PanelColor, VRUIKit.Accent, blocksLaser: true);
        float y = h * 0.5f - 46f;
        VRUIKit.Label(root, "Title", new Vector2(0f, y), new Vector2(w, 60f), $"<color={VRUIKit.AccentHex}>VR settings</color>", 36f);
        y -= 46f + rowH * 0.5f;
        foreach (var (name, text, click) in rows)
        {
            VRButton b = VRUIKit.Button(root, name, new Vector2(0f, y), new Vector2(w - 40f, rowH), text(), 28f, () => { click(); RefreshSettingTexts(); });
            _settings.Add((b, text));
            y -= rowH + gap;
        }
    }

    private void CreateWristMenu()
    {
        _listPad = VRUIKit.NewCanvas(transform, "HTFVR_MainMenuPad", new Vector2(380f, 660f), -5, _uiEventCamera, clickable: false);
        VRUIKit.Box(_listPad.transform, "Panel", Vector2.zero, new Vector2(380f, 660f), VRUIKit.PanelColor, VRUIKit.Accent);

        Vector2 size = new Vector2(920f, 640f);
        _wristCanvas = VRUIKit.NewCanvas(transform, "HTFVR_WristMenu", size, 60, _uiEventCamera, clickable: true);
        Transform root = _wristCanvas.transform;
        VRUIKit.Box(root, "Panel", Vector2.zero, size, VRUIKit.PanelColor, VRUIKit.Accent, blocksLaser: true);
        _wristStatus = VRUIKit.Label(root, "Status", new Vector2(0f, 258f), new Vector2(840f, 60f), "", 34f);

        VRButton Half(string name, int side, float y, string text, Action click) =>
            VRUIKit.Button(root, name, new Vector2(side * 215f, y), new Vector2(410f, 104f), text, 31f, click);

        Half("Pause", -1, 160f, "Pause menu", () => { CloseWristMenu(); PauseManager.TogglePause(true); });
        Half("Journal", 1, 160f, "Journal", () => { CloseWristMenu(); VRInputManager.TriggerJournalToggle(); });
        _wristReload = VRUIKit.Button(root, "Reload", new Vector2(0f, 40f), new Vector2(840f, 104f), "", 31f, ToggleReloadMode);
        _wristDrop = Half("Drop", -1, -80f, "Drop item", VRInputManager.TriggerDropHeldItemImmediate);
        Half("Holster", 1, -80f, "Empty hands", () => VRInputManager.SelectInventorySlot(-1));
        _wristChat = Half("Chat", -1, -200f, "Chat", () => { CloseWristMenu(); ChatManager.ToggleChat(true); });
        Half("Recenter", 1, -200f, "Recenter view", () => VRRigManager.Instance?.Recenter());
    }

    private void CreateJournalBar()
    {
        _journalBar = VRUIKit.NewCanvas(transform, "HTFVR_JournalBar", new Vector2(1140f, 96f), 85, _uiEventCamera, clickable: true);
        Transform root = _journalBar.transform;
        VRUIKit.Button(root, "Prev", new Vector2(-375f, 0f), new Vector2(280f, 84f), "Previous", 30f, () => PlayerUI.ScrollThinkingPage(-1));
        VRUIKit.Button(root, "Close", Vector2.zero, new Vector2(410f, 84f), $"Close  {VRControllerIcons.Tag("vr_b")}", 30f, VRInputManager.TriggerJournalToggle);
        VRUIKit.Button(root, "Next", new Vector2(375f, 0f), new Vector2(280f, 84f), "Next", 30f, () => PlayerUI.ScrollThinkingPage(1));
    }

    private void CreateFetchButton()
    {
        _fetchCanvas = VRUIKit.NewCanvas(transform, "HTFVR_FetchMenu", new Vector2(460f, 90f), 999, _uiEventCamera, clickable: true);
        _fetchGroup = _fetchCanvas.GetComponent<CanvasGroup>();
        _fetchButton = VRUIKit.Button(_fetchCanvas.transform, "Fetch", Vector2.zero, new Vector2(460f, 84f), "", 30f, FetchMenu);
    }

    private static string Value(string v) => $"<color={VRUIKit.AccentHex}>{v}</color>";
    private static string OnOff(bool on) => Value(on ? "ON" : "OFF");

    // -------------------------------------------------------------------------
    // Setting buttons
    // -------------------------------------------------------------------------
    private static void Toggle(BepInEx.Configuration.ConfigEntry<bool> entry) => entry.Value = !entry.Value;

    private static void ToggleReloadMode()
    {
        Toggle(VRConfig.AutoReloadWeapons);
        VRControllerIcons.RefreshAllPromptUIs();
    }

    private static void ToggleTurning() =>
        VRConfig.TurnMode.Value = VRConfig.TurnMode.Value == VRTurnMode.Snap ? VRTurnMode.Smooth : VRTurnMode.Snap;

    private void ToggleMainHand()
    {
        VRConfig.DominantHand.Value = VRConfig.DominantHand.Value == VRDominantHand.Right ? VRDominantHand.Left : VRDominantHand.Right;
        VRManualReload.Stop();
        VRControllerIcons.RefreshAllPromptUIs();
    }

    private static void ToggleSeated()
    {
        Toggle(VRConfig.SeatedMode);
        VRRigManager.Instance?.Recenter();
    }

    private void RefreshSettingTexts()
    {
        foreach (var (button, text) in _settings) button.Text = text();
    }

    // -------------------------------------------------------------------------
    // Per frame
    // -------------------------------------------------------------------------
    private void UpdatePanels(VRRigManager vr, bool advanceTimers)
    {
        UpdateTitle(vr);
        UpdateSettingsPanel(vr);
        UpdateJournalBar();
        UpdateFetchButton(vr, advanceTimers);
        UpdateWristHud(vr, advanceTimers);
        _keyboard.Tick(_menuEyePos, _menuAnchorRot, SizeFactor);
    }

    private void HideAllPanels()
    {
        foreach (Canvas c in new[] { _titleCanvas, _settingsCanvas, _wristCanvas, _listPad, _journalBar, _fetchCanvas, _wristHudCanvas })
        {
            SetWidgetActiveSafe(c != null ? c.gameObject : null, false);
        }
        _keyboard?.Close(submit: false);
        CloseWristMenu();
    }

    private void UpdateSettingsPanel(VRRigManager vr)
    {
        bool show = _mainListVisible || _pauseListVisible;
        bool appeared = show && !_settingsCanvas.gameObject.activeSelf;
        SetWidgetActiveSafe(_settingsCanvas.gameObject, show);
        if (!show) return;
        if (appeared) RefreshSettingTexts();

        var group = _settingsCanvas.GetComponent<CanvasGroup>();
        var rt = (RectTransform)_settingsCanvas.transform;
        if (_mainMenuOnWrist)
        {
            float px = WristListPixel * _wristPop;
            float side = IsLeftMenuWrist ? 1f : -1f;
            rt.SetPositionAndRotation(_wristMenuPos + _wristMenuRot * new Vector3(side * 440f * px, 0f, 0f), _wristMenuRot);
            rt.localScale = Vector3.one * px;
            group.alpha = WristMenuAlpha;
            group.blocksRaycasts = WristMenuAlpha > 0.22f;
            return;
        }

        // To the right of the menu, turned towards the player.
        float pixel = MenuPixel * SizeFactor;
        float x = 445f * pixel;
        Vector3 pos = _menuAnchorPos + _menuAnchorRot * new Vector3(x, -30f * pixel, -x * 0.25f);
        Quaternion rot = Quaternion.LookRotation(Vector3.ProjectOnPlane(pos - _menuEyePos, Vector3.up), Vector3.up);
        rt.SetPositionAndRotation(pos, rot);
        rt.localScale = Vector3.one * (pixel * 0.92f);
        group.alpha = 1f;
        group.blocksRaycasts = true;
    }

    private void UpdateJournalBar()
    {
        bool show = PlayerThinking.IsThinking && !MainMenuManager.IsInMenu && !PauseManager.IsPaused;
        SetWidgetActiveSafe(_journalBar.gameObject, show);
        if (!show) return;
        float px = JournalPixel * SizeFactor;
        _journalBar.transform.SetPositionAndRotation(
            _menuAnchorPos + _menuAnchorRot * new Vector3(0f, -600f * px, -0.02f), _menuAnchorRot);
        _journalBar.transform.localScale = Vector3.one * px;
    }

    // -------------------------------------------------------------------------
    // Main menu
    // -------------------------------------------------------------------------
    /// <summary>The game keeps its main menu in the bottom left corner of the screen. In a headset that is your knee.</summary>
    private void ArrangeMainMenu(Transform canvas)
    {
        Transform list = canvas.Find("MainMenuButtons (To toggle)");
        if (list == null) return;
        // Same for the pages behind it: they hug the left edge.
        Shift(canvas.Find("HostGameButtons (To toggle)"), 460f);
        Shift(canvas.Find("JoinGameButtons (To toggle)"), 460f);
        Transform credits = canvas.Find("Credits (To toggle)");
        Shift(credits, 460f);
        if (credits != null) Shift(credits.Find("BackButton"), -760f);
        Centre(list.Find("MainMenuLayout"), new Vector2(0f, 15f), null);
        Centre(list.Find("LowerLayout"), new Vector2(0f, -285f), null);
        var relay = list.Find("RelayStatsText");
        Centre(relay, new Vector2(0f, -345f), new Vector2(900f, 36f));
        var relayText = relay != null ? relay.GetComponent<TMP_Text>() : null;
        if (relayText != null) relayText.alignment = TextAlignmentOptions.Center;
    }

    private void Shift(Transform element, float x)
    {
        if (!(element is RectTransform rt)) return;
        _mainMenuMoves.Add(new RectOverride(rt));
        rt.anchoredPosition += new Vector2(x, 0f);
    }

    /// <summary>Shown under the title instead, where it can be read.</summary>
    private void HideCornerVersion(Transform canvas)
    {
        if (!(canvas.Find("VersionHolder") is RectTransform rt)) return;
        _mainMenuMoves.Add(new RectOverride(rt));
        rt.localScale = Vector3.zero;
    }

    private void Centre(Transform element, Vector2 pos, Vector2? size)
    {
        if (!(element is RectTransform rt)) return;
        _mainMenuMoves.Add(new RectOverride(rt));
        VRUIKit.Place(rt, pos, size ?? rt.sizeDelta);
    }

    private void UpdateTitle(VRRigManager vr)
    {
        SyncGameTitle();
        SetWidgetActiveSafe(_titleCanvas.gameObject, _mainListVisible);
        if (!_mainListVisible) return;

        float bob = Mathf.Sin(Time.unscaledTime * 1.35f) * 0.025f;
        float height = _mainMenuOnWrist ? 0.85f : 1.16f;
        Vector3 pos = _menuEyePos + _menuAnchorRot * new Vector3(0f, height + bob, 3.05f);
        _titleCanvas.transform.SetPositionAndRotation(pos, Quaternion.LookRotation(pos - _menuEyePos, Vector3.up));
        _titleCanvas.transform.localScale = Vector3.one * 0.00130f;

        var frame = vr.CurrentFrame;
        string hint;
        if (!frame.handLeft.IsActive && !frame.handRight.IsActive)
            hint = $"Press a button on your {Value("controllers")} to wake them up";
        else if (_mainMenuOnWrist && WristMenuAlpha < 0.45f)
            hint = $"Turn your {Value(IsLeftMenuWrist ? "left wrist" : "right wrist")} towards you for the menu";
        else
            hint = $"Point at a button and pull the {Value("trigger")}";
        if (_titleHint.text != hint) _titleHint.text = hint;
    }

    /// <summary>Copies the game's own title onto the floating panel, and hides the original that sits inside the menu.</summary>
    private void SyncGameTitle()
    {
        var cm = CanvasInstanceField?.GetValue(null) as CanvasManager;
        if (cm == null) return;

        if (_gameTitle == null)
        {
            _gameTitle = HowToFishTitleField?.GetValue(cm) as GameObject;
            if (_gameTitle == null) return;
            _gameTitleScale = _gameTitle.transform.localScale;
        }

        if (_titleClone == null && _inMainMenu)
        {
            CloneGameTitle();
        }

        _gameTitle.transform.localScale = Vector3.zero;
        _gameTitleHidden = true;
    }

    private void CloneGameTitle()
    {
        var source = (RectTransform)_gameTitle.transform;
        source.localScale = _gameTitleScale;
        Bounds bounds = RectTransformUtility.CalculateRelativeRectTransformBounds(source);
        if (bounds.size.x < 20f || bounds.size.y < 10f) return;

        _titleClone = Instantiate(_gameTitle, _titleHolder, false);
        _titleClone.name = "GameTitle";
        _titleClone.SetActive(true);
        float fit = Mathf.Min(1f, 1450f / bounds.size.x);
        _titleClone.transform.localScale = _gameTitleScale * fit;
        var rt = (RectTransform)_titleClone.transform;
        rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
        rt.pivot = source.pivot;
        rt.sizeDelta = source.rect.size;
        rt.anchoredPosition = -(Vector2)bounds.center * fit;
        foreach (Graphic g in _titleClone.GetComponentsInChildren<Graphic>(true)) g.raycastTarget = false;
        PrepareForVR(_titleClone.transform);
        _titleFallback.gameObject.SetActive(false);
    }

    private void RestorePanelsTakenFromGame()
    {
        if (_gameTitleHidden && _gameTitle != null) _gameTitle.transform.localScale = _gameTitleScale;
        _gameTitleHidden = false;
        foreach (RectOverride move in _mainMenuMoves) move.Restore();
        _mainMenuMoves.Clear();
        ReturnWristHudItems();
    }

    // -------------------------------------------------------------------------
    // Wrist menu
    // -------------------------------------------------------------------------
    private void CloseWristMenu()
    {
        _wristMenuOpen = false;
        _wristGlanceTime = 0f;
        _wristPoseValid = false;
        WristMenuAlpha = 0f;
    }

    private static bool WristMenuAllowedInGame()
    {
        Player lp = Player.LocalPlayer;
        return lp != null && !MainMenuManager.IsInMenu && !PauseManager.IsPaused && !PlayerThinking.IsThinking &&
               !NpcUI.NPCDialougeOpen && !ChatManager.IsTyping && !(lp.Dying != null && lp.Dying.IsDead);
    }

    /// <summary>The hand wearing the menu is doing something, so a glance at it is not a request for the menu.</summary>
    private static bool IsWristHandBusy(VRRigManager vr)
    {
        if (VRFishingPatches.IsCrankingReel || VRCombatAndBoatPatches.IsOffHandBusyWithCombatOrBoat) return true;
        ControllerStateData hand = vr.OffHandState;
        if (hand.trigger > 0.5f || hand.squeeze > 0.5f) return true;

        Item held = Player.LocalPlayer != null && Player.LocalPlayer.Holding != null ? Player.LocalPlayer.Holding.HeldItem : null;
        return held != null && held.Weapon != null &&
               Vector3.Distance(vr.OffHandGripWorldPos, vr.DominantGripWorldPos) < 0.28f;
    }

    private void UpdateWristMenu(VRRigManager vr, bool advanceTimers)
    {
        var frame = vr.CurrentFrame;
        IsLeftMenuWrist = vr.IsRightDominant
            ? frame.handLeft.IsActive || !frame.handRight.IsActive
            : !frame.handRight.IsActive && frame.handLeft.IsActive;

        bool inGame = !_mainMenuOnWrist && WristMenuAllowedInGame();
        if (!inGame && !_mainMenuOnWrist)
        {
            CloseWristMenu();
            SetWidgetActiveSafe(_wristCanvas.gameObject, false);
            ShowListPadInFront();
            return;
        }

        bool handActive = IsLeftMenuWrist ? frame.handLeft.IsActive : frame.handRight.IsActive;
        Vector3 wrist = IsLeftMenuWrist ? vr.LeftGripWorldPos : vr.RightGripWorldPos;
        Quaternion wristRot = IsLeftMenuWrist ? vr.LeftGripWorldRot : vr.RightGripWorldRot;
        Vector3 toHead = vr.HeadWorldPos - wrist;
        float distance = toHead.magnitude;
        toHead = distance > 0.001f ? toHead / distance : Vector3.up;

        if (advanceTimers)
        {
            bool busy = inGame && !_wristMenuOpen && IsWristHandBusy(vr);
            bool glancing = handActive && !busy && distance > 0.10f && distance < 0.95f &&
                            IsLookingAtWrist(vr, wrist, wristRot, toHead);
            _wristGlanceTime = glancing ? _wristGlanceTime + Time.unscaledDeltaTime : 0f;
            if (!glancing)
            {
                _wristMenuOpen = false;
            }
            else if (!_wristMenuOpen && _wristGlanceTime >= WristOpenDelay)
            {
                _wristMenuOpen = true;
                OpenXRBridge.TriggerHaptic(!IsLeftMenuWrist, 0.11f, 0.015f, 165f);
            }
            WristMenuAlpha = Mathf.MoveTowards(WristMenuAlpha, _wristMenuOpen ? 1f : 0f, Time.unscaledDeltaTime * 5f);
        }

        // Hovering above the wrist, facing the player.
        Vector3 pos = wrist + Vector3.up * (inGame ? 0.135f : 0.17f) + toHead * 0.045f;
        Quaternion rot = Quaternion.LookRotation(pos - vr.HeadWorldPos, Vector3.up);
        float follow = !_wristPoseValid || WristMenuAlpha <= 0.01f ? 1f
            : advanceTimers ? Mathf.Clamp01(Time.unscaledDeltaTime * 20f)
            : 0f;
        // Smooth relative to the rig: walking or riding the boat must not make it lag behind.
        Vector3 rigDelta = vr.RigWorldPos - _wristRigPos;
        _wristRigPos = vr.RigWorldPos;
        _wristMenuPos = Vector3.Lerp(_wristMenuPos + rigDelta, pos, follow);
        _wristMenuRot = Quaternion.Slerp(_wristMenuRot, rot, follow);
        _wristPoseValid = true;
        _wristPop = Mathf.Lerp(0.86f, 1f, Mathf.SmoothStep(0f, 1f, WristMenuAlpha));

        bool visible = WristMenuAlpha > 0.01f;
        ShowOnWrist(_listPad, visible && _mainMenuOnWrist, new Vector3(0f, 0f, 0.004f), WristListPixel, ListPadY);
        ShowOnWrist(_wristCanvas, visible && inGame, Vector3.zero, WristMenuPixel, 0f);
        if (_mainMenuOnWrist && CanvasInstanceField?.GetValue(null) is CanvasManager cm && MainMenuGroupField?.GetValue(cm) is CanvasGroup group)
        {
            group.blocksRaycasts = WristMenuAlpha > 0.22f;
            _mainMenuGroupTouched = group;
        }
        else if (_mainMenuGroupTouched != null)
        {
            _mainMenuGroupTouched.blocksRaycasts = true;
            _mainMenuGroupTouched = null;
        }
        if (visible && inGame && advanceTimers) RefreshWristTexts();
    }

    /// <summary>Backing for the main menu buttons. The boat behind them made the small print unreadable.</summary>
    private void ShowListPadInFront()
    {
        SetWidgetActiveSafe(_listPad.gameObject, _mainListVisible);
        if (!_mainListVisible) return;
        float px = MenuPixel * SizeFactor;
        _listPad.transform.SetPositionAndRotation(
            _menuAnchorPos + _menuAnchorRot * new Vector3(0f, ListPadY * px, 0.004f), _menuAnchorRot);
        _listPad.transform.localScale = Vector3.one * px;
        _listPad.GetComponent<CanvasGroup>().alpha = 1f;
    }

    private const float ListPadY = -65f;
    private Vector3 _wristRigPos;
    private CanvasGroup _mainMenuGroupTouched;

    private void ShowOnWrist(Canvas canvas, bool show, Vector3 offset, float pixel, float yPixels)
    {
        SetWidgetActiveSafe(canvas.gameObject, show);
        if (!show) return;
        float px = pixel * VRConfig.HudScale.Value * _wristPop;
        canvas.transform.SetPositionAndRotation(_wristMenuPos + _wristMenuRot * (offset + new Vector3(0f, yPixels * px, 0f)), _wristMenuRot);
        canvas.transform.localScale = Vector3.one * px;
        var group = canvas.GetComponent<CanvasGroup>();
        group.alpha = WristMenuAlpha;
        group.blocksRaycasts = WristMenuAlpha > 0.22f;
    }

    private bool IsLookingAtWrist(VRRigManager vr, Vector3 wrist, Quaternion wristRot, Vector3 toHead)
    {
        // Grip X is the palm's normal: either side of the wrist counts, watch side or inner side.
        float side = IsLeftMenuWrist ? 1f : -1f;
        float inner = Vector3.Dot(wristRot * new Vector3(0.88f * side, -0.47f, 0f).normalized, toHead);
        float outer = Vector3.Dot(wristRot * new Vector3(-0.90f * side, 0.25f, -0.35f).normalized, toHead);

        // Once open it takes a clear look away to close it, so reading the far corners does not.
        Vector3 target = _wristMenuOpen ? _wristMenuPos : wrist + Vector3.up * 0.07f;
        float gaze = Vector3.Dot(vr.HeadWorldRot * Vector3.forward, (target - vr.HeadWorldPos).normalized);
        return _wristMenuOpen
            ? (inner > 0.18f || outer > 0.32f) && gaze > 0.62f
            : (inner > 0.44f || outer > 0.58f) && gaze > 0.80f;
    }

    private void RefreshWristTexts()
    {
        Player lp = Player.LocalPlayer;
        Item held = lp != null && lp.Holding != null ? lp.Holding.HeldItem : null;
        string status = "Empty hands";
        if (Boat.IsDrivingLocally)
        {
            status = "Driving";
        }
        else if (held != null)
        {
            status = ItemName(held);
            if (held.Weapon != null && !(held.Weapon is Bow) && held.Weapon.Attachments != null)
            {
                string step = VRManualReload.NextStep(held.Weapon);
                int ammo = held.Weapon.Ammo;
                status += step != null ? $"  \u2022  <color=#FFD15C>{step}</color>"
                    : ammo <= 0 ? "  \u2022  <color=#FF9E4A>Empty</color>"
                    : $"  \u2022  <color=#7CFF9B>{ammo} / {held.Weapon.Attachments.AmmoPerMag}</color>";
            }
        }
        if (_wristStatus.text != status) _wristStatus.text = status;

        _wristReload.Text = "Reloading: " + (VRConfig.AutoReloadWeapons.Value ? Value("AUTOMATIC") : Value("MANUAL"));
        _wristDrop.Text = Boat.IsDrivingLocally ? "Leave the helm" : held != null ? "Drop item" : "<color=#7E97AD>Drop item</color>";
        SetWidgetActiveSafe(_wristChat.gameObject, Server.Instance);
    }

    private static string ItemName(Item item) => (item.name ?? "").Replace("(Clone)", "").Trim();

    // -------------------------------------------------------------------------
    // Wrist HUD (option)
    // -------------------------------------------------------------------------
    private void UpdateWristHud(VRRigManager vr, bool advanceTimers)
    {
        bool wanted = VRConfig.WristHud.Value && Player.LocalPlayer != null && !MainMenuManager.IsInMenu;
        if (wanted && _wristHudItems.Count == 0) TakeHudItemsToWrist();
        else if (!wanted && _wristHudItems.Count > 0) ReturnWristHudItems();

        if (!wanted || _wristHudItems.Count == 0)
        {
            _wristHudAlpha = 0f;
            SetWidgetActiveSafe(_wristHudCanvas.gameObject, false);
            return;
        }

        Vector3 hand = vr.OffHandGripWorldPos;
        Vector3 toHand = hand + Vector3.up * 0.08f - vr.HeadWorldPos;
        if (advanceTimers)
        {
            float angle = Vector3.Angle(vr.HeadWorldRot * Vector3.forward, toHand);
            bool look = vr.OffHandState.IsActive && toHand.magnitude < 1.05f && angle < (_wristHudAlpha > 0f ? 36f : 28f) &&
                        !(VRCombatAndBoatPatches.IsOffHandBusyWithCombatOrBoat || VRFishingPatches.IsCrankingReel);
            _wristHudAlpha = Mathf.MoveTowards(_wristHudAlpha, look ? 1f : 0f, Time.unscaledDeltaTime * 5f);
        }

        float alpha = _wristHudAlpha * (1f - WristMenuAlpha) * (_hudGroup != null ? _hudGroup.alpha : 1f);
        SetWidgetActiveSafe(_wristHudCanvas.gameObject, alpha > 0.01f);
        _wristHudCanvas.GetComponent<CanvasGroup>().alpha = alpha;
        Vector3 pos = hand + Vector3.up * 0.10f - toHand.normalized * 0.03f;
        _wristHudCanvas.transform.SetPositionAndRotation(pos, Quaternion.LookRotation(pos - vr.HeadWorldPos, Vector3.up));
        _wristHudCanvas.transform.localScale = Vector3.one * (WristHudPixel * VRConfig.HudScale.Value);
    }

    private void TakeHudItemsToWrist()
    {
        TrackedCanvas main = _trackedCanvases.Find(t => t.Canvas != null && t.Canvas.name == "MainCanvas");
        if (main == null) return;
        _hudGroup = main.Canvas.GetComponent<CanvasGroup>();
        void Take(string name, Vector2 corner, Vector2 pos)
        {
            if (!(main.Canvas.transform.Find(name) is RectTransform rt)) return;
            _wristHudItems.Add(new RectOverride(rt));
            rt.SetParent(_wristHudCanvas.transform, false);
            rt.anchorMin = rt.anchorMax = rt.pivot = corner;
            rt.anchoredPosition = pos;
        }
        Take("Vitals", new Vector2(0f, 1f), new Vector2(20f, -8f));
        Take("EuroHolder", new Vector2(0f, 1f), new Vector2(560f, -22f));
        Take("DollarHolder", new Vector2(0f, 1f), new Vector2(780f, -22f));
        Take("InventoryHolder", new Vector2(0.5f, 0f), new Vector2(0f, 14f));
    }

    private void ReturnWristHudItems()
    {
        // Back to front, so everyone gets their old place in the list again.
        for (int i = _wristHudItems.Count - 1; i >= 0; i--) _wristHudItems[i].Restore();
        _wristHudItems.Clear();
    }

    // -------------------------------------------------------------------------
    // Bringing a lost menu back
    // -------------------------------------------------------------------------
    private void FetchMenu()
    {
        if (_inMainMenu) VRRigManager.Instance?.Recenter();
        else RequestMenuRecenter();
        _fetchShown = false;
    }

    private void UpdateFetchButton(VRRigManager vr, bool advanceTimers)
    {
        Vector3 toMenu = _menuAnchorPos - vr.HeadWorldPos;
        Vector3 forward = vr.HeadWorldRot * Vector3.forward;
        float angle = Vector3.Angle(forward, toMenu);
        bool possible = _menuOpen && !_customizing && !_mainMenuOnWrist;
        _fetchShown = possible && angle > (_fetchShown ? 38f : 60f);

        if (advanceTimers) _fetchGroup.alpha = Mathf.MoveTowards(_fetchGroup.alpha, _fetchShown ? 1f : 0f, Time.unscaledDeltaTime * 6f);
        bool visible = _fetchShown || (possible && _fetchGroup.alpha > 0.01f);
        bool appeared = visible && !_fetchCanvas.gameObject.activeSelf;
        SetWidgetActiveSafe(_fetchCanvas.gameObject, visible);
        if (!visible) return;

        Vector3 dir = new Vector3(forward.x, Mathf.Clamp(forward.y, -0.35f, 0.30f), forward.z).normalized;
        Vector3 offset = dir * 1.05f + Vector3.down * 0.14f;
        _fetchOffset = appeared ? offset : advanceTimers ? Vector3.Slerp(_fetchOffset, offset, Mathf.Clamp01(Time.unscaledDeltaTime * 6f)) : _fetchOffset;
        Vector3 pos = vr.HeadWorldPos + _fetchOffset;
        _fetchCanvas.transform.SetPositionAndRotation(pos, Quaternion.LookRotation(pos - vr.HeadWorldPos, Vector3.up));
        _fetchCanvas.transform.localScale = Vector3.one * 0.0009f;
        _fetchButton.Text = "Bring the menu here";
    }
}
