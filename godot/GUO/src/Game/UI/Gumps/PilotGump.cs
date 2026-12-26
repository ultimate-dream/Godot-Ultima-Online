// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Collections;
using System.Collections.Generic;
using GUO.Game.Managers;
using GUO.Compat;

namespace GUO.Game.UI.Gumps
{
    internal abstract class PilotGump : Gump
    {
        // Keep the original art coordinates, but lay out controls in client
        // pixels so text stays crisp and hit boxes match what is drawn.
        internal static int Px(int art) => (art * 3 + 2) / 4;

        private static readonly Dictionary<Type, Point> Dragged = new();
        private readonly int _artWidth, _artHeight;
        private Point _window;
        private Rectangle _view;

        protected PilotGump(World world, uint local, uint server, int width, int height)
            : base(world, local, server)
        {
            (_artWidth, _artHeight) = (width, height);
            Width = Px(width);
            Height = Px(height);
            ActivePage = 1;
            WantUpdateSize = false;
            // The offline helm can be constructed before the world scene.
            if (Client.Game.Scene is Scenes.GameScene) Place();
        }

        protected bool ContainsArt(BitArray mask, int x, int y)
        {
            if ((uint)x >= Width || (uint)y >= Height || !base.Contains(x, y)) return false;
            int u = (2 * x + 1) * _artWidth / (2 * Width);
            int v = (2 * y + 1) * _artHeight / (2 * Height);
            return mask == null || mask[v * _artWidth + u];
        }

        private void Place()
        {
            _window = WindowSize();
            _view = Client.Game.Scene.Camera.Bounds;
            var occupied = new List<Rectangle>();
            foreach (var panel in UIManager.Gumps)
                if (panel != this && panel is not WorldViewportGump && panel.IsVisible && !panel.IsDisposed &&
                    panel.Width > 0 && panel.Height > 0)
                    occupied.Add(panel.Bounds);
            bool remembered = Dragged.TryGetValue(GetType(), out var saved) ||
                ServerSerial != 0 && UIManager.GetGumpCachePosition(ServerSerial, out saved);
            Location = FindPosition(_window, _view, new Point(Width, Height), occupied, remembered ? saved : null);
        }

        private static Point WindowSize()
        {
            var bounds = Client.Game.ClientBounds;
            return new Point(bounds.Width, bounds.Height);
        }

        public override void Update()
        {
            base.Update();
            if (!UIManager.IsDragging && (_window != WindowSize() || _view != Client.Game.Scene.Camera.Bounds))
                Place();
        }

        protected override void OnDragEnd(int x, int y)
        {
            base.OnDragEnd(x, y);
            X = Math.Clamp(X, 0, Math.Max(0, _window.X - Width));
            Y = Math.Clamp(Y, 0, Math.Max(0, _window.Y - Height));
            Dragged[GetType()] = Location;
        }

        internal static Point FindPosition(Point window, Rectangle viewport, Point size,
            List<Rectangle> occupied, Point? saved = null)
        {
            int right = Math.Max(0, window.X - size.X), bottom = Math.Max(0, window.Y - size.Y);
            const int gap = 8;
            var centre = viewport.Center;
            var focus = new Rectangle(centre.X - viewport.Width / 6, centre.Y - viewport.Height / 6,
                viewport.Width / 3, viewport.Height / 3);
            Point best = default;
            (long overlap, int margin, int distance) score = (long.MaxValue, 0, 0);

            static int Area(Rectangle r) => r.Width * r.Height;
            long Cost(Rectangle box)
            {
                long total = Area(Rectangle.Intersect(box, viewport)) + 4L * Area(Rectangle.Intersect(box, focus));
                foreach (var other in occupied)
                    total += Area(Rectangle.Intersect(box, other));
                return total;
            }

            void Try(int x, int y)
            {
                var p = new Point(Math.Clamp(x, 0, right), Math.Clamp(y, 0, bottom));
                var box = new Rectangle(p.X, p.Y, size.X, size.Y);
                int margin = Math.Min(gap, Math.Min(p.X, right - p.X)) + Math.Min(gap, Math.Min(p.Y, bottom - p.Y));
                int dx = Math.Clamp(centre.X, box.Left, box.Right) - centre.X;
                int dy = Math.Clamp(centre.Y, box.Top, box.Bottom) - centre.Y;
                var candidate = (Cost(box), -margin, -(dx * dx + dy * dy));
                if (candidate.CompareTo(score) < 0) (score, best) = (candidate, p);
            }

            // Along each window edge try the corners first, then the gaps
            // beside other panels. A narrow gutter can still take most of
            // the panel. Allow a flush fit when there is no room for padding.
            void Edges(int inset)
            {
                int left = inset, top = inset, r = right - inset, b = bottom - inset;
                Try(left, b); Try(r, b); Try(left, top); Try(r, top);
                foreach (var other in occupied)
                {
                    int x = other.Left - size.X - inset, y = other.Top - size.Y - inset;
                    Try(x, b); Try(x, top); Try(other.Right + inset, b); Try(other.Right + inset, top);
                    Try(left, y); Try(r, y); Try(left, other.Bottom + inset); Try(r, other.Bottom + inset);
                }
            }
            Edges(gap);
            Edges(0);
            // Honour a deliberate placement when it still fits the layout.
            if (saved is Point at && at.X >= 0 && at.Y >= 0 && at.X <= right && at.Y <= bottom)
            {
                var box = new Rectangle(at.X, at.Y, size.X, size.Y);
                if (!box.Intersects(focus) && Cost(box) <= score.overlap) return at;
            }
            return best;
        }
    }
}
