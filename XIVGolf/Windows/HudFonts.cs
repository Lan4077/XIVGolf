using System;
using Dalamud.Interface.GameFonts;
using Dalamud.Interface.ManagedFontAtlas;

namespace XIVGolf.Windows;

/// <summary>
/// The game's own font pair, shared by every plugin window and the overlay: AXIS for body text, TrumpGothic for big
/// display numbers (as the game's HUD does). Rule: one font per line, never mixed on the same baseline.
/// Each handle may not be ready on the first frames; <see cref="IFontHandle.Push"/> then falls back to the default font.
/// The plugin's text size (Accessibility tab, 100–200%) rebuilds every handle at the scaled size.
/// </summary>
internal sealed class HudFonts : IDisposable
{
    // The fonts at 100% text size: family and size in points (as the game's GameFontFamilyAndSize names them; px = pt × 4/3).
    // AXIS 14 (18.7 px): small text reads at 18 px or more at 1080p and scale 1.0 (XAG 101's PC minimum).
    private static readonly (string Name, GameFontFamily Family, float Pt)[] Specs =
    {
        ("Caption", GameFontFamily.Axis, 14f),
        ("Body", GameFontFamily.Axis, 14f),
        ("BodyLarge", GameFontFamily.Axis, 18f),
        ("Display", GameFontFamily.TrumpGothic, 23f),
        ("DisplayLarge", GameFontFamily.TrumpGothic, 34f),
        ("DisplayHuge", GameFontFamily.TrumpGothic, 68f),
    };

    private readonly IFontHandle[] handles = new IFontHandle[Specs.Length];

    public HudFonts()
    {
        Build(1f);
    }

    /// <summary>
    /// A font was rebuilt (by Dalamud, possibly off the main thread) or the text size changed: cached text sizes are
    /// stale.
    /// </summary>
    public event Action? Changed;

    /// <summary>The text size the handles are built at (1 = 100%).</summary>
    public float Scale { get; private set; } = 1f;

    /// <summary>AXIS 14: small captions ("POWER", "PAR", units), told apart from body text by colour and caps, not size.</summary>
    public IFontHandle Caption => handles[0];

    /// <summary>AXIS 14: normal body text in HUD windows and the in-world plates.</summary>
    public IFontHandle Body => handles[1];

    /// <summary>AXIS 18: button labels and emphasised lines.</summary>
    public IFontHandle BodyLarge => handles[2];

    /// <summary>TrumpGothic 23: display numbers (hole, par, distance). Has no middle dot: don't put separators in it.</summary>
    public IFontHandle Display => handles[3];

    /// <summary>TrumpGothic 34: headline numbers and titles.</summary>
    public IFontHandle DisplayLarge => handles[4];

    /// <summary>TrumpGothic 68: the results card's big stroke count.</summary>
    public IFontHandle DisplayHuge => handles[5];

    /// <summary>
    /// Rebuilds the fonts at <paramref name="scale"/> (clamped to 1..2) when it changed. Call at the start of the
    /// frame's drawing, before any window pushes a font.
    /// </summary>
    public void SetScale(float scale)
    {
        scale = Math.Clamp(float.IsFinite(scale) ? scale : 1f, 1f, 2f);
        if (MathF.Abs(scale - Scale) < 0.01f)
            return;
        DisposeHandles();
        Build(scale);
        Changed?.Invoke();
    }

    private void Build(float scale)
    {
        Scale = scale;
        var atlas = Plugin.PluginInterface.UiBuilder.FontAtlas;
        for (var i = 0; i < Specs.Length; i++)
        {
            var h = atlas.NewGameFontHandle(new GameFontStyle(Specs[i].Family, Specs[i].Pt * 4f / 3f * scale));
            h.ImFontChanged += OnFontChanged;
            handles[i] = h;
        }
    }

    private void OnFontChanged(IFontHandle handle, ILockedImFont font) => Changed?.Invoke();

    private void DisposeHandles()
    {
        foreach (var h in handles)
        {
            if (h == null)
                continue;
            h.ImFontChanged -= OnFontChanged;
            h.Dispose();
        }
    }

    public void Dispose() => DisposeHandles();
}
