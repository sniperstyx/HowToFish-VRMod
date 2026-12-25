using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Rendering;
using UnityEngine.UI;

namespace HowToFishVR;

/// <summary>Builds the mod's own floating panels, so every one of them looks and behaves the same.</summary>
internal static class VRUIKit
{
    public const string AccentHex = "#62E3FF";
    public static readonly Color Accent = new Color(0.38f, 0.88f, 1.00f, 0.80f);
    public static readonly Color PanelColor = new Color(0.03f, 0.07f, 0.13f, 0.88f);
    public static readonly Color ButtonColor = new Color(0.07f, 0.16f, 0.26f, 0.96f);

    /// <summary>Draws on top of the world. One queue for everything: masks break if parts of a canvas use another.</summary>
    public const int RenderQueue = 4100;

    private static readonly int ZTestId = Shader.PropertyToID("unity_GUIZTestMode");

    private static Material _material;
    private static Sprite _fill;
    private static Sprite _outline;
    private static TMP_FontAsset _font;
    private static Material _fontMaterial;
    private static readonly List<TMP_Text> _labels = new List<TMP_Text>();

    public static Material Material
    {
        get
        {
            if (_material == null)
            {
                _material = new Material(Canvas.GetDefaultCanvasMaterial()) { name = "HTFVR_UI" };
                DrawOnTop(_material);
            }
            return _material;
        }
    }

    /// <summary>
    /// The UI shaders read their depth test from this value without declaring it as a property, so HasProperty says no
    /// even though setting it works.
    /// </summary>
    public static void DrawOnTop(Material mat)
    {
        mat.renderQueue = RenderQueue;
        mat.SetInt(ZTestId, (int)CompareFunction.Always);
    }

    // -------------------------------------------------------------------------
    // Building blocks
    // -------------------------------------------------------------------------
    public static Canvas NewCanvas(Transform parent, string name, Vector2 size, int order, Camera eventCamera, bool clickable)
    {
        GameObject go = new GameObject(name);
        go.transform.SetParent(parent, false);
        Canvas canvas = go.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.WorldSpace;
        canvas.worldCamera = eventCamera;
        canvas.sortingOrder = order;
        canvas.additionalShaderChannels =
            AdditionalCanvasShaderChannels.TexCoord1 | AdditionalCanvasShaderChannels.Normal | AdditionalCanvasShaderChannels.Tangent;
        if (clickable)
        {
            var raycaster = go.AddComponent<GraphicRaycaster>();
            // Working the wrist menu, the pointing hand easily ends up level with the panel or a little behind it.
            raycaster.ignoreReversedGraphics = false;
            raycaster.blockingObjects = GraphicRaycaster.BlockingObjects.None;
        }
        go.AddComponent<CanvasGroup>();
        var rt = (RectTransform)go.transform;
        rt.pivot = new Vector2(0.5f, 0.5f);
        rt.sizeDelta = size;
        go.SetActive(false);
        return canvas;
    }

    public static Image Box(Transform parent, string name, Vector2 pos, Vector2 size, Color fill, Color outline, bool blocksLaser = false)
    {
        EnsureSprites();
        Image img = NewImage(parent, name, _fill, fill);
        img.raycastTarget = blocksLaser;
        Place(img.rectTransform, pos, size);
        if (outline.a > 0f)
        {
            Image line = NewImage(img.transform, "Outline", _outline, outline);
            Stretch(line.rectTransform, 0f);
        }
        return img;
    }

    public static TextMeshProUGUI Label(
        Transform parent, string name, Vector2 pos, Vector2 size, string text, float fontSize,
        TextAlignmentOptions align = TextAlignmentOptions.Center)
    {
        GameObject go = new GameObject(name);
        go.transform.SetParent(parent, false);
        var label = go.AddComponent<TextMeshProUGUI>();
        label.text = text;
        label.fontSize = fontSize;
        label.richText = true;
        label.alignment = align;
        label.color = Color.white;
        label.raycastTarget = false;
        Place(label.rectTransform, pos, size);
        VRControllerIcons.EnsureRegisteredOnText(label);
        ApplyFont(label);
        _labels.Add(label);
        return label;
    }

    public static VRButton Button(Transform parent, string name, Vector2 pos, Vector2 size, string text, float fontSize, Action clicked)
    {
        Image fill = Box(parent, name, pos, size, ButtonColor, Accent, blocksLaser: true);
        TextMeshProUGUI label = Label(fill.transform, "Label", Vector2.zero, size, text, fontSize);
        Stretch(label.rectTransform, 10f);
        var btn = fill.gameObject.AddComponent<VRButton>();
        btn.Init(fill, fill.transform.GetChild(0).GetComponent<Image>(), label, clicked);
        return btn;
    }

    /// <summary>Called once the game's own font is known, so the mod's text matches the rest of the menus.</summary>
    public static void SetFont(TMP_FontAsset font)
    {
        if (font == null || _font == font) return;
        _font = font;
        _fontMaterial = new Material(font.material) { name = font.material.name + "_HTFVR" };
        DrawOnTop(_fontMaterial);
        foreach (TMP_Text label in _labels)
        {
            if (label != null) ApplyFont(label);
        }
    }

    public static bool HasFont => _font != null;

    private static void ApplyFont(TMP_Text label)
    {
        if (_font == null) return;
        label.font = _font;
        label.fontSharedMaterial = _fontMaterial;
        VRControllerIcons.EnsureRegisteredOnText(label);
        label.SetAllDirty();
    }

    private static Image NewImage(Transform parent, string name, Sprite sprite, Color color)
    {
        GameObject go = new GameObject(name);
        go.transform.SetParent(parent, false);
        Image img = go.AddComponent<Image>();
        img.sprite = sprite;
        img.type = Image.Type.Sliced;
        img.color = color;
        img.material = Material;
        img.raycastTarget = false;
        return img;
    }

    public static void Place(RectTransform rt, Vector2 pos, Vector2 size)
    {
        rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0.5f, 0.5f);
        rt.anchoredPosition = pos;
        rt.sizeDelta = size;
    }

    private static void Stretch(RectTransform rt, float inset)
    {
        rt.anchorMin = Vector2.zero;
        rt.anchorMax = Vector2.one;
        rt.offsetMin = new Vector2(inset, inset * 0.4f);
        rt.offsetMax = new Vector2(-inset, -inset * 0.4f);
    }

    /// <summary>Rounded corners are sliced, so they keep their shape at any size.</summary>
    private static void EnsureSprites()
    {
        if (_fill != null) return;
        const int size = 64;
        const float radius = 16f, line = 3f;
        _fill = RoundedSprite(size, radius, float.MaxValue);
        _outline = RoundedSprite(size, radius, line);
    }

    private static Sprite RoundedSprite(int size, float radius, float thickness)
    {
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, mipChain: true)
        {
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Trilinear
        };
        var pixels = new Color[size * size];
        float half = (size - 1) * 0.5f;
        float inner = half - radius - 1f;
        for (int i = 0; i < pixels.Length; i++)
        {
            Vector2 q = new Vector2(Mathf.Abs(i % size - half) - inner, Mathf.Abs(i / size - half) - inner);
            float edge = Vector2.Max(q, Vector2.zero).magnitude + Mathf.Min(Mathf.Max(q.x, q.y), 0f) - radius;
            float alpha = Mathf.Clamp01(0.5f - edge) * Mathf.Clamp01(edge + thickness + 0.5f);
            pixels[i] = new Color(1f, 1f, 1f, alpha);
        }
        tex.SetPixels(pixels);
        tex.Apply(true, true);
        float border = radius + 4f;
        return Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect,
            new Vector4(border, border, border, border));
    }
}

/// <summary>
/// A laser button for the mod's panels. Deliberately not a Unity Selectable: clicking it must not take the focus away from
/// a text field, or the on-screen keyboard could not type into one.
/// </summary>
internal sealed class VRButton : MonoBehaviour,
    IPointerEnterHandler, IPointerExitHandler, IPointerDownHandler, IPointerUpHandler, IPointerClickHandler
{
    private const float RepeatDelay = 0.45f, RepeatRate = 0.06f;

    public Action Clicked;
    public TextMeshProUGUI Label;

    /// <summary>Acts on press and keeps going while held, like a real backspace key.</summary>
    public bool Repeats;

    /// <summary>Shown as switched on.</summary>
    public bool Lit;

    private Image _fill;
    private Image _outline;
    private Color _restOutline;
    private bool _hover;
    private bool _held;
    private float _nextRepeat;

    public void Init(Image fill, Image outline, TextMeshProUGUI label, Action clicked)
    {
        _fill = fill;
        _outline = outline;
        _restOutline = outline.color;
        Label = label;
        Clicked = clicked;
    }

    public string Text
    {
        set
        {
            if (Label.text != value) Label.text = value;
        }
    }

    public void OnPointerEnter(PointerEventData e)
    {
        _hover = true;
        Sound("Hover", 1.25f);
    }

    public void OnPointerExit(PointerEventData e) => _hover = _held = false;

    public void OnPointerDown(PointerEventData e)
    {
        if (!Repeats) return;
        _held = true;
        _nextRepeat = Time.unscaledTime + RepeatDelay;
        Click();
    }

    public void OnPointerUp(PointerEventData e) => _held = false;

    public void OnPointerClick(PointerEventData e)
    {
        if (!Repeats) Click();
    }

    private void Click()
    {
        Sound("Click", 1.15f);
        Clicked?.Invoke();
    }

    private void OnDisable()
    {
        _hover = _held = false;
        transform.localScale = Vector3.one;
    }

    private void Update()
    {
        if (_held && Time.unscaledTime >= _nextRepeat)
        {
            _nextRepeat = Time.unscaledTime + RepeatRate;
            Clicked?.Invoke();
        }

        float t = Mathf.Clamp01(Time.unscaledDeltaTime * 16f);
        transform.localScale = Vector3.Lerp(transform.localScale, Vector3.one * (_hover ? 1.05f : 1f), t);
        Color fill = _hover ? new Color(0.13f, 0.30f, 0.46f, 0.98f) : Lit ? new Color(0.10f, 0.36f, 0.44f, 0.98f) : VRUIKit.ButtonColor;
        _fill.color = Color.Lerp(_fill.color, fill, t);
        _outline.color = Color.Lerp(_outline.color, _hover ? new Color(1f, 0.90f, 0.35f, 1f) : _restOutline, t);
    }

    private static void Sound(string clip, float pitch)
    {
        try { AudioManager.PlayGlobalClip(clip, variation: true, pitch, 0.05f); }
        catch { /* the audio manager only exists once the game has loaded */ }
    }
}

/// <summary>Moves one of the game's own UI elements for VR and can put it back exactly as it was.</summary>
internal sealed class RectOverride
{
    public readonly RectTransform Rect;
    private readonly Transform _parent;
    private readonly int _index;
    private readonly Vector2 _min, _max, _pivot, _pos, _size;
    private readonly Vector3 _scale;
    private readonly Quaternion _rot;

    public RectOverride(RectTransform rect)
    {
        Rect = rect;
        _parent = rect.parent;
        _index = rect.GetSiblingIndex();
        _min = rect.anchorMin;
        _max = rect.anchorMax;
        _pivot = rect.pivot;
        _pos = rect.anchoredPosition;
        _size = rect.sizeDelta;
        _scale = rect.localScale;
        _rot = rect.localRotation;
    }

    public void Restore()
    {
        if (Rect == null) return;
        if (_parent != null && Rect.parent != _parent)
        {
            Rect.SetParent(_parent, false);
            Rect.SetSiblingIndex(_index);
        }
        Rect.anchorMin = _min;
        Rect.anchorMax = _max;
        Rect.pivot = _pivot;
        Rect.anchoredPosition = _pos;
        Rect.sizeDelta = _size;
        Rect.localScale = _scale;
        Rect.localRotation = _rot;
    }
}
