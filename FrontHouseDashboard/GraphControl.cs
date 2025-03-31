using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace RedisGraphViewer
{
    public class GraphControl : Control
    {
        private Dictionary<DateTime, double> _data = new();

        public void UpdateData(Dictionary<DateTime, double> data)
        {
            _data = data;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            g.Clear(Color.White);

            if (_data.Count == 0) return;

            var now = DateTime.UtcNow;
            var points = _data
                .Where(kv => (now - kv.Key).TotalMinutes <= 60)
                .OrderBy(kv => kv.Key)
                .Select(kv =>
                {
                    float x = Width * (float)((now - kv.Key).TotalMinutes / 60.0);
                    float y = Height * (1f - (float)(kv.Value / 100.0));
                    return new PointF(Width - x, y);
                }).ToArray();

            if (points.Length > 1)
                g.DrawLines(Pens.Red, points);
        }
    }
}