using System;
using Client.Main.Controls.UI.Ornate;
using Microsoft.Xna.Framework;

namespace Client.Main.Controls.UI.Common
{
    /// <summary>Track a vertical swipe from inside a list until release, even beyond its edges.</summary>
    internal sealed class RowDragScroll
    {
        private int _originY;
        private bool _tracking;
        private bool _dragged;

        // True also on the release frame, so finishing a scroll can never activate a row.
        public bool Update(in OrnatePointer pointer, bool canStart, int rowHeight, out int rows)
        {
            rows = 0;
            if (pointer.Pressed)
            {
                _tracking = canStart;
                _dragged = false;
                _originY = pointer.Position.Y;
            }
            if (!_tracking) return false;

            int delta = _originY - pointer.Position.Y;
            if (Math.Abs(delta) >= 8) _dragged = true;
            if (_dragged)
            {
                rows = (int)MathF.Round(delta / (float)rowHeight);
                _originY -= rows * rowHeight;
            }
            if (!pointer.Down) _tracking = false;
            return _dragged;
        }
    }
}
