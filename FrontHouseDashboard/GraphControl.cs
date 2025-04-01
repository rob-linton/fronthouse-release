using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace RedisGraphViewer
{
	public class GraphControl : Control
	{
		private readonly List<GraphPoint> _activePoints = new();
		private readonly Dictionary<(int x, int y), GraphPoint> _cellData = new();
		private readonly ToolTip _tooltip = new();
		private readonly Random _rand = new();

		private const int FadeInSeconds = 10;
		private const int FadeStartSeconds = 10;
		private const int TotalLifespanSeconds = 40;

		private DateTime _lastRefreshTime;
		private string _prefix = "CLIENT";

		public Func<Task<List<GraphPoint>>>? DataProvider { get; set; }

		public string Prefix
		{
			get => _prefix;
			set { _prefix = value; Invalidate(); }
		}

		public GraphControl()
		{
			DoubleBuffered = true;
			MouseMove += GraphControl_MouseMove;
			MouseClick += GraphControl_MouseClick;

			_ = Task.Run(async () =>
			{
				while (!IsDisposed)
				{
					if (IsHandleCreated)
						BeginInvoke((Action)Invalidate);
					await Task.Delay(100);
				}
			});
		}

		public void UpdateData(List<GraphPoint> newPoints)
		{
			var now = DateTime.UtcNow;

			lock (_activePoints)
			{
				_activePoints.RemoveAll(p => (now - p.Timestamp).TotalSeconds > TotalLifespanSeconds);

				foreach (var point in newPoints.OrderBy(_ => _rand.Next()))
				{
					point.Timestamp = now;
					_activePoints.Add(point);
				}

				_lastRefreshTime = now;
			}
		}

		protected override void OnPaint(PaintEventArgs e)
		{
			base.OnPaint(e);
			var g = e.Graphics;
			g.Clear(Color.Black);

			List<GraphPoint> snapshot;
			lock (_activePoints)
			{
				snapshot = _activePoints
					.Where(p => (DateTime.UtcNow - p.Timestamp).TotalSeconds < TotalLifespanSeconds)
					.ToList();
			}

			if (snapshot.Count == 0) return;

			int minMinute = 0;
			int maxMinute = 1440;
			int minuteRange = maxMinute - minMinute + 1;
			int credibilityRange = 100;

			float cellWidth = (float)Width / minuteRange;
			float cellHeight = (float)Height / credibilityRange;

			_cellData.Clear();
			var now = DateTime.UtcNow;

			double maxTotal = snapshot.Max(p => p.Total);
			if (maxTotal <= 0) maxTotal = 1;

			foreach (var point in snapshot)
			{
				double ageSeconds = (now - point.Timestamp).TotalSeconds;
				float alpha;

				if (ageSeconds < FadeInSeconds)
					alpha = (float)(ageSeconds / FadeInSeconds);
				else if (ageSeconds < FadeStartSeconds)
					alpha = 1f;
				else if (ageSeconds < TotalLifespanSeconds)
					alpha = 1f - (float)((ageSeconds - FadeStartSeconds) / (TotalLifespanSeconds - FadeStartSeconds));
				else
					continue;

				alpha = Math.Clamp(alpha, 0f, 1f);

				if (point.TotalMinutes < minMinute || point.TotalMinutes > maxMinute)
					continue;

				int x = point.TotalMinutes - minMinute;
				int yGrid = (int)(100 - point.Credibility);

				float normTotal = Math.Min(1, (float)(point.Total / maxTotal));
				float radius = 8 + normTotal * 40;

				float centerX = Width - (x * cellWidth) - (cellWidth / 2);
				float centerY = yGrid * cellHeight + (cellHeight / 2);

				using var path = new System.Drawing.Drawing2D.GraphicsPath();
				path.AddEllipse(centerX - radius, centerY - radius, radius * 2, radius * 2);
				using var brush = new System.Drawing.Drawing2D.PathGradientBrush(path)
				{
					CenterColor = Color.FromArgb((int)(alpha * 255), GetTotalColor(point.Total, maxTotal)),
					SurroundColors = new[] { Color.FromArgb(0, GetTotalColor(point.Total, maxTotal)) }
				};
				g.FillPath(brush, path);

				var cell = (x, yGrid);
				if (!_cellData.ContainsKey(cell))
					_cellData[cell] = point;
			}

			// Draw title and stats
			var lines = new List<string>
			{
				$"Prefix: {Prefix}",
				$"Active: {_activePoints.Count}",
				$"Last Refresh: {(DateTime.UtcNow - _lastRefreshTime).TotalSeconds:F1}s ago"
			};

			using var titleFont = new Font(Font.FontFamily, 10, FontStyle.Bold);
			using var titleBrush = new SolidBrush(Color.White);

			float titleY = 10;
			foreach (var line in lines)
			{
				var size = g.MeasureString(line, titleFont);
				g.DrawString(line, titleFont, titleBrush, new PointF(10, titleY));
				titleY += size.Height + 2;
			}

			// Draw close (X) button in top right
			Rectangle closeRect = new Rectangle(Width - 25, 5, 20, 20);
			using var closeFont = new Font(Font.FontFamily, 10, FontStyle.Bold);
			using var closeBrush = new SolidBrush(Color.White);
			using var borderPen = new Pen(Color.Gray);
			g.DrawRectangle(borderPen, closeRect);
			g.DrawString("X", closeFont, closeBrush, closeRect.Left + 3, closeRect.Top + 1);

			// Draw grid
			using var gridPen = new Pen(Color.FromArgb(40, Color.White));
			for (int x = 0; x <= minuteRange; x++)
			{
				float xLine = Width - (x * cellWidth);
				g.DrawLine(gridPen, xLine, 0, xLine, Height);
			}
			for (int yGridLine = 0; yGridLine <= credibilityRange; yGridLine++)
			{
				float yLine = yGridLine * cellHeight;
				g.DrawLine(gridPen, 0, yLine, Width, yLine);
			}

			// Draw axis labels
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
			for (int yLabel = 0; yLabel <= credibilityRange; yLabel += 10)
			{
				string label = (100 - yLabel).ToString();
				var size = g.MeasureString(label, axisFont);
				g.DrawString(label, axisFont, axisBrush, 0, yLabel * cellHeight - size.Height / 2);
			}

			DrawLegend(g, 10, Height - 35, 90, 10, maxTotal);
			DrawSizeLegend(g, 110, Height - 60, maxTotal);
		}

		private Color GetTotalColor(double total, double maxTotal)
		{
			double norm = Math.Min(1, total / maxTotal);
			int r = norm < 0.5 ? (int)(norm * 2 * 255) : 255;
			int g = norm < 0.5 ? 0 : (int)((norm - 0.5) * 2 * 255);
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
				float radius = 8 + normTotal * 40;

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

		private void GraphControl_MouseClick(object? sender, MouseEventArgs e)
		{
			Rectangle closeRect = new Rectangle(Width - 25, 5, 20, 20);
			if (closeRect.Contains(e.Location))
			{
				Application.Exit();
			}
		}

		private void GraphControl_MouseMove(object sender, MouseEventArgs e)
		{
			if (_cellData.Count == 0) return;

			int minMinute = 0;
			int maxMinute = 1440;
			int minuteRange = maxMinute - minMinute + 1;
			int credibilityRange = 100;

			float cellWidth = (float)Width / minuteRange;
			float cellHeight = (float)Height / credibilityRange;

			int xIndex = (int)((Width - e.X) / cellWidth);
			int yIndex = (int)(e.Y / cellHeight);

			var cell = (x: xIndex, y: yIndex);

			if (_cellData.TryGetValue(cell, out var point))
			{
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
