using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace SamplePlugin
{
    /// <summary>
    /// The visual design system: colours, the global ImGui theme and a set of custom-drawn widgets
    /// (navigation buttons, pill tabs, glowing buttons, cards, progress bars, chips).
    /// </summary>
    public sealed partial class Plugin
    {
        // ---------------------------------------------------------------- palette
        private static readonly Vector4 UiBgDeep   = new Vector4(0.030f, 0.026f, 0.052f, 1f);
        private static readonly Vector4 UiBgPanel  = new Vector4(0.062f, 0.050f, 0.094f, 1f);
        private static readonly Vector4 UiBgCard   = new Vector4(0.088f, 0.074f, 0.130f, 1f);
        private static readonly Vector4 UiBgRaised = new Vector4(0.125f, 0.104f, 0.178f, 1f);
        private static readonly Vector4 UiAccent   = new Vector4(0.74f, 0.30f, 1.00f, 1f);
        private static readonly Vector4 UiAccentLt = new Vector4(0.90f, 0.62f, 1.00f, 1f);
        private static readonly Vector4 UiHot      = new Vector4(1.00f, 0.28f, 0.60f, 1f);
        private static readonly Vector4 UiCool     = new Vector4(0.33f, 0.66f, 1.00f, 1f);
        private static readonly Vector4 UiGold     = new Vector4(1.00f, 0.80f, 0.35f, 1f);
        private static readonly Vector4 UiOk       = new Vector4(0.35f, 0.95f, 0.55f, 1f);
        private static readonly Vector4 UiDanger   = new Vector4(1.00f, 0.32f, 0.38f, 1f);
        private static readonly Vector4 UiText     = new Vector4(0.94f, 0.92f, 0.98f, 1f);
        private static readonly Vector4 UiDim      = new Vector4(0.62f, 0.58f, 0.74f, 1f);

        // ---------------------------------------------------------------- global theme
        private const int ThemeVarCount = 12;

        private static readonly (ImGuiCol Col, Vector4 Value)[] ThemeColors =
        {
            (ImGuiCol.Text,                 UiText),
            (ImGuiCol.TextDisabled,         UiDim),
            (ImGuiCol.WindowBg,             UiBgDeep),
            (ImGuiCol.ChildBg,              UiBgCard),
            (ImGuiCol.PopupBg,              UiBgPanel),
            (ImGuiCol.Border,               new Vector4(0.74f, 0.30f, 1.00f, 0.32f)),
            (ImGuiCol.FrameBg,              new Vector4(0.048f, 0.040f, 0.078f, 1f)),
            (ImGuiCol.FrameBgHovered,       new Vector4(0.110f, 0.090f, 0.170f, 1f)),
            (ImGuiCol.FrameBgActive,        new Vector4(0.150f, 0.120f, 0.220f, 1f)),
            (ImGuiCol.Button,               new Vector4(0.40f, 0.16f, 0.62f, 1f)),
            (ImGuiCol.ButtonHovered,        new Vector4(0.55f, 0.22f, 0.82f, 1f)),
            (ImGuiCol.ButtonActive,         new Vector4(0.66f, 0.30f, 0.95f, 1f)),
            (ImGuiCol.CheckMark,            new Vector4(0.95f, 0.62f, 1.00f, 1f)),
            (ImGuiCol.SliderGrab,           new Vector4(0.74f, 0.30f, 1.00f, 1f)),
            (ImGuiCol.SliderGrabActive,     new Vector4(0.95f, 0.50f, 1.00f, 1f)),
            (ImGuiCol.Header,               new Vector4(0.40f, 0.16f, 0.62f, 0.55f)),
            (ImGuiCol.HeaderHovered,        new Vector4(0.55f, 0.22f, 0.82f, 0.75f)),
            (ImGuiCol.HeaderActive,         new Vector4(0.66f, 0.30f, 0.95f, 0.90f)),
            (ImGuiCol.Separator,            new Vector4(0.74f, 0.30f, 1.00f, 0.25f)),
            (ImGuiCol.ScrollbarBg,          new Vector4(0f, 0f, 0f, 0.20f)),
            (ImGuiCol.ScrollbarGrab,        new Vector4(0.36f, 0.20f, 0.52f, 1f)),
            (ImGuiCol.ScrollbarGrabHovered, new Vector4(0.50f, 0.28f, 0.72f, 1f)),
            (ImGuiCol.ScrollbarGrabActive,  new Vector4(0.64f, 0.36f, 0.90f, 1f)),
            (ImGuiCol.TitleBg,              UiBgPanel),
            (ImGuiCol.TitleBgActive,        new Vector4(0.12f, 0.07f, 0.20f, 1f)),
            (ImGuiCol.PlotHistogram,        new Vector4(0.90f, 0.30f, 0.70f, 1f)),
        };

        private void PushTheme()
        {
            ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 10f);
            ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 12f);
            ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 8f);
            ImGui.PushStyleVar(ImGuiStyleVar.PopupRounding, 10f);
            ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarRounding, 12f);
            ImGui.PushStyleVar(ImGuiStyleVar.GrabRounding, 8f);
            ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(10, 9));
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(12, 7));
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(14, 12));
            ImGui.PushStyleVar(ImGuiStyleVar.ChildBorderSize, 1f);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 1f);
            ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarSize, 11f);
            foreach (var (col, value) in ThemeColors) ImGui.PushStyleColor(col, value);
        }

        private void PopTheme()
        {
            ImGui.PopStyleVar(ThemeVarCount);
            ImGui.PopStyleColor(ThemeColors.Length);
        }

        // ---------------------------------------------------------------- helpers
        private static uint UiCol(Vector4 c, float alpha = 1f)
            => ImGui.GetColorU32(new Vector4(c.X, c.Y, c.Z, c.W * alpha));

        /// <summary>A thin gradient line, used under headings.</summary>
        private void UiGradientLine(float width, Vector4 a, Vector4 b)
        {
            var p = ImGui.GetCursorScreenPos();
            var dl = ImGui.GetWindowDrawList();
            dl.AddRectFilledMultiColor(p, new Vector2(p.X + width, p.Y + 2f), UiCol(a), UiCol(b, 0f), UiCol(b, 0f), UiCol(a));
            ImGui.Dummy(new Vector2(1, 6));
        }

        private void UiSectionTitle(string text, Vector4 color)
        {
            ImGui.SetWindowFontScale(1.12f);
            ImGui.TextColored(color, text);
            ImGui.SetWindowFontScale(1f);
            UiGradientLine(ImGui.GetContentRegionAvail().X, color, color);
        }

        /// <summary>Large navigation button for the left rail.</summary>
        private bool UiNavButton(string id, string title, string subtitle, bool selected, Vector2 size)
        {
            var pos = ImGui.GetCursorScreenPos();
            bool clicked = ImGui.InvisibleButton(id, size);
            bool hovered = ImGui.IsItemHovered();
            var dl = ImGui.GetWindowDrawList();
            var max = new Vector2(pos.X + size.X, pos.Y + size.Y);

            if (selected)
            {
                dl.AddRectFilled(pos, max, UiCol(UiAccent, 0.22f), 10f);
                dl.AddRect(pos, max, UiCol(UiAccent, 0.55f), 10f);
                dl.AddRectFilled(new Vector2(pos.X + 3, pos.Y + 9), new Vector2(pos.X + 7, max.Y - 9), UiCol(UiHot), 2f);
            }
            else if (hovered)
            {
                dl.AddRectFilled(pos, max, UiCol(UiAccent, 0.10f), 10f);
            }

            float lh = ImGui.GetTextLineHeight();
            dl.AddText(new Vector2(pos.X + 20, pos.Y + (size.Y - lh * 2f - 2f) / 2f), UiCol(selected ? UiText : (hovered ? UiText : UiDim)), title);
            dl.AddText(new Vector2(pos.X + 20, pos.Y + (size.Y - lh * 2f - 2f) / 2f + lh + 2f), UiCol(UiDim, selected ? 1f : 0.7f), subtitle);
            return clicked;
        }

        /// <summary>Rounded "pill" tab used for sub-pages.</summary>
        private bool UiPillTab(string label, bool selected)
        {
            var ts = ImGui.CalcTextSize(label);
            var size = new Vector2(ts.X + 32, 30);
            var pos = ImGui.GetCursorScreenPos();
            bool clicked = ImGui.InvisibleButton("##pill" + label, size);
            bool hovered = ImGui.IsItemHovered();
            var dl = ImGui.GetWindowDrawList();
            var max = new Vector2(pos.X + size.X, pos.Y + size.Y);

            if (selected)
            {
                dl.AddRectFilled(pos, max, UiCol(UiAccent, 0.95f), 15f);
                dl.AddRectFilled(pos, new Vector2(max.X, pos.Y + size.Y / 2f), UiCol(new Vector4(1, 1, 1, 1), 0.10f), 15f, ImDrawFlags.RoundCornersTop);
            }
            else
            {
                dl.AddRectFilled(pos, max, UiCol(hovered ? UiBgRaised : UiBgCard), 15f);
                dl.AddRect(pos, max, UiCol(UiAccent, hovered ? 0.55f : 0.25f), 15f);
            }
            dl.AddText(new Vector2(pos.X + (size.X - ts.X) / 2f, pos.Y + (size.Y - ts.Y) / 2f),
                UiCol(selected ? new Vector4(1, 1, 1, 1) : (hovered ? UiText : UiDim)), label);
            return clicked;
        }

        /// <summary>Solid rounded button with a soft glow when hovered.</summary>
        private bool UiGlowButton(string id, string label, Vector2 size, Vector4 color)
        {
            var pos = ImGui.GetCursorScreenPos();
            bool clicked = ImGui.InvisibleButton(id, size);
            bool hovered = ImGui.IsItemHovered();
            bool held = ImGui.IsItemActive();
            var dl = ImGui.GetWindowDrawList();
            var max = new Vector2(pos.X + size.X, pos.Y + size.Y);

            if (hovered)
                dl.AddRectFilled(new Vector2(pos.X - 3, pos.Y - 3), new Vector2(max.X + 3, max.Y + 3), UiCol(color, 0.28f), 13f);
            dl.AddRectFilled(pos, max, UiCol(color, held ? 0.78f : 1f), 10f);
            dl.AddRectFilled(pos, new Vector2(max.X, pos.Y + size.Y / 2f), UiCol(new Vector4(1, 1, 1, 1), 0.12f), 10f, ImDrawFlags.RoundCornersTop);
            dl.AddRect(pos, max, UiCol(new Vector4(1, 1, 1, 1), 0.18f), 10f);

            var ts = ImGui.CalcTextSize(label);
            dl.AddText(new Vector2(pos.X + (size.X - ts.X) / 2f, pos.Y + (size.Y - ts.Y) / 2f), UiCol(new Vector4(1, 1, 1, 1)), label);
            return clicked;
        }

        private bool UiBeginCard(string id, Vector2 size, Vector4 accent)
        {
            ImGui.PushStyleColor(ImGuiCol.ChildBg, UiBgCard);
            ImGui.PushStyleColor(ImGuiCol.Border, new Vector4(accent.X, accent.Y, accent.Z, 0.35f));
            return ImGui.BeginChild(id, size, true, ImGuiWindowFlags.NoScrollbar);
        }

        private void UiEndCard()
        {
            ImGui.EndChild();
            ImGui.PopStyleColor(2);
        }

        private void UiStatCard(string id, string label, string value, Vector4 accent, float width)
        {
            if (UiBeginCard(id, new Vector2(width, 88), accent))
            {
                var wp = ImGui.GetWindowPos();
                ImGui.GetWindowDrawList().AddRectFilledMultiColor(
                    new Vector2(wp.X + 1, wp.Y + 1), new Vector2(wp.X + width - 1, wp.Y + 4),
                    UiCol(accent), UiCol(accent, 0.15f), UiCol(accent, 0.15f), UiCol(accent));
                ImGui.TextColored(UiDim, label);
                ImGui.SetWindowFontScale(1.7f);
                ImGui.TextColored(UiText, value);
                ImGui.SetWindowFontScale(1f);
            }
            UiEndCard();
        }

        /// <summary>Rounded progress bar with a gradient fill and an optional centred label.</summary>
        private void UiProgress(float fraction, Vector2 size, Vector4 a, Vector4 b, string? label)
        {
            fraction = Math.Clamp(fraction, 0f, 1f);
            var pos = ImGui.GetCursorScreenPos();
            ImGui.Dummy(size);
            var dl = ImGui.GetWindowDrawList();
            float r = size.Y / 2f;

            dl.AddRectFilled(pos, new Vector2(pos.X + size.X, pos.Y + size.Y), UiCol(UiBgDeep), r);
            if (fraction > 0.001f)
            {
                float w = Math.Max(size.Y, size.X * fraction);
                dl.AddRectFilled(pos, new Vector2(pos.X + w, pos.Y + size.Y), UiCol(a), r);
                if (w > size.Y * 2f)
                    dl.AddRectFilledMultiColor(new Vector2(pos.X + r, pos.Y), new Vector2(pos.X + w - r, pos.Y + size.Y),
                        UiCol(a), UiCol(b), UiCol(b), UiCol(a));
                if (w > size.Y * 2f)
                    dl.AddCircleFilled(new Vector2(pos.X + w - r, pos.Y + r), r, UiCol(b));
            }
            dl.AddRect(pos, new Vector2(pos.X + size.X, pos.Y + size.Y), UiCol(UiAccent, 0.30f), r);

            if (label != null)
            {
                var ts = ImGui.CalcTextSize(label);
                dl.AddText(new Vector2(pos.X + (size.X - ts.X) / 2f, pos.Y + (size.Y - ts.Y) / 2f), UiCol(new Vector4(1, 1, 1, 1)), label);
            }
        }

        /// <summary>A small status chip drawn at an absolute screen position. Returns its width.</summary>
        private float UiChipAt(Vector2 pos, string text, Vector4 color)
        {
            var ts = ImGui.CalcTextSize(text);
            float w = ts.X + 32f;
            var dl = ImGui.GetWindowDrawList();
            var max = new Vector2(pos.X + w, pos.Y + 24f);
            dl.AddRectFilled(pos, max, UiCol(color, 0.16f), 12f);
            dl.AddRect(pos, max, UiCol(color, 0.60f), 12f);
            dl.AddCircleFilled(new Vector2(pos.X + 12f, pos.Y + 12f), 3.5f, UiCol(color));
            dl.AddText(new Vector2(pos.X + 22f, pos.Y + 12f - ts.Y / 2f), UiCol(color), text);
            return w;
        }

        /// <summary>Thin gradient accent line along the top of the HUD overlay.</summary>
        private void DrawOverlayAccent()
        {
            var p = ImGui.GetWindowPos();
            var s = ImGui.GetWindowSize();
            ImGui.GetWindowDrawList().AddRectFilledMultiColor(
                new Vector2(p.X + 6, p.Y + 1), new Vector2(p.X + s.X - 6, p.Y + 4),
                UiCol(UiAccent), UiCol(UiHot), UiCol(UiHot), UiCol(UiAccent));
        }

        /// <summary>Round close button (an X). Returns true when clicked.</summary>
        private bool UiCloseButton(string id)
        {
            var size = new Vector2(28, 28);
            var pos = ImGui.GetCursorScreenPos();
            bool clicked = ImGui.InvisibleButton(id, size);
            bool hovered = ImGui.IsItemHovered();
            var dl = ImGui.GetWindowDrawList();
            var c = new Vector2(pos.X + 14, pos.Y + 14);
            dl.AddCircleFilled(c, 14f, UiCol(hovered ? UiDanger : UiBgRaised, hovered ? 0.85f : 1f));
            uint x = UiCol(UiText);
            dl.AddLine(new Vector2(c.X - 5, c.Y - 5), new Vector2(c.X + 5, c.Y + 5), x, 2f);
            dl.AddLine(new Vector2(c.X + 5, c.Y - 5), new Vector2(c.X - 5, c.Y + 5), x, 2f);
            return clicked;
        }
    }
}
