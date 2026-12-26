// SPDX-License-Identifier: BSD-2-Clause
using System;
using GUO.Game.Managers;
using GUO.Game.Scenes;
using GUO.Game.UI.Controls;
using GUO.Input;
using GUO.Renderer;
using GUO.Compat;
using GUO.Renderer.Uohd;

namespace GUO.Game.UI.Gumps
{
    // Both instruments use world bearings, clockwise from north. The compass
    // needle points to north, so its rotation has the opposite sign.
    internal sealed class PilotReadout : Control
    {
        private static readonly string[] Points = ["N", "NNE", "NE", "ENE", "E", "ESE", "SE", "SSE",
            "S", "SSW", "SW", "WSW", "W", "WNW", "NW", "NNW"];
        private static Texture2D _art;
        internal static Texture2D Art => _art ??= UohdGumpArt.Load("Ships/pilot.png");
        private readonly Label _mode, _heading;
        private int _degrees = -2;

        internal PilotReadout(int centre, int top)
        {
            Width = 174;
            Height = 20;
            X = centre - Width / 2;
            Y = top;
            AcceptMouseInput = WantUpdateSize = false;
            Add(_mode = new Label("", true, 0x0481, font: 1));
            Add(_heading = new Label("", true, 0x0035, font: 1));
        }

        internal static string Bearing(int degrees) =>
            FormattableString.Invariant($"{Points[(degrees * 16 + 180) / 360 % 16]}  {degrees:000}°");

        internal static string SpeedText(byte speed) => FormattableString.Invariant($"{speed / 10f:0.0} tiles/s");
        internal static string CompactSpeed(byte speed) => FormattableString.Invariant($"{speed / 10f:0.0} t/s");

        internal void Show(string mode, float? heading)
        {
            if (_mode.Text != mode) Centre(_mode, mode, 46);
            int degrees = heading.HasValue ? ((int)MathF.Round(heading.Value, MidpointRounding.AwayFromZero) % 360 + 360) % 360 : -1;
            if (degrees == _degrees) return;
            _degrees = degrees;
            Centre(_heading, degrees < 0 ? "—" : Bearing(degrees), 128);
        }

        private void Centre(Label label, string text, int x)
        {
            label.Text = text;
            label.X = x - label.Width / 2;
            label.Y = (Height - label.Height) / 2;
        }

        public override bool AddToRenderLists(RenderLists lists, int x, int y, ref float depth)
        {
            float layer = depth;
            lists.AddGumpNoAtlas(b =>
            {
                if (Art == null) return false;
                b.Draw(Art, new Rectangle(x, y, Width, Height), new Rectangle(0, 47, 232, 26), ShaderHueTranslator.GetHueVector(0), layer);
                return true;
            });
            return base.AddToRenderLists(lists, x, y, ref depth);
        }
    }

    // The nautical and winged glyphs occupy successive rows in pilot.svg.
    internal enum PilotIcon
    {
        None, Port, Starboard, Stop, Raise, Lower, Helm, TurnLeft, Forward, TurnRight, Backward,
        Glide, BankLeft, BankRight, Climb, Dive, Flap, Hover, Land, MouseRight, MouseMiddle
    }

    internal sealed class PilotButton : Control
    {
        internal const int Column = 74, Row = 37;
        internal int Command;
        internal PilotIcon Icon;
        private readonly Label _key, _action;
        private bool _active, _pressed;
        private uint? _flash;
        internal bool Held => _pressed && Mouse.LButtonPressed && Client.Game.IsActive && !UIManager.IsModalOpen;
        internal bool OnPress;
        private bool IsLegend { get; set; }
        internal string Shortcut
        {
            set
            {
                Caption(_key, value, 10);
                _key.X = (Width + 18 - _key.Width) / 2;
            }
        }
        internal string Action { set => Caption(_action, value, 24); }

        internal PilotButton(int centre, int top, int col, int row, int command, string key, string action,
            PilotIcon icon = PilotIcon.None)
        {
            Command = command;
            Icon = icon;
            Width = 71;
            Height = 35;
            X = centre - Width / 2 + (col - 1) * Column;
            Y = top + row * Row;
            CanMove = WantUpdateSize = false;
            AcceptMouseInput = true;
            Add(_key = new Label("", true, 0x0035, font: 1));
            Add(_action = new Label("", true, 0x0481, font: 1));
            Shortcut = key;
            Action = action;
        }

        internal static PilotButton Legend(int centre, int top, int col, int row, string gesture, string action, PilotIcon icon)
        {
            var hint = new PilotButton(centre, top, col, row, 0, action, gesture, icon)
            {
                AcceptMouseInput = false, IsLegend = true
            };
            hint._key.Hue = 0x0481;
            return hint;
        }

        private void Caption(Label label, string text, int y)
        {
            if (label.Text == text) return;
            label.Text = text;
            label.X = (Width - label.Width) / 2;
            label.Y = y - label.Height / 2;
        }

        // Latch the beginning of short taps across at least one redraw.
        // Long holds go dark immediately on release, regardless of momentum.
        internal void Highlight(bool active)
        {
            if (active && !_active) _flash = Time.Ticks + 110;
            _active = active;
        }

        protected override void OnMouseDown(int x, int y, MouseButtonType button)
        {
            if (button != MouseButtonType.Left) return;
            _pressed = true;
            _flash = Time.Ticks + 110;
            if (OnPress) OnButtonClick(Command);
        }

        protected override void OnMouseExit(int x, int y) => _pressed = false;

        protected override void OnMouseUp(int x, int y, MouseButtonType button)
        {
            if (button != MouseButtonType.Left) return;
            bool click = _pressed && !OnPress && MouseIsOver;
            _pressed = false;
            if (click) OnButtonClick(Command);
        }

        public override void Update()
        {
            if (!Held) _pressed = false;
            base.Update();
        }

        public override bool AddToRenderLists(RenderLists lists, int x, int y, ref float depth)
        {
            if (_flash is uint end && (int)(end - Time.Ticks) <= 0) _flash = null;
            bool lit = IsEnabled && (_active || Held || _flash.HasValue);
            int state = lit ? 2 : MouseIsOver && IsEnabled ? 1 : 0;
            float layer = depth;
            _action.Hue = (ushort)(!IsEnabled ? 0x0386 : IsLegend ? 0x0035 : 0x0481);
            if (!IsLegend) _key.Hue = (ushort)(IsEnabled ? 0x0035 : 0x0386);
            lists.AddGumpNoAtlas(b =>
            {
                var hue = ShaderHueTranslator.GetHueVector(0);
                var face = IsLegend ? new Rectangle(0, 157, 94, 46) : new Rectangle(state * 94, 0, 94, 46);
                if (PilotReadout.Art == null) return false;
                b.Draw(PilotReadout.Art, new Rectangle(x, y, Width, Height), face, hue, layer);
                if (Icon != PilotIcon.None)
                {
                    int iconX = _key.Text.Length == 0 ? (Width - 18) / 2 : _key.X - 19;
                    int index = (int)Icon - 1;
                    var glyph = new Rectangle(index % 10 * 24, 75 + index / 10 * 20, 24, 20);
                    b.Draw(PilotReadout.Art, new Rectangle(x + iconX, y + 2, 18, 15), glyph,
                        IsEnabled ? hue : ShaderHueTranslator.GetHueVector(0, false, .55f), layer);
                }
                return true;
            });
            return base.AddToRenderLists(lists, x, y, ref depth);
        }
    }
}
