using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace RedisGraphViewer
{
	public class GraphControl : Control
	{
		private List<GraphPoint> _data = new();
		private List<GraphPoint> _targetData = new();
		private Dictionary<(int x, int y), GraphPoint> _cellData = new();

		private ToolTip _tooltip = new ToolTip();
		private System.Windows.Forms.Timer _animationTimer;
		private int _animationStep = 0;
		private const int MaxSteps = 10;

		public GraphControl()
		{
			DoubleBuffered = true;
			MouseMove += GraphControl_MouseMove;
		}

		public void UpdateData(List<GraphPoint> data)
		{
			_targetData = data;
			_animationStep = 0;

			if (_animationTimer == null)
			{
				_animationTimer = new System.Windows.Forms.Timer();
				_animationTimer.Interval = 30;
				_animationTimer.Tick += (s, e) =>
				{
					_animationStep++;
					if (_animationStep >= MaxSteps)
					{
						_data = new List<GraphPoint>(_targetData);
						_targetData.Clear(); // Done transitioning
						_animationTimer.Stop();
					}
					Invalidate();
				};
			}

			_animationTimer.Start();
		}

		protected override void OnPaint(PaintEventArgs e)
		{
			base.OnPaint(e);
			var g = e.Graphics;
			g.Clear(Color.Black);

			if ((_data == null || _data.Count == 0) && (_targetData == null || _targetData.Count == 0))
				return;

			int minMinute = Math.Min(
				_data.Any() ? _data.Min(p => p.TotalMinutes) : int.MaxValue,
				_targetData.Any() ? _targetData.Min(p => p.TotalMinutes) : int.MaxValue
			);
			int maxMinute = Math.Max(
				_data.Any() ? _data.Max(p => p.TotalMinutes) : 0,
				_targetData.Any() ? _targetData.Max(p => p.TotalMinutes) : 0
			);
			int minuteRange = Math.Max(1, maxMinute - minMinute + 1);
			int credibilityRange = 100;

			float cellWidth = (float)Width / minuteRange;
			float cellHeight = (float)Height / credibilityRange;

			_cellData.Clear();

			// FADE TRANSITION
			float t = Math.Min(1f, _animationStep / (float)MaxSteps);

			if (_data != null)
				DrawPoints(g, _data, 1f - t, minMinute, cellWidth, cellHeight);

			if (_targetData != null && _targetData.Count > 0)
				DrawPoints(g, _targetData, t, minMinute, cellWidth, cellHeight);

			// Draw grid lines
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

			// Axis labels
			using var axisFont = new Font(Font.FontFamily, 8);
			using var axisBrush = new SolidBrush(Color.White);

			for (int x = 0; x <= minuteRange; x += Math.Max(1, minuteRange / 10))
			{
				int totalMin = minMinute + x;
				string label = totalMin.ToString();
				var size = g.MeasureString(label, axisFont);
				float xPos = Width - ((x + 1) * cellWidth) + cellWidth / 2;
				g.DrawString(label, axisFont, axisBrush,
					xPos - size.Width / 2,
					Height - size.Height);
			}

			for (int y = 0; y <= credibilityRange; y += 10)
			{
				string label = (100 - y).ToString();
				var size = g.MeasureString(label, axisFont);
				g.DrawString(label, axisFont, axisBrush,
					0,
					y * cellHeight - size.Height / 2);
			}

			DrawLegend(g, Width - 120, Height - 30, 100, 10, MaxTotal());
			DrawSizeLegend(g, Width - 180, Height - 60, MaxTotal());
		}

		private void DrawPoints(Graphics g, List<GraphPoint> points, float alpha, int minMinute, float cellWidth, float cellHeight)
		{
			if (points == null || points.Count == 0)
				return;

			double maxTotal = points.Max(p => p.Total);
			if (maxTotal <= 0) maxTotal = 1;

			foreach (var point in points)
			{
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
		}

		private double MaxTotal()
		{
			var all = _data.Concat(_targetData);
			return all.Any() ? all.Max(p => p.Total) : 1;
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

			int minMinute = _data.Concat(_targetData).Min(p => p.TotalMinutes);
			int maxMinute = _data.Concat(_targetData).Max(p => p.TotalMinutes);
			int minuteRange = Math.Max(1, maxMinute - minMinute + 1);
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
