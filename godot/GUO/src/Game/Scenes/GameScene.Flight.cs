// SPDX-License-Identifier: BSD-2-Clause
using System;
using GUO.Configuration;
using GUO.Game.Managers;
using GUO.Game.UI.Gumps;
using GUO.Input;
using GUO.Network;
using GUO.Platform.Sdl;
using Uohd.Physics;
using Key = GUO.Platform.Sdl.SDL.SDL_Keycode;

namespace GUO.Game.Scenes
{
    internal partial class GameScene
    {
        private FlightKeys _flightKeys, _sentFlightKeys;
        private FlightGump _flightPanel;
        private uint _flightSent;
        private bool _controllingFlight, _flapPressed;

        internal static FlightKeys FlightKey(Key key) => key switch
        {
            Key.SDLK_LEFT => FlightKeys.Left,
            Key.SDLK_UP => FlightKeys.Up,
            Key.SDLK_DOWN => FlightKeys.Down,
            Key.SDLK_RIGHT => FlightKeys.Right,
            Key.SDLK_SPACE => FlightKeys.Flap,
            Key.SDLK_ESCAPE => FlightKeys.Land,
            _ => FlightKeys.None
        };

        internal static FlightKeys FilterFlightKeys(FlightKeys keys, string chatText, bool chatOpened)
        {
            // An empty chat opened with Enter still owns the editing keys, but a
            // leading space is a wingbeat. Once a message starts, spaces belong to it.
            if (!string.IsNullOrWhiteSpace(chatText)) return FlightKeys.None;
            return chatOpened ? keys & FlightKeys.Flap : keys;
        }

        private static FlightKeys FilterFlightKeys(FlightKeys keys)
        {
            var chat = UIManager.SystemChat;
            var focus = UIManager.KeyboardFocusControl;
            if (UIManager.IsModalOpen || (focus != null && focus != chat?.TextBoxControl) ||
                chat != null && chat.Mode != ChatMode.Default)
                return FlightKeys.None;

            return FilterFlightKeys(keys, chat?.TextBoxControl.Text,
                chat?.IsActive == true && ProfileManager.CurrentProfile.ActivateChatAfterEnter);
        }

        internal static FlightKeys PressFlightKey(FlightKeys held, FlightKeys control) =>
            control == FlightKeys.Land || held == FlightKeys.Land ? control : held | control;

        internal bool TryFlightKey(SDL.SDL_KeyboardEvent e)
        {
            var key = (Key)e.key;
            var control = FlightKey(key);
            if (control == FlightKeys.None || _world.Player?.Flight.Active != true || FilterFlightKeys(control) == FlightKeys.None)
                return false;
            if (Keyboard.Ctrl || Keyboard.Shift || Keyboard.Alt || _world.Macros.FindMacro(key, false, false, false) != null)
                return false;
            if (e.repeat) return true;

            _flightKeys = PressFlightKey(_flightKeys, control);
            if (control == FlightKeys.Flap) _flapPressed = true;
            if (control == FlightKeys.Land) _flapPressed = false;
            return true;
        }

        private bool ReleaseFlightKey(Key key)
        {
            var control = FlightKey(key);
            if ((_flightKeys & control) == 0) return false;
            if (control != FlightKeys.Land) _flightKeys &= ~control;
            return true;
        }

        // Keep the physical keys until key-up. A change in the options gump
        // cannot strand a held key or change the meaning of a network bit.
        internal static FlightKeys FlightControls(FlightKeys keys, bool reverse, int dx, int dy) =>
            FlightControls(keys, reverse, dx, dy, out _);

        internal static FlightKeys FlightControls(FlightKeys keys, bool reverse, int dx, int dy, out FlightKeys physical)
        {
            if (keys == FlightKeys.Land) return physical = keys;
            const FlightKeys pitch = FlightKeys.Up | FlightKeys.Down;
            if ((keys & (FlightKeys.Left | FlightKeys.Right)) == 0)
                keys |= dx < -14 ? FlightKeys.Left : dx > 14 ? FlightKeys.Right : FlightKeys.None;
            if ((keys & pitch) == 0)
                keys |= dy < -14 ? FlightKeys.Up : dy > 14 ? FlightKeys.Down : FlightKeys.None;
            physical = keys;
            if (reverse && (keys & pitch) is FlightKeys.Up or FlightKeys.Down) keys ^= pitch;
            return keys;
        }

        internal void UpdateFlightInput()
        {
            if (!_world.Player.Flight.Active)
            {
                if (_controllingFlight)
                {
                    _flightPanel?.Dispose();
                    _flightPanel = null;
                    _rightMousePressed = _continueRunning = false;
                    _flightKeys = FlightKeys.None;
                    _flapPressed = false;
                    _controllingFlight = false;
                }
                return;
            }
            if (!_controllingFlight)
            {
                Array.Clear(_flags);
                _rightMousePressed = _continueRunning = _jumpKeyHeld = _jumpClickConsumed = false;
                if (_followingMode) StopFollowing();
            }
            if (_flightPanel == null || _flightPanel.IsDisposed)
                UIManager.Add(_flightPanel = new FlightGump(_world));
            if (_flightKeys != FlightKeys.Land && _flightKeys != FlightKeys.None)
                _flightKeys = FilterFlightKeys(_flightKeys);

            var drag = _rightMousePressed && Mouse.RButtonPressed && !UIManager.IsModalOpen
                ? Mouse.RDragOffset : default;
            // Preserve a tap released between client frames. Landing is a request,
            // not a held key: never replay it after the server rejects an approach.
            var keys = _flightKeys;
            if (_flapPressed) keys |= FilterFlightKeys(FlightKeys.Flap);
            _flapPressed = false;
            var panel = _flightPanel.ReadButtons();
            if (keys == FlightKeys.Land || panel == FlightKeys.Land) keys = FlightKeys.Land;
            else keys |= panel;
            bool reverse = ProfileManager.CurrentProfile.ReverseFlightPitch;
            var controls = FlightControls(keys, reverse, drag.X, drag.Y, out var physical);
            _flightPanel.ShowInput(physical);
            // Older shards sample only the latest packet each beat. Let Land stand
            // until the heartbeat, unless the pilot supplies another control.
            bool releasingLand = _sentFlightKeys == FlightKeys.Land && controls == FlightKeys.None;
            if (!_controllingFlight || (controls != _sentFlightKeys && !releasingLand) || Time.Ticks - _flightSent >= 250)
            {
                if (NetClient.Socket.IsConnected
#if DEBUG
                    || Host.UohdShot.CheckingInput
#endif
                ) NetClient.Socket.Send_EmoteAction(FlightWire.Control(controls));
                _sentFlightKeys = controls;
                if (controls == FlightKeys.Land) _flightKeys = FlightKeys.None;
                _flightSent = Time.Ticks;
            }
            _controllingFlight = true;
        }
    }
}
