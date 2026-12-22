using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.ManagedFontAtlas;
using Dalamud.Interface.Utility;

namespace XIVGolf.Windows;

/// <summary>The shot window's colours, text measuring / drawing (one font per call, sizes cached) and small helpers.</summary>
public sealed partial class ShotWindow
{
    private static readonly Vector4 Gold = Ui.Accent;
    private static readonly Vector4 White = new(0.95f, 0.95f, 0.95f, 1f);
    private static readonly Vector4 CaptionColor = Palette.Caption;
    private static readonly Vector4 WindColor = new(0.6f, 0.85f, 1f, 1f);

    /// <summary>Dark text on gold (selected buttons, the hold button in the spin step).</summary>
    private static readonly Vector4 DarkText = new(0.10f, 0.08f, 0.02f, 1f);

    /// <summary>More cached text sizes than this (distances change as you walk) and the cache starts over.</summary>
    private const int MaxCachedTextSizes = 256;

    /// <summary>Text sizes per (font, text); valid for <see cref="textSizesScale"/> and <see cref="textSizesFonts"/>.</summary>
    private readonly Dictionary<(IFontHandle Font, string Text), Vector2> textSizes = new();

    private float textSizesScale = -1f;
    private int textSizesFonts = -1;

    /// <summary>Set by <see cref="IFontHandle.ImFontChanged"/> (possibly off the main thread): a font was rebuilt.</summary>
    private volatile bool fontsRebuilt;

    private void SubscribeFontChanges() => Fonts.Changed += OnFontChanged;

    private void UnsubscribeFontChanges() => Fonts.Changed -= OnFontChanged;

    /// <summary>A font was rebuilt or the text size changed (the handles are new objects then, so old keys never match).</summary>
    private void OnFontChanged() => fontsRebuilt = true;

    /// <summary>
    /// Clears the text size cache when the UI scale, the fonts' availability (an unavailable font measures as the
    /// fallback font) or a font itself changed, or when it has grown too big. Called once per frame.
    /// </summary>
    private void ValidateTextCache()
    {
        var scale = ImGuiHelpers.GlobalScale;
        var fonts = (Fonts.Caption.Available ? 1 : 0) | (Fonts.Body.Available ? 2 : 0) |
                    (Fonts.BodyLarge.Available ? 4 : 0) | (Fonts.Display.Available ? 8 : 0);
        if (!fontsRebuilt && scale == textSizesScale && fonts == textSizesFonts && textSizes.Count <= MaxCachedTextSizes)
            return;

        fontsRebuilt = false;
        textSizes.Clear();
        textSizesScale = scale;
        textSizesFonts = fonts;
    }

    /// <summary>The size of <paramref name="text"/> in <paramref name="font"/> (pushes the font only on a cache miss).</summary>
    private Vector2 TextSize(IFontHandle font, string text)
    {
        // Checked here too (once a frame): the hole card measures through this window even while it is hidden.
        var frame = ImGui.GetFrameCount();
        if (frame != textCacheFrame)
        {
            textCacheFrame = frame;
            ValidateTextCache();
        }

        if (textSizes.TryGetValue((font, text), out var size))
            return size;

        using (font.Push())
            size = ImGui.CalcTextSize(text);
        if (font.Available) // a font still loading measures as the fallback: not worth keeping
            textSizes[(font, text)] = size;
        return size;
    }

    private int textCacheFrame = -1;

    /// <summary>Draws text in <paramref name="font"/>; the font stays pushed while the text is added (it may live on its own texture).</summary>
    private static void DrawText(ImDrawListPtr dl, IFontHandle font, Vector2 pos, uint col, string text)
    {
        using (font.Push())
            DrawTextInCurrentFont(dl, pos, col, text);
    }

    /// <summary>Draws text in the font currently pushed (to draw several texts under one push).</summary>
    private static void DrawTextInCurrentFont(ImDrawListPtr dl, Vector2 pos, uint col, string text) =>
        dl.AddText(ImGui.GetFont(), ImGui.GetFontSize(), pos, col, text);

    private static uint Col(float r, float g, float b, float a = 1f) => ImGui.ColorConvertFloat4ToU32(new Vector4(r, g, b, a));

    /// <summary>
    /// A formatted string remembered for its last key, so a value that rarely changes ("25.7 y", "PUTTER 60%")
    /// isn't formatted again every frame. Equal keys always give the same text as formatting anew.
    /// </summary>
    private sealed class TextCache<TKey>
        where TKey : IEquatable<TKey>
    {
        private readonly Func<TKey, string> format;
        private bool hasValue;
        private TKey key = default!;
        private string text = string.Empty;

        public TextCache(Func<TKey, string> format)
        {
            this.format = format;
        }

        public string Get(TKey value)
        {
            if (!hasValue || !key.Equals(value))
            {
                key = value;
                text = format(value);
                hasValue = true;
            }

            return text;
        }
    }
}
