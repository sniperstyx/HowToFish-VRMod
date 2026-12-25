using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;

namespace HowToFishVR;

/// <summary>
/// On-screen keyboard for the laser pointer. The game can only open Steam's own one, which needs Big Picture mode,
/// and its chat only opens with a real Enter key.
/// </summary>
internal sealed class VRKeyboard
{
    private const float KeyW = 84f, KeyH = 80f, Gap = 8f, Pixel = 0.00074f;

    private static readonly FieldInfo ChatInstanceField = AccessTools.Field(typeof(ChatManager), "_instance");
    private static readonly FieldInfo ChatFieldField = AccessTools.Field(typeof(ChatManager), "_chatInputField");

    private static readonly string[] Letters = { "1234567890", "qwertyuiop", "asdfghjkl'", "zxcvbnm,.?" };
    private static readonly string[] Symbols = { "1234567890", "@#$%&*-+=/", "()[]{}<>_\\", "!\":;~^|,.?" };

    private readonly Canvas _canvas;
    private readonly TextMeshProUGUI _preview;
    private readonly List<(VRButton key, int row, int col)> _keys = new List<(VRButton, int, int)>();
    private readonly VRButton _shift;
    private readonly VRButton _page;
    private readonly Event _event = new Event();

    private TMP_InputField _field;
    private bool _chat;
    private bool _upper;
    private bool _symbols;
    private bool _startOver;

    public bool IsOpen { get; private set; }

    public VRKeyboard(Transform parent, Camera eventCamera)
    {
        float width = 12.25f * (KeyW + Gap) + 40f, height = 6f * (KeyH + Gap) + 40f;
        _canvas = VRUIKit.NewCanvas(parent, "HTFVR_Keyboard", new Vector2(width, height), 500, eventCamera, clickable: true);
        Transform root = _canvas.transform;
        VRUIKit.Box(root, "Panel", Vector2.zero, new Vector2(width, height), VRUIKit.PanelColor, VRUIKit.Accent, blocksLaser: true);

        float top = height * 0.5f - 20f - KeyH * 0.5f;
        float RowY(int row) => top - row * (KeyH + Gap);
        float left = -width * 0.5f + 20f;

        VRUIKit.Box(root, "PreviewBox", new Vector2(0f, RowY(0)), new Vector2(width - 48f, KeyH - 8f), new Color(0f, 0f, 0f, 0.6f), Color.clear);
        _preview = VRUIKit.Label(root, "Preview", new Vector2(0f, RowY(0)), new Vector2(width - 90f, KeyH - 8f), "", 38f, TextAlignmentOptions.MidlineLeft);
        _preview.richText = false;
        _preview.textWrappingMode = TextWrappingModes.NoWrap;
        _preview.overflowMode = TextOverflowModes.Truncate;

        float[] indent = { 0f, 0.25f, 0.5f, 0.75f };
        for (int row = 0; row < Letters.Length; row++)
        {
            for (int col = 0; col < Letters[row].Length; col++)
            {
                int r = row, c = col;
                float x = left + (indent[row] + col) * (KeyW + Gap) + KeyW * 0.5f;
                VRButton key = VRUIKit.Button(root, "Key", new Vector2(x, RowY(row + 1)), new Vector2(KeyW, KeyH), "", 40f, () => Type(CharAt(r, c)));
                _keys.Add((key, row, col));
            }
        }

        VRButton Wide(string name, float keys, float at, int row, string text, System.Action click)
        {
            float w = keys * (KeyW + Gap) - Gap;
            return VRUIKit.Button(root, name, new Vector2(left + at * (KeyW + Gap) + w * 0.5f, RowY(row)), new Vector2(w, KeyH), text, 30f, click);
        }

        Wide("Delete", 2.25f, 10f, 1, "Delete", Backspace).Repeats = true;
        Wide("Enter", 1.75f, 10.5f, 3, "Enter", () => Close(submit: true));
        _shift = Wide("Shift", 1.75f, 0f, 5, "Shift", () => { _upper = !_upper; RefreshKeys(); });
        _page = Wide("Page", 1.75f, 1.75f, 5, "#+=", () => { _symbols = !_symbols; RefreshKeys(); });
        Wide("Space", 5.5f, 3.5f, 5, "Space", () => Type(' '));
        Wide("Done", 3.25f, 9f, 5, "Done", () => Close(submit: false));
        RefreshKeys();
    }

    public bool Owns(Transform t) => t.IsChildOf(_canvas.transform);

    public void Open(TMP_InputField field)
    {
        if (IsOpen && _field == field) return;
        if (IsOpen) Close(submit: false);
        _field = field;
        _chat = false;
        Show();
    }

    private void Show()
    {
        IsOpen = true;
        _upper = _symbols = false;
        // Like clicking a field on desktop: everything is selected, so the first key replaces it.
        _startOver = !string.IsNullOrEmpty(_field.text);
        RefreshKeys();
        _canvas.gameObject.SetActive(true);
    }

    public void CloseUnlessChat()
    {
        if (IsOpen && !_chat) Close(submit: false);
    }

    /// <summary>Enter sends or confirms. Done and B just put the keyboard away; a typed value still counts, a chat line does not.</summary>
    public void Close(bool submit)
    {
        if (!IsOpen) return;
        IsOpen = false;
        _canvas.gameObject.SetActive(false);
        TMP_InputField field = _field;
        _field = null;

        if (_chat)
        {
            var chat = ChatInstanceField?.GetValue(null) as ChatManager;
            if (chat != null && field != null)
            {
                if (submit) chat.SendTypedMessage();
                field.text = "";
            }
            if (ChatManager.IsTyping) ChatManager.ToggleChat(false);
            return;
        }

        if (field == null) return;
        if (submit) field.onSubmit.Invoke(field.text);
        if (field.isFocused) field.DeactivateInputField(true);
        else field.onEndEdit.Invoke(field.text);
        if (EventSystem.current != null && EventSystem.current.currentSelectedGameObject == field.gameObject)
        {
            EventSystem.current.SetSelectedGameObject(null);
        }
    }

    public void Tick(Vector3 eye, Quaternion facing, float size)
    {
        if (ChatManager.IsTyping && !IsOpen && !PauseManager.IsPaused)
        {
            var chat = ChatInstanceField?.GetValue(null) as ChatManager;
            _field = chat != null ? ChatFieldField?.GetValue(chat) as TMP_InputField : null;
            if (_field == null) return;
            _chat = true;
            Show();
        }
        if (!IsOpen) return;

        // The menu it belonged to went away, or a real keyboard finished the job.
        if (_field == null || !_field.isActiveAndEnabled || (_chat && !ChatManager.IsTyping))
        {
            Close(submit: false);
            return;
        }

        string text = _field.text;
        // The end is the part being typed.
        string shown = (text.Length > 44 ? text.Substring(text.Length - 44) : text) + (Time.unscaledTime % 1f < 0.5f ? "|" : "");
        if (_preview.text != shown) _preview.text = shown;
        _preview.alpha = _startOver ? 0.55f : 1f;

        // Within reach below the menu, leaning back like a music stand.
        Vector3 pos = eye + facing * new Vector3(0f, -0.46f, 0.80f);
        _canvas.transform.SetPositionAndRotation(pos, facing * Quaternion.Euler(34f, 0f, 0f));
        _canvas.transform.localScale = Vector3.one * (Pixel * Mathf.Clamp(size, 0.8f, 1.3f));
    }

    private char CharAt(int row, int col)
    {
        char c = (_symbols ? Symbols : Letters)[row][col];
        return _upper && !_symbols ? char.ToUpperInvariant(c) : c;
    }

    private void RefreshKeys()
    {
        foreach (var (key, row, col) in _keys)
        {
            char c = CharAt(row, col);
            // A lone "<" would be read as the start of a formatting tag.
            key.Text = c == '<' ? "<noparse><</noparse>" : c.ToString();
        }
        _shift.Lit = _upper;
        _page.Text = _symbols ? "abc" : "#+=";
    }

    /// <summary>Goes through the field's own key handling, so length limits and "numbers only" keep working.</summary>
    private void Send(KeyCode code, char character)
    {
        if (_field == null) return;
        if (_startOver)
        {
            _startOver = false;
            _field.text = "";
            if (code == KeyCode.Backspace) return;
        }
        // Pointing at another button takes the focus and with it the caret; typing always goes at the end.
        _field.stringPosition = _field.text.Length;
        _event.type = EventType.KeyDown;
        _event.modifiers = EventModifiers.None;
        _event.keyCode = code;
        _event.character = character;
        _field.ProcessEvent(_event);
        _field.ForceLabelUpdate();
    }

    private void Type(char c)
    {
        Send(KeyCode.None, c);
        if (_upper)
        {
            _upper = false;
            RefreshKeys();
        }
    }

    private void Backspace() => Send(KeyCode.Backspace, '\0');
}
