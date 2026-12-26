// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Collections;
using System.Threading.Tasks;
using GUO.Configuration;
using GUO.Game.Managers;
using GUO.Game.Scenes;
using GUO.Game.UI.Controls;
using GUO.Renderer;
using GUO.Compat;
using GUO.Renderer.Uohd;
using Uohd.Physics;
using Art = GUO.Game.UI.Gumps.FlightGumpArt;

namespace GUO.Game.UI.Gumps
{
    // Shown for as long as the player flies: the attitude ball between two brass wings that
    // carry the readings, with the keys below.
    internal sealed class FlightGump : PilotGump
    {
        private const FlightKeys Brake = FlightKeys.Left | FlightKeys.Right;
        internal static readonly (FlightKeys Command, int Col, int Row, string Key, string Action)[] Layout =
        [
            (FlightKeys.Left, 0, 0, "Left", "Bank left"), (FlightKeys.Up, 1, 0, "Up", "Dive"),
            (FlightKeys.Right, 2, 0, "Right", "Bank right"), (Brake, 1, 1, "L + R", "Hover"),
            (FlightKeys.Flap, 0, 2, "Space", "Flap"), (FlightKeys.Down, 1, 2, "Down", "Pull up"),
            (FlightKeys.Land, 2, 2, "Esc", "Land")
        ];

        // Painting takes about a tenth of a second, so it runs off the game thread, once.
        private static Task<Color[]> _paint;
        private static Texture2D _case;
        private static BitArray _mask;

        private readonly FlightAttitudeIndicator _ball;
        private readonly Label _altitude, _speed, _bank, _pitch;
        private readonly PilotReadout _readout;
        private readonly PilotButton[] _buttons = new PilotButton[Layout.Length];
        private FlightKeys _pending;
        private FlightFrame _last;

        public FlightGump(World world) : base(world, 0, 0, Art.Width, Art.Height)
        {
            int centre = Width / 2, top = Px(Art.HintTop);
            CanMove = AcceptMouseInput = true;
            CanCloseWithEsc = CanCloseWithRightClick = false;
            _paint ??= Task.Run(Art.Paint);
            IsVisible = _paint.IsCompleted;

            Add(_ball = new FlightAttitudeIndicator
            {
                X = centre - Px(FlightAttitudeIndicator.Size) / 2,
                Y = Px(Art.CentreY) - Px(FlightAttitudeIndicator.Size) / 2
            });
            _altitude = Reading("Altitude", 0, 0);
            _bank = Reading("Bank", 0, 1);
            _speed = Reading("Spd", 1, 0);
            _pitch = Reading("Pitch", 1, 1);
            Add(_readout = new PilotReadout(centre, top - 24));
            for (int i = 0; i < Layout.Length; i++)
            {
                var (command, col, row, key, action) = Layout[i];
                var button = new PilotButton(centre, top, col, row, (int)command, key, action, IconFor(command)) { OnPress = true };
                if (command == Brake) button.SetTooltip("Hold this button or Left + Right to hover. Flap to resume forward flight.");
                Add(_buttons[i] = button);
            }
            Add(PilotButton.Legend(centre, top, 0, 1, "Right drag", "Steer", PilotIcon.MouseRight));
            Add(PilotButton.Legend(centre, top, 2, 1, "Middle drag", "Look", PilotIcon.MouseMiddle));
        }

        public override void OnButtonClick(int buttonID) => _pending = (FlightKeys)buttonID;

        // The panel commands are physical keys, so reversal applies once to
        // every source. A click between two frames still counts as a press.
        internal FlightKeys ReadButtons()
        {
            var keys = _pending;
            _pending = FlightKeys.None;
            if (UIManager.IsModalOpen) return FlightKeys.None;
            if (keys != FlightKeys.None) return keys;
            foreach (var button in _buttons)
                if (button.Held && button.Command != (int)FlightKeys.Land) return (FlightKeys)button.Command;
            return FlightKeys.None;
        }

        internal static bool Engaged(FlightKeys physical, FlightKeys key) =>
            (physical & key) == key && (key is not (FlightKeys.Left or FlightKeys.Right) || (physical & Brake) != Brake);

        internal void ShowInput(FlightKeys physical)
        {
            foreach (var button in _buttons)
                button.Highlight(Engaged(physical, (FlightKeys)button.Command));
        }

        private Label Reading(string name, int side, int row)
        {
            int left = side == 0 ? Art.CentreX - Art.InlayOuter[row] : Art.CentreX + Art.InlayInner;
            var caption = new Label(name, true, 0x0035, font: 1) { X = Px(left) };
            caption.Y = Px(Art.InlayY[row]) - caption.Height / 2;
            Add(caption);
            var value = new Label("", true, 0x0481, font: 1) { Y = caption.Y };
            Add(value);
            return value;
        }

        private static void Set(Label label, string text, int side, int row)
        {
            label.Text = text;
            label.X = Px(Art.CentreX + (side == 0 ? -Art.InlayInner : Art.InlayOuter[row])) - label.Width;
        }

        internal static PilotIcon IconFor(FlightKeys key, bool reversed = false) => key switch
        {
            FlightKeys.Left => PilotIcon.BankLeft,
            FlightKeys.Right => PilotIcon.BankRight,
            FlightKeys.Up => reversed ? PilotIcon.Climb : PilotIcon.Dive,
            FlightKeys.Down => reversed ? PilotIcon.Dive : PilotIcon.Climb,
            FlightKeys.Flap => PilotIcon.Flap,
            Brake => PilotIcon.Hover,
            FlightKeys.Land => PilotIcon.Land,
            _ => PilotIcon.None
        };
        internal static string PitchText(int pitch) => $"{pitch:+0;-0;0}°";
        internal static string BankText(int roll) => roll == 0 ? "0°" : $"{Math.Abs(roll)}° {(roll < 0 ? "L" : "R")}";

        public override bool Contains(int x, int y) => ContainsArt(_mask, x, y);

        public override bool AddToRenderLists(RenderLists lists, int x, int y, ref float depth)
        {
            if (!IsVisible || IsDisposed) return false;
            float layer = depth;
            lists.AddGumpNoAtlas(batcher =>
            {
                if (!Godot.GodotObject.IsInstanceValid(_case)) _case = Build(_paint.Result);
                batcher.Draw(_case, new Rectangle(x, y, Width, Height), ShaderHueTranslator.GetHueVector(0), layer);
                return true;
            });
            return base.AddToRenderLists(lists, x, y, ref depth);
        }

        private static Texture2D Build(Color[] pixels)
        {
            _mask = new BitArray(pixels.Length);
            for (int i = 0; i < pixels.Length; i++) _mask[i] = pixels[i].A >= 128;
            return Upload(null, pixels, Art.Width, Art.Height);
        }

        internal static Godot.ImageTexture Upload(Godot.ImageTexture texture, Color[] pixels, int width, int height)
        {
            var rgba = new byte[pixels.Length * 4];
            for (int i = 0; i < pixels.Length; i++)
            {
                var c = pixels[i];
                if (c.A == 0) continue;
                // The instrument painter composites premultiplied colors. Godot expects straight alpha.
                rgba[i * 4] = (byte)Math.Min(255, c.R * 255 / c.A);
                rgba[i * 4 + 1] = (byte)Math.Min(255, c.G * 255 / c.A);
                rgba[i * 4 + 2] = (byte)Math.Min(255, c.B * 255 / c.A);
                rgba[i * 4 + 3] = c.A;
            }
            using var image = Godot.Image.CreateFromData(width, height, false, Godot.Image.Format.Rgba8, rgba);
            if (texture == null) return Godot.ImageTexture.CreateFromImage(image);
            texture.Update(image);
            return texture;
        }

        public override void Update()
        {
            if (World.Player?.Flight.Active != true)
            {
                Dispose();
                return;
            }
            IsVisible = _paint.IsCompleted;
            var frame = World.Player.Flight;
            bool first = !_last.Active;
            bool reversed = ProfileManager.CurrentProfile.ReverseFlightPitch;
            bool approaching = World.Player.FlightMotion.Approaching;
            bool hovering = frame.Flapping && frame.Speed == 0 && World.Player.FlightMotion.Airborne(Time.Ticks);
            bool perched = World.Player.FlightMotion.Perched;
            _readout.Show(perched ? "Perched" : approaching ? "Landing" : hovering ? "Hovering" :
                frame.Flapping ? "Flapping" : "Gliding", frame.Heading);
            foreach (var button in _buttons)
            {
                var command = (FlightKeys)button.Command;
                if (command == FlightKeys.Flap) button.Action = perched ? "Launch" : "Flap";
                if (command is FlightKeys.Up or FlightKeys.Down)
                {
                    button.Icon = IconFor(command, reversed);
                    bool climb = button.Icon == PilotIcon.Climb;
                    button.Action = climb ? (hovering ? "Ascend" : "Pull up") : (hovering ? "Descend" : "Dive");
                }
            }
            if (first || _last.Point.Z != frame.Point.Z) Set(_altitude, frame.Point.Z.ToString(), 0, 0);
            if (first || _last.Speed != frame.Speed) Set(_speed, PilotReadout.CompactSpeed(frame.Speed), 1, 0);
            if (first || _last.Roll != frame.Roll) Set(_bank, BankText(frame.Roll), 0, 1);
            if (first || _last.Pitch != frame.Pitch) Set(_pitch, PitchText(frame.Pitch), 1, 1);
            _ball.Show(frame.Roll, frame.Pitch, Time.Delta * 1000);
            _last = frame;
            base.Update();
        }

    }
}
