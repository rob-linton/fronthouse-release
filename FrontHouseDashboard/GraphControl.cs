using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace RedisGraphViewer
{
	public class GraphControl : Control
	{
		private List<GraphPoint> _activePoints = new();
		private readonly Queue<GraphPoint> _pendingPoints = new();
		private readonly Dictionary<(int x, int y), GraphPoint> _cellData = new();
		private readonly ToolTip _tooltip = new();
		private readonly Random _rand = new();

		private const int TotalLifespanSeconds = 10;
		private const int FadeInDurationMs = 2000;
		private const int DripDurationMs = 10_000;

		private DateTime _lastRefreshTime;
		private int _lastDripCount = 0;

		private System.Windows.Forms.Timer _refreshTimer;
		private System.Windows.Forms.Timer _dripTimer;

		public GraphControl()
		{
			DoubleBuffered = true;
			MouseMove += GraphControl_MouseMove;

			_refreshTimer = new System.Windows.Forms.Timer { Interval = 1000 / 30 };
			_refreshTimer.Tick += (s, e) => Invalidate();
			_refreshTimer.Start();

			_dripTimer = new System.Windows.Forms.Timer { Interval = 100 }; // 10x per second
			_dripTimer.Tick += DripTimer_Tick;
			_dripTimer.Start();
		}

		public void UpdateData(List<GraphPoint> newPoints)
		{
			_pendingPoints.Clear();
			_lastRefreshTime = DateTime.UtcNow;
			_lastDripCount = newPoints.Count;

			foreach (var point in newPoints.OrderBy(_ => _rand.Next()))
			{
				_pendingPoints.Enqueue(point);
			}
		}

		private void DripTimer_Tick(object sender, EventArgs e)
		{
			if (_pendingPoints.Count == 0 || _lastDripCount == 0) return;

			var elapsed = DateTime.UtcNow - _lastRefreshTime;
			if (elapsed.TotalMilliseconds >= DripDurationMs)
			{
				_pendingPoints.Clear();
				return;
			}

			int dripRate = Math.Max(1, _lastDripCount / (DripDurationMs / _dripTimer.Interval));

			for (int i = 0; i < dripRate && _pendingPoints.Count > 0; i++)
			{
				var point = _pendingPoints.Dequeue();
				point.Timestamp = DateTime.UtcNow;
				_activePoints.Add(point);
			}
		}

		protected override void OnPaint(PaintEventArgs e)
		{
			base.OnPaint(e);
			var g = e.Graphics;
			g.Clear(Color.Black);

			if (_activePoints == null || _activePoints.Count == 0)
				return;

			int minMinute = 0;
			int maxMinute = 1440;
			int minuteRange = maxMinute - minMinute + 1;
			int credibilityRange = 100;

			float cellWidth = (float)Width / minuteRange;
			float cellHeight = (float)Height / credibilityRange;

			_cellData.Clear();
			var now = DateTime.UtcNow;

			_activePoints = _activePoints
				.Where(p => (now - p.Timestamp).TotalSeconds < TotalLifespanSeconds)
				.ToList();

			if (_activePoints.Count == 0) return;

			double maxTotal = _activePoints.Max(p => p.Total);
			if (maxTotal <= 0) maxTotal = 1;

			foreach (var point in _activePoints)
			{
				double ageMs = (now - point.Timestamp).TotalMilliseconds;
				float alpha = 1f;

				if (ageMs < FadeInDurationMs)
				{
					alpha = (float)(ageMs / FadeInDurationMs);
				}
				else if (ageMs > TotalLifespanSeconds * 1000)
				{
					continue; // expired
				}
				else
				{
					float fadeOutStart = FadeInDurationMs;
					float fadeOutEnd = TotalLifespanSeconds * 1000;
					alpha = 1f - (float)((ageMs - fadeOutStart) / (fadeOutEnd - fadeOutStart));
				}

				alpha = Math.Max(0, Math.Min(1, alpha));

				if (point.TotalMinutes < minMinute || point.TotalMinutes > maxMinute)
					continue;

				int x = point.TotalMinutes - minMinute;
				int y = (int)(100 - point.Credibility);

				float normTotal = Math.Min(1, (float)(point.Total / maxTotal));
				float radius = 4 + (float)(normTotal * 20);

				float centerX = Width - (x * cellWidth) - (cellWidth / 2);
				float centerY = y * cellHeight + (cellHeight / 2);

				using var path = new System.Drawing.Drawing2D.GraphicsPath();
				path.AddEllipse(centerX - radius, centerY - radius, radius * 2, radius * 2);
				using var brush = new System.Drawing.Drawing2D.PathGradientBrush(path)
				{
					CenterColor = Color.FromArgb((int)(alpha * 255), GetTotalColor(point.Total, maxTotal)),
					SurroundColors = new[] { Color.FromArgb(0, GetTotalColor(point.Total, maxTotal)) }
				};
				g.FillPath(brush, path);

				var cell = (x, y);
				if (!_cellData.ContainsKey(cell))
					_cellData[cell] = point;
			}

			// Grid lines
			using var gridPen = new Pen(Color.FromArgb(40, Color.White));
			for (int x = 0; x <= minuteRange; x++)
			{
				float xLine = Width - (x * cellWidth);
				g.DrawLine(gridPen, xLine, 0, xLine, Height);
			}
			for (int y = 0; y <= credibilityRange; y++)
			{
				float yLine = y * cellHeight;
				g.DrawLine(gridPen, 0, yLine, Width, yLine);
			}

			// Axis
			using var axisFont = new Font(Font.FontFamily, 8);
			using var axisBrush = new SolidBrush(Color.White);
			for (int x = 0; x <= minuteRange; x += 120)
			{
				int totalMin = minMinute + x;
				string label = $"{totalMin}m";
				var size = g.MeasureString(label, axisFont);
				float xPos = Width - ((x + 1) * cellWidth) + cellWidth / 2;
				g.DrawString(label, axisFont, axisBrush, xPos - size.Width / 2, Height - size.Height);
			}
			for (int y = 0; y <= credibilityRange; y += 10)
			{
				string label = (100 - y).ToString();
				var size = g.MeasureString(label, axisFont);
				g.DrawString(label, axisFont, axisBrush, 0, y * cellHeight - size.Height / 2);
			}

			DrawLegend(g, Width - 120, Height - 30, 100, 10, maxTotal);
			DrawSizeLegend(g, Width - 180, Height - 60, maxTotal);
		}

		private Color GetTotalColor(double total, double maxTotal)
		{
			if (maxTotal == 0) return Color.Black;
			double norm = Math.Min(1, total / maxTotal);

			int r, g;
			if (norm < 0.5)
			{
				r = (int)(norm * 2 * 255);
				g = 0;
			}
			else
			{
				r = 255;
				g = (int)((norm - 0.5) * 2 * 255);
			}
			return Color.FromArgb(r, g, 0);
		}

		private void DrawLegend(Graphics g, int x, int y, int width, int height, double maxTotal)
		{
			for (int i = 0; i < width; i++)
			{
				double value = (double)i / width * maxTotal;
				using var b = new SolidBrush(GetTotalColor(value, maxTotal));
				g.FillRectangle(b, x + i, y, 1, height);
			}

			using var f = new Font(Font.FontFamily, 7);
			using var bText = new SolidBrush(Color.LightGray);
			g.DrawString("Low", f, bText, x, y + height);
			g.DrawString("High", f, bText, x + width - 25, y + height);
			g.DrawRectangle(Pens.Gray, x, y, width, height);
		}

		private void DrawSizeLegend(Graphics g, int x, int y, double maxTotal)
		{
			float[] testTotals = { 10, (float)maxTotal / 2, (float)maxTotal };
			string[] labels = { "Low", "Medium", "High" };

			for (int i = 0; i < testTotals.Length; i++)
			{
				float normTotal = Math.Min(1, (float)(testTotals[i] / maxTotal));
				float radius = 4 + (float)(normTotal * 20);

				float cx = x + i * 50 + 20;
				float cy = y + 10;

				using var path = new System.Drawing.Drawing2D.GraphicsPath();
				path.AddEllipse(cx - radius, cy - radius, radius * 2, radius * 2);
				using var b = new System.Drawing.Drawing2D.PathGradientBrush(path)
				{
					CenterColor = Color.White,
					SurroundColors = new[] { Color.FromArgb(0, Color.White) }
				};
				g.FillPath(b, path);

				using var f = new Font(Font.FontFamily, 7);
				using var textBrush = new SolidBrush(Color.LightGray);
				var textSize = g.MeasureString(labels[i], f);
				g.DrawString(labels[i], f, textBrush, cx - textSize.Width / 2, cy + radius + 2);
			}
		}

		private void GraphControl_MouseMove(object sender, MouseEventArgs e)
		{
			if (_cellData == null || _cellData.Count == 0) return;

			int minMinute = 0;
			int maxMinute = 1440;
			int minuteRange = maxMinute - minMinute + 1;
			int credibilityRange = 100;

			float cellWidth = (float)Width / minuteRange;
			float cellHeight = (float)Height / credibilityRange;

			int xIndex = (int)((Width - e.X) / cellWidth);
			int yIndex = (int)(e.Y / cellHeight);

			var cell = (x: xIndex, y: yIndex);

			if (_cellData.ContainsKey(cell))
			{
				var point = _cellData[cell];
				string text = $"Minutes: {point.TotalMinutes}\nCredibility: {point.Credibility:F1}%\nTotal: {point.Total:F0}\nBlocked: {point.Blocked:F0}";
				_tooltip.Show(text, this, e.Location.X + 10, e.Location.Y + 10, 2000);
			}
			else
			{
				_tooltip.Hide(this);
			}
		}
	}
}
