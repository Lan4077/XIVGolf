using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.GameFonts;
using Dalamud.Interface.ManagedFontAtlas;
using Dalamud.Interface.Utility;
using FFXIVClientStructs.FFXIV.Client.UI;

namespace XIVGolf.Feedback;

/// <summary>
/// Big on-screen announcements ("BIRDIE!", "SPLASH!") in the game's own TrumpGothic font, with a small line of
/// detail under them. They pop in, hold for a moment and fade out. Drawn by this client only.
/// </summary>
public sealed unsafe class Banners : IDisposable
{
    private sealed record Banner(string Title, string Sub, Vector3 Color, Tier Tier, double Duration, bool Warning)
    {
        /// <summary>When it appeared on screen (set when it reaches the front of the queue).</summary>
        public double Start { get; set; } = -1;
    }

    private readonly List<Banner> queue = new();
    private readonly IFontHandle subFont;
    private readonly Plugin plugin;

    public Banners(Plugin plugin)
    {
        this.plugin = plugin;
        var atlas = Plugin.PluginInterface.UiBuilder.FontAtlas;
        subFont = atlas.NewGameFontHandle(new GameFontStyle(GameFontFamilyAndSize.Jupiter23));
    }

    public void Dispose()
    {
        subFont.Dispose();
    }

    /// <summary>TrumpGothic 68, shared with the results card (read when drawing: the fonts are created after this).</summary>
    private IFontHandle TitleFont => plugin.Fonts.DisplayHuge;

    private FeedbackSettings Settings => plugin.Configuration.Feedback;

    private static double Now => Environment.TickCount64 / 1000.0;

    /// <summary>
    /// Shows a banner for its rung's time (<see cref="Reactions.Seconds"/>). Normally it replaces whatever is on screen
    /// (the latest news matters most), unless that is from a higher rung and still showing: then it waits its turn.
    /// With <paramref name="after"/> it always waits until the current one is done.
    /// </summary>
    public void Show(string title, string sub, Vector3 color, Tier tier, bool after = false, bool warning = false)
    {
        var seconds = Reactions.Seconds(tier);
        if (!Settings.ShowBanners || seconds <= 0)
            return;

        if (!after)
        {
            var front = queue.Count > 0 ? queue[0] : null;
            var frontShowing = front != null && front.Start >= 0 && Now - front.Start < front.Duration;
            if (frontShowing && front!.Tier > tier)
                queue.RemoveRange(1, queue.Count - 1); // keep the bigger news on screen, this one comes next
            else
                queue.Clear();
        }

        queue.Add(new Banner(title, sub, color, tier, seconds, warning));
    }

    /// <summary>
    /// The player's next input skips every banner (the plugin's own text only: the game's call-out text runs its
    /// course). Banners never block input.
    /// </summary>
    public void Skip() => queue.Clear();

    public void Draw()
    {
        if (queue.Count == 0)
            return;

        var b = queue[0];
        var gameText = Settings.Style == BannerStyle.GameText;
        if (b.Start < 0)
        {
            b.Start = Now;
            if (gameText)
                ShowGameText(b);
        }

        var t = Now - b.Start;
        if (t > b.Duration)
        {
            queue.RemoveAt(0);
            return;
        }

        // Only the rarest moments (eagle or better, hole in one, course complete) touch the whole screen.
        if (b.Tier == Tier.Rare)
            DrawEdgeGlow(b.Color, t);

        if (gameText)
            return; // the game draws it

        // Pop in (overshoot) during the first 0.18 s, fade out during the last 0.6 s.
        // Reduced effects: no pop or drift, only the fade in and out.
        var calm = plugin.Configuration.ReducedEffects;
        var pop = (float)Math.Clamp(t / 0.18, 0, 1);
        var scale = pop < 1f && !calm ? 1.35f - (0.35f * EaseOut(pop)) : 1f;
        var alpha = (float)Math.Clamp((b.Duration - t) / 0.6, 0, 1) * Math.Min(1f, pop * 2f);
        var rise = calm ? 0f : (float)(Math.Max(0, t - (b.Duration - 0.6)) * 30.0); // drifts up while fading

        var viewport = ImGuiHelpers.MainViewport;
        var center = new Vector2(viewport.Pos.X + (viewport.Size.X * 0.5f), viewport.Pos.Y + (viewport.Size.Y * Settings.BannerHeight) - rise);
        var dl = ImGui.GetBackgroundDrawList();
        var userScale = Math.Clamp(Settings.BannerScale, 0.4f, 2.5f);

        float titleHeight;
        using (TitleFont.Push())
        {
            var font = ImGui.GetFont();
            var size = ImGui.GetFontSize() * scale * userScale;
            var measured = ImGui.CalcTextSize(b.Title) * (size / ImGui.GetFontSize());
            var pos = center - (measured * 0.5f);
            DrawOutlined(dl, font, size, pos, b.Title, b.Color, alpha, MathF.Max(2f, size / 22f));
            titleHeight = measured.Y;
        }

        if (b.Sub.Length > 0)
        {
            using (subFont.Push())
            {
                var font = ImGui.GetFont();
                var size = ImGui.GetFontSize() * userScale;
                var measured = ImGui.CalcTextSize(b.Sub) * (size / ImGui.GetFontSize());
                var pos = new Vector2(center.X - (measured.X * 0.5f), center.Y + (titleHeight * 0.5f) + (4f * userScale));
                DrawOutlined(dl, font, size, pos, b.Sub, new Vector3(0.95f, 0.95f, 0.95f), alpha, 1.5f);
            }
        }
    }

    /// <summary>
    /// The game's own centre-screen text (GimmickText, used for mechanic call-outs), as in the BigNaelQuotes plugin.
    /// Local UI only. One line: "TITLE  ·  detail". Hazards use the warning style, everything else the info style.
    /// </summary>
    private void ShowGameText(Banner b)
    {
        try
        {
            var module = RaptureAtkModule.Instance();
            if (module == null)
                return;
            var text = b.Sub.Length > 0 ? $"{b.Title}  ·  {b.Sub}" : b.Title;
            var style = b.Warning ? RaptureAtkModule.TextGimmickHintStyle.Warning : RaptureAtkModule.TextGimmickHintStyle.Info;
            var duration = (int)Math.Ceiling(b.Duration * 10); // tenths of a second

            module->ShowTextGimmickHint(text, style, duration);
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning($"Game text failed: {ex.Message}");
        }
    }

    private static void DrawOutlined(ImDrawListPtr dl, ImFontPtr font, float size, Vector2 pos, string text, Vector3 color, float alpha, float outline)
    {
        var shadow = Rgba(0.05f, 0.04f, 0.02f, alpha * 0.9f);
        for (var i = 0; i < 8; i++)
        {
            var a = i * MathF.PI / 4f;
            dl.AddText(font, size, pos + (new Vector2(MathF.Cos(a), MathF.Sin(a)) * outline), shadow, text);
        }

        dl.AddText(font, size, pos, Rgba(color.X, color.Y, color.Z, alpha), text);
    }

    /// <summary>How long the rare moments' screen-edge glow lasts, seconds.</summary>
    private const double GlowSeconds = 1.4;

    /// <summary>
    /// A soft glow in the banner's colour along all four screen edges: up in 0.15 s, gone by <see cref="GlowSeconds"/>.
    /// With reduced effects it's fainter and doesn't swell.
    /// </summary>
    private void DrawEdgeGlow(Vector3 color, double t)
    {
        if (t > GlowSeconds)
            return;
        var calm = plugin.Configuration.ReducedEffects;
        var k = (float)(t < 0.15 ? t / 0.15 : 1.0 - ((t - 0.15) / (GlowSeconds - 0.15)));
        var peak = (calm ? 0.18f : 0.35f) * Math.Clamp(k, 0f, 1f);
        var viewport = ImGuiHelpers.MainViewport;
        var p = viewport.Pos;
        var s = viewport.Size;
        var depth = MathF.Min(s.X, s.Y) * (calm ? 0.08f : 0.08f + (0.04f * (1f - k)));
        var dl = ImGui.GetBackgroundDrawList();
        var on = Rgba(color.X, color.Y, color.Z, peak);
        var off = Rgba(color.X, color.Y, color.Z, 0f);
        dl.AddRectFilledMultiColor(p, p + new Vector2(s.X, depth), on, on, off, off);
        dl.AddRectFilledMultiColor(new Vector2(p.X, p.Y + s.Y - depth), p + s, off, off, on, on);
        dl.AddRectFilledMultiColor(p, p + new Vector2(depth, s.Y), on, off, off, on);
        dl.AddRectFilledMultiColor(new Vector2(p.X + s.X - depth, p.Y), p + s, off, on, on, off);
    }

    private static float EaseOut(float x) => 1f - ((1f - x) * (1f - x));

    private static uint Rgba(float r, float g, float b, float a) =>
        ((uint)(Math.Clamp(a, 0f, 1f) * 255f) << 24) | ((uint)(Math.Clamp(b, 0f, 1f) * 255f) << 16) |
        ((uint)(Math.Clamp(g, 0f, 1f) * 255f) << 8) | (uint)(Math.Clamp(r, 0f, 1f) * 255f);
}
