using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Rendering;
using UnityEngine.UI;

namespace HowToFishVR;

/// <summary>Pointing at UI with a controller. Does the job of the mouse: hover, click, drag, scroll and focus.</summary>
public partial class VRUIManager
{
    /// <summary>The triggers belong to the UI right now, so they must not fire a gun.</summary>
    public bool IsLaserActiveOnUI { get; private set; }
    public bool IsConsumingRightStick { get; private set; }

    /// <summary>How far the hand has to swing before a press turns into a drag, in degrees.</summary>
    private const float DragStartAngle = 1.5f;
    private const float ScrollNotchesPerSecond = 12f;

    private static readonly Vector3 ParkedCamera = new Vector3(0f, -5000f, 0f);

    private Camera _uiEventCamera;
    private LineRenderer _laserLine;
    private GameObject _laserDot;
    private bool? _laserRight;

    private PointerEventData _pointer;
    private EventSystem _pointerOwner;
    private readonly List<RaycastResult> _raycastResults = new List<RaycastResult>();
    private GameObject _hoverObj;
    private GameObject _pressObj;
    private GameObject _dragObj;
    private bool _pressed;
    private Vector3 _pressDir;
    private bool _holdUntilRelease;

    private void CreateLaser()
    {
        // Only ever used to aim raycasts, it never draws.
        GameObject camGo = new GameObject("HTFVR_UIEventCamera");
        camGo.transform.SetParent(transform, false);
        _uiEventCamera = camGo.AddComponent<Camera>();
        _uiEventCamera.enabled = false;
        _uiEventCamera.clearFlags = CameraClearFlags.Nothing;
        _uiEventCamera.nearClipPlane = 0.005f;
        _uiEventCamera.farClipPlane = 20f;
        _uiEventCamera.fieldOfView = 60f;
        ParkEventCamera();

        GameObject lineGo = new GameObject("HTFVR_LaserLine");
        lineGo.transform.SetParent(transform, false);
        _laserLine = lineGo.AddComponent<LineRenderer>();
        _laserLine.positionCount = 2;
        _laserLine.startWidth = 0.0040f;
        _laserLine.endWidth = 0.0018f;
        _laserLine.useWorldSpace = true;
        _laserLine.shadowCastingMode = ShadowCastingMode.Off;
        _laserLine.receiveShadows = false;
        _laserLine.sharedMaterial = LaserMaterial(new Color(0.35f, 0.88f, 1.0f, 0.88f));
        // Above every panel, whatever its order.
        _laserLine.sortingOrder = 2000;
        _laserLine.enabled = false;

        _laserDot = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        _laserDot.name = "HTFVR_LaserDot";
        _laserDot.transform.SetParent(transform, false);
        _laserDot.transform.localScale = Vector3.one * 0.011f;
        Destroy(_laserDot.GetComponent<Collider>());
        var dot = _laserDot.GetComponent<MeshRenderer>();
        dot.sharedMaterial = LaserMaterial(new Color(1f, 0.95f, 0.4f, 0.98f));
        dot.sortingOrder = 2001;
        dot.shadowCastingMode = ShadowCastingMode.Off;
        dot.receiveShadows = false;
        _laserDot.SetActive(false);
    }

    private static Material LaserMaterial(Color color)
    {
        var mat = new Material(Canvas.GetDefaultCanvasMaterial()) { name = "HTFVR_Laser", color = color };
        VRUIKit.DrawOnTop(mat);
        return mat;
    }

    /// <summary>
    /// The desktop mouse is still connected and raycasts through the same camera. Between our own raycasts the camera
    /// looks at nothing, so a mouse lying somewhere on the desk can't hover or click things.
    /// </summary>
    private void ParkEventCamera() =>
        _uiEventCamera.transform.SetPositionAndRotation(ParkedCamera, Quaternion.LookRotation(Vector3.down));

    private void UpdateLaserPointerAndEvents()
    {
        var vr = VRRigManager.Instance;
        var frame = vr.CurrentFrame;
        EventSystem es = EventSystem.current;
        bool wristOpen = WristMenuAlpha > 0.15f;
        bool uiHasControl = _menuOpen || _typingChat || _keyboard.IsOpen;
        bool mightHit = wristOpen || Player.LocalPlayer == null || Cursor.visible;

        PickLaserHand(vr, frame, wristOpen);
        bool right = _laserRight == true;
        ControllerStateData hand = right ? frame.handRight : frame.handLeft;
        bool press = hand.IsActive && (hand.TriggerClick || hand.PrimaryButton);
        if (!press) _holdUntilRelease = false;

        if (es == null || !hand.IsActive || !(uiHasControl || mightHit))
        {
            ReleasePointer();
            HideLaser();
            IsLaserActiveOnUI = _holdUntilRelease || uiHasControl;
            IsConsumingRightStick = uiHasControl;
            return;
        }

        Vector3 origin = right ? vr.RightAimWorldPos : vr.LeftAimWorldPos;
        Quaternion rot = right ? vr.RightAimWorldRot : vr.LeftAimWorldRot;
        Vector3 dir = rot * Vector3.forward;
        _uiEventCamera.transform.SetPositionAndRotation(origin, rot);

        if (_pointer == null || _pointerOwner != es)
        {
            _pointer = new PointerEventData(es);
            _pointerOwner = es;
        }
        _pointer.Reset();
        _pointer.button = PointerEventData.InputButton.Left;
        // The camera turns with the hand, so the pointer itself never leaves the middle of its view.
        _pointer.position = _uiEventCamera.ViewportToScreenPoint(new Vector3(0.5f, 0.5f, 0f));

        RaycastResult hit = Raycast(es);
        GameObject target = hit.gameObject;
        bool onUi = target != null;
        _pointer.pointerCurrentRaycast = hit;
        if (!_pressed) _pointer.pointerPressRaycast = hit;

        UpdateHover(target, right);
        Scroll(frame.handRight);
        if (press && !_pressed && (onUi || uiHasControl) && !_holdUntilRelease) PointerDown(es, target, hit, dir, right);
        else if (press && _pressed) PointerDrag(dir);
        else if (!press && _pressed) PointerUp(target);

        bool visible = uiHasControl || wristOpen || onUi;
        Vector3 end = onUi && hit.distance > 0f ? origin + dir * hit.distance : origin + dir * (wristOpen ? 0.65f : 2.2f);
        ShowLaser(visible, origin, end);
        ParkEventCamera();

        IsLaserActiveOnUI = uiHasControl || onUi || _pressed || _holdUntilRelease;
        IsConsumingRightStick = uiHasControl || onUi;
    }

    /// <summary>Whichever hand pulled its trigger last. Except on the wrist menu, which is worked with the other hand.</summary>
    private void PickLaserHand(VRRigManager vr, in VrFrameData frame, bool wristOpen)
    {
        _laserRight ??= vr.IsRightDominant;
        if (_pressed) return;
        if (wristOpen) _laserRight = IsLeftMenuWrist;
        else if (frame.handRight.trigger > 0.35f && !(frame.handLeft.trigger > 0.35f)) _laserRight = true;
        else if (frame.handLeft.trigger > 0.35f && !(frame.handRight.trigger > 0.35f)) _laserRight = false;

        if (_laserRight == true && !frame.handRight.IsActive && frame.handLeft.IsActive) _laserRight = false;
        else if (_laserRight == false && !frame.handLeft.IsActive && frame.handRight.IsActive) _laserRight = true;
    }

    private RaycastResult Raycast(EventSystem es)
    {
        _raycastResults.Clear();
        es.RaycastAll(_pointer, _raycastResults);
        foreach (RaycastResult r in _raycastResults)
        {
            if (r.gameObject != null && r.distance < 8f && r.module != null && r.module.eventCamera == _uiEventCamera) return r;
        }
        return default;
    }

    private void UpdateHover(GameObject target, bool right)
    {
        if (target != _hoverObj)
        {
            GameObject from = _hoverObj != null ? ExecuteEvents.GetEventHandler<IPointerEnterHandler>(_hoverObj) : null;
            GameObject to = target != null ? ExecuteEvents.GetEventHandler<IPointerEnterHandler>(target) : null;
            _hoverObj = target;
            // Sliding from a button's text onto its edge is still the same button.
            if (from != to)
            {
                if (from != null) ExecuteEvents.Execute(from, _pointer, ExecuteEvents.pointerExitHandler);
                if (to != null)
                {
                    ExecuteEvents.Execute(to, _pointer, ExecuteEvents.pointerEnterHandler);
                    OpenXRBridge.TriggerHaptic(right, 0.08f, 0.01f, 180f);
                }
            }
        }
        if (_hoverObj != null) ExecuteEvents.ExecuteHierarchy(_hoverObj, _pointer, ExecuteEvents.pointerMoveHandler);
    }

    private void Scroll(in ControllerStateData hand)
    {
        if (_hoverObj == null || !hand.IsActive || Mathf.Abs(hand.stickY) < 0.2f) return;
        _pointer.scrollDelta = new Vector2(0f, hand.stickY * ScrollNotchesPerSecond * Time.unscaledDeltaTime);
        ExecuteEvents.ExecuteHierarchy(_hoverObj, _pointer, ExecuteEvents.scrollHandler);
    }

    private void PointerDown(EventSystem es, GameObject target, RaycastResult hit, Vector3 dir, bool right)
    {
        _pressed = true;
        // Whatever this click does, the same pull must not also shoot once the menu is gone.
        _holdUntilRelease = true;
        _pressDir = dir;
        _pointer.eligibleForClick = true;
        _pointer.delta = Vector2.zero;
        _pointer.dragging = false;
        _pointer.useDragThreshold = true;
        _pointer.pressPosition = _pointer.position;
        _pointer.pointerPressRaycast = hit;
        _pointer.clickCount = 1;
        _pointer.clickTime = Time.unscaledTime;

        bool onKeyboard = target != null && _keyboard.Owns(target.transform);
        if (!onKeyboard)
        {
            // Like a mouse: clicking away from a text field leaves it.
            if (!_typingChat && es.currentSelectedGameObject != null &&
                (target == null || ExecuteEvents.GetEventHandler<ISelectHandler>(target) != es.currentSelectedGameObject))
            {
                es.SetSelectedGameObject(null, _pointer);
            }
            _keyboard.CloseUnlessChat();
        }
        if (target == null) return;

        _pressObj = ExecuteEvents.ExecuteHierarchy(target, _pointer, ExecuteEvents.pointerDownHandler);
        if (_pressObj == null) _pressObj = ExecuteEvents.GetEventHandler<IPointerClickHandler>(target);
        _pointer.pointerPress = _pressObj;
        _pointer.rawPointerPress = target;

        _dragObj = ExecuteEvents.GetEventHandler<IDragHandler>(target);
        _pointer.pointerDrag = _dragObj;
        if (_dragObj != null) ExecuteEvents.Execute(_dragObj, _pointer, ExecuteEvents.initializePotentialDrag);

        var field = target.GetComponentInParent<TMP_InputField>();
        if (field != null && field.IsInteractable() && !field.readOnly)
        {
            // Dragging inside a text field would only fight with the keyboard.
            _dragObj = null;
            field.ActivateInputField();
            _keyboard.Open(field);
        }

        OpenXRBridge.TriggerHaptic(right, 0.22f, 0.02f, 175f);
    }

    private void PointerDrag(Vector3 dir)
    {
        if (_dragObj == null) return;
        if (!_pointer.dragging)
        {
            if (_pointer.useDragThreshold && Vector3.Angle(dir, _pressDir) < DragStartAngle) return;
            _pointer.dragging = true;
            ExecuteEvents.Execute(_dragObj, _pointer, ExecuteEvents.beginDragHandler);
            if (_pressObj != null && _pressObj != _dragObj)
            {
                // It turned out to be a scroll, not a click.
                ExecuteEvents.Execute(_pressObj, _pointer, ExecuteEvents.pointerUpHandler);
                _pressObj = null;
                _pointer.eligibleForClick = false;
            }
        }
        ExecuteEvents.Execute(_dragObj, _pointer, ExecuteEvents.dragHandler);
    }

    private void PointerUp(GameObject target)
    {
        GameObject pressed = _pressObj, dragged = _dragObj;
        bool wasDragging = _pointer.dragging;
        _pressed = false;
        _pressObj = _dragObj = null;

        if (pressed != null)
        {
            ExecuteEvents.Execute(pressed, _pointer, ExecuteEvents.pointerUpHandler);
            if (target != null && pressed == ExecuteEvents.GetEventHandler<IPointerClickHandler>(target))
            {
                ExecuteEvents.Execute(pressed, _pointer, ExecuteEvents.pointerClickHandler);
            }
        }
        if (dragged != null && wasDragging) ExecuteEvents.Execute(dragged, _pointer, ExecuteEvents.endDragHandler);

        _pointer.dragging = false;
        _pointer.pointerDrag = null;
        _pointer.pointerPress = null;
        _pointer.rawPointerPress = null;
    }

    private void ReleasePointer()
    {
        if (_pointer == null) return;
        if (_pressed) PointerUp(null);
        if (_hoverObj != null)
        {
            GameObject from = ExecuteEvents.GetEventHandler<IPointerEnterHandler>(_hoverObj);
            if (from != null) ExecuteEvents.Execute(from, _pointer, ExecuteEvents.pointerExitHandler);
            _hoverObj = null;
        }
    }

    private void HideLaser() => ShowLaser(false, Vector3.zero, Vector3.zero);

    private void ShowLaser(bool visible, Vector3 start, Vector3 end)
    {
        _laserLine.enabled = visible;
        SetWidgetActiveSafe(_laserDot, visible);
        if (!visible) return;
        _laserLine.SetPosition(0, start);
        _laserLine.SetPosition(1, end);
        _laserDot.transform.position = end;
    }
}
