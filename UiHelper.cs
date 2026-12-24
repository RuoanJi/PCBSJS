using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace PCBSJS;

public static class UiHelper
{
    private static readonly List<GameObject> TrackedObjects = new();
    private static Font _cachedFont;

    public static Font GetFont(Transform context = null)
    {
        if (context != null)
        {
            Text sample = context.GetComponentInChildren<Text>(true);
            if (sample != null && sample.font != null)
            {
                _cachedFont = sample.font;
                return _cachedFont;
            }
        }

        if (_cachedFont == null)
        {
            Text anyText = Object.FindObjectOfType<Text>();
            if (anyText != null && anyText.font != null)
            {
                _cachedFont = anyText.font;
            }
            else
            {
                _cachedFont = Resources.GetBuiltinResource<Font>("Arial.ttf");
            }
        }

        return _cachedFont;
    }

    public static GameObject CreateUIObject(string name, Transform parent, bool trackForCleanup = true)
    {
        GameObject go = new GameObject(name, typeof(RectTransform));
        go.transform.SetParent(parent, false);
        if (trackForCleanup)
        {
            TrackedObjects.Add(go);
        }
        return go;
    }

    public static Image AddImage(GameObject go, Color color)
    {
        Image img = go.AddComponent<Image>();
        img.color = color;
        return img;
    }

    public static Text CreateText(string name, Transform parent, string text, int fontSize, Color color,
        TextAnchor alignment = TextAnchor.MiddleLeft, FontStyle style = FontStyle.Normal, Font font = null, bool track = true)
    {
        GameObject go = CreateUIObject(name, parent, track);
        Text txt = go.AddComponent<Text>();
        txt.text = text;
        txt.font = font ?? GetFont(parent);
        txt.fontSize = fontSize;
        txt.color = color;
        txt.alignment = alignment;
        txt.fontStyle = style;
        txt.horizontalOverflow = HorizontalWrapMode.Wrap;
        txt.verticalOverflow = VerticalWrapMode.Overflow;
        return txt;
    }

    public static Button CreateButton(string name, Transform parent, string label, Color bgColor, Color textColor,
        int fontSize, UnityAction onClick, Font font = null, bool track = true)
    {
        GameObject go = CreateUIObject(name, parent, track);
        Image img = go.AddComponent<Image>();
        img.color = bgColor;

        Button btn = go.AddComponent<Button>();
        btn.targetGraphic = img;
        ColorBlock colors = btn.colors;
        colors.normalColor = Color.white;
        colors.highlightedColor = new Color(1.12f, 1.12f, 1.12f, 1f);
        colors.pressedColor = new Color(0.85f, 0.85f, 0.85f, 1f);
        btn.colors = colors;
        if (onClick != null)
        {
            btn.onClick.AddListener(onClick);
        }

        Text txt = CreateText("Label", go.transform, label, fontSize, textColor, TextAnchor.MiddleCenter, FontStyle.Bold, font ?? GetFont(parent), track: false);
        RectTransform rt = txt.rectTransform;
        rt.anchorMin = Vector2.zero;
        rt.anchorMax = Vector2.one;
        rt.offsetMin = new Vector2(6f, 2f);
        rt.offsetMax = new Vector2(-6f, -2f);

        return btn;
    }

    public static void DestroyAllTracked()
    {
        for (int i = TrackedObjects.Count - 1; i >= 0; i--)
        {
            if (TrackedObjects[i] != null)
            {
                Object.Destroy(TrackedObjects[i]);
            }
        }
        TrackedObjects.Clear();
    }
}
