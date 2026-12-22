using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;

namespace XIVGolf.Windows;

/// <summary>
/// One piece of the floating shot HUD (see <see cref="ShotSettings.FloatingHud"/>): a small window with no box of its
/// own, its content on a rounded plate, dragged by the plate wherever the player likes (each piece separately; the
/// game keeps the position). It shows while the shot window (the meter) shows; its content is drawn by
/// <see cref="ShotWindow"/>, which owns the shot's state.
/// </summary>
public abstract class ShotPiece : Window
{
    protected ShotPiece(string name, ShotWindow shot)
        : base(name, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoCollapse |
                     ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoResize)
    {
        Shot = shot;
        AllowPinning = false;
        AllowClickthrough = false;
        RespectCloseHotkey = false; // Esc hides the whole HUD through the meter window, not one piece
    }

    protected ShotWindow Shot { get; }

    /// <summary>The piece's width (unscaled); its height follows the content.</summary>
    protected abstract float Width { get; }

    /// <summary>Where the piece first appears, as a fraction of the screen (x, y of its top left corner).</summary>
    protected abstract Vector2 FirstPosition { get; }

    /// <summary>Where the piece first appears on screen (pixels); by default <see cref="FirstPosition"/> of the screen.</summary>
    protected virtual Vector2 FirstScreenPosition()
    {
        var vp = ImGuiHelpers.MainViewport;
        return vp.WorkPos + (vp.WorkSize * FirstPosition);
    }

    /// <summary>
    /// Draws the content (on the plate, inside the window padding). Returns the content width it needs (pixels), or 0:
    /// the piece then widens to it from the next frame, so no text is ever cut at its edge (game fonts, text size).
    /// </summary>
    protected abstract float DrawContent();

    /// <summary>The content width the last frame asked for (pixels), 0 = <see cref="Width"/> is enough.</summary>
    private float needed;

    private IDisposable? skin;
    private IDisposable? noBorder;
    private float height = 80f;

    public override void PreDraw()
    {
        skin = Ui.PushSkin();
        noBorder = ImRaii.PushColor(ImGuiCol.Border, Vector4.Zero).Push(ImGuiCol.BorderShadow, Vector4.Zero);
        var scale = ImGuiHelpers.GlobalScale;
        var pad = ImGui.GetStyle().WindowPadding.X * 2f;
        Size = new Vector2(MathF.Max(Width * Shot.TextScale, MathF.Ceiling((needed + pad) / scale)), height);
        SizeCondition = ImGuiCond.Always;
        Position = FirstScreenPosition();
        PositionCondition = ImGuiCond.FirstUseEver;
    }

    /// <summary>When the piece last appeared (ImGui time), for its fade in.</summary>
    private double openedAt;

    public override void OnOpen() => openedAt = ImGui.GetTime();

    public override void PostDraw()
    {
        noBorder?.Dispose();
        noBorder = null;
        skin?.Dispose();
        skin = null;
    }

    public override void Draw()
    {
        ShotWindow.KeepInsideViewport();
        using var style = Ui.PushSkinStyle();
        // Rounder controls on the pieces, to match their plates (buttons, the angle slider, the card's popups).
        using var round = ImRaii.PushStyle(ImGuiStyleVar.FrameRounding, Ui.Px(8f)).Push(ImGuiStyleVar.GrabRounding, Ui.Px(8f))
            .Push(ImGuiStyleVar.PopupRounding, Ui.Px(12f));
        using var alpha = ImRaii.PushStyle(ImGuiStyleVar.Alpha, Shot.PieceAlpha(openedAt));
        Ui.TrackWindow();
        using var font = Shot.BodyFont();

        var dl = ImGui.GetWindowDrawList();
        dl.ChannelsSplit(2);
        dl.ChannelsSetCurrent(1);
        var top = ImGui.GetCursorScreenPos().Y;
        needed = DrawContent();
        var bottom = ImGui.GetCursorScreenPos().Y - ImGui.GetStyle().ItemSpacing.Y;
        dl.ChannelsSetCurrent(0);
        ShotWindow.DrawPlate(dl, top, bottom, false);
        dl.ChannelsMerge();

        var winStyle = ImGui.GetStyle();
        height = MathF.Ceiling((bottom - ImGui.GetWindowPos().Y + winStyle.WindowPadding.Y) / ImGuiHelpers.GlobalScale);
    }
}

/// <summary>The hole card: HOLE / PAR / STROKE, the pin distance and direction, the wind, Drop and the close "x".</summary>
public sealed class ShotCardWindow : ShotPiece
{
    public ShotCardWindow(ShotWindow shot)
        : base("Golf hole card##XIVGolfShotCard", shot)
    {
    }

    protected override float Width => 284f;

    protected override Vector2 FirstPosition => new(0.985f, 0.25f);

    /// <summary>Beside the shot panel, on its left, tops level (so neither covers the other at any text size).</summary>
    protected override Vector2 FirstScreenPosition()
    {
        var panel = Shot.FloatingFirstPosition();
        var w = Width * Shot.TextScale * ImGuiHelpers.GlobalScale;
        return new Vector2(panel.X - w - (12f * ImGuiHelpers.GlobalScale), panel.Y);
    }

    protected override float DrawContent() => Shot.DrawCardPiece();
}
