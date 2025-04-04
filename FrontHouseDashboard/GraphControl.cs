using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Drawing.Drawing2D;

namespace RedisGraphViewer
{
	public class GraphControl : Control
	{
		private readonly List<GraphPoint> _activePoints = new();
		private readonly List<GraphPoint> _activePointsNew = new();
		private readonly Dictionary<(int x, int y), GraphPoint> _cellData = new();
		private readonly CustomToolTip _tooltip = new();
		private readonly Random _rand = new();

		private const int FadeInSeconds = 2;
		private const int FadeStartSeconds = 10;
		private const int TotalLifespanSeconds = 40;
		private new const int Padding = 10;
		private const int RightExtraPadding = 100;
		private const int MaxPointRadius = 48;  // 8 base + 40 max additional

		private DateTime _lastRefreshTime;
		private string _prefix = "CLIENT";

		private string? _currentTooltipText = null;
		private Point _lastTooltipLocation;

		public Func<Task<List<GraphPoint>>>? DataProvider { get; set; }

		public string Prefix
		{
			get => _prefix;
			set { _prefix = value; Invalidate(); }
		}

		public DateTime LastRefreshTime => _lastRefreshTime;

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
			_activePointsNew.Clear();
			_activePointsNew.AddRange(newPoints);

			var now = DateTime.UtcNow;

			lock (_activePoints)
			{
				_activePoints.RemoveAll(p => (now - p.Timestamp).TotalSeconds > TotalLifespanSeconds);

				foreach (var point in newPoints)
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

			// Adjust usable area to account for maximum point size
			float usableWidth = Width - (Padding * 2) - RightExtraPadding;
			float usableHeight = Height - (Padding * 2);

			// Calculate drawing area that allows points to overlap padding
			float drawingStartX = Padding + MaxPointRadius;
			float drawingStartY = Padding + MaxPointRadius;
			float drawingWidth = usableWidth - (MaxPointRadius * 2);
			float drawingHeight = usableHeight - (MaxPointRadius * 2);

			List<GraphPoint> snapshot;
			lock (_activePoints)
			{
				snapshot = _activePoints
					.Where(p => (DateTime.UtcNow - p.Timestamp).TotalSeconds < TotalLifespanSeconds)
					.ToList();
			}

			// Draw the basic grid and axes even if there's no data
			int minMinute = 0;
			int maxMinute = 1440;
			int minuteRange = maxMinute - minMinute + 1;
			int credibilityRange = 100;

			float cellWidth = drawingWidth / minuteRange;
			float cellHeight = drawingHeight / credibilityRange;

			// Draw empty state message if no data
			if (snapshot.Count == 0)
			{
				DrawEmptyState(g);
				DrawGrid(g, minuteRange, credibilityRange, cellWidth, cellHeight, drawingStartX, drawingStartY, drawingWidth, drawingHeight);
				DrawAxes(g, minuteRange, credibilityRange, cellWidth, cellHeight, drawingStartX, drawingStartY);
				DrawTitle(g);
				DrawVerticalCredibilityLegend(g);
				return;
			}

			_cellData.Clear();
			var now = DateTime.UtcNow;

			double maxTotal = snapshot.Count > 0 ? snapshot.Max(p => p.Total) : 1;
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

				// Calculate point center position allowing overlap into padding
				float centerX = drawingStartX + (x * cellWidth) + (cellWidth / 2);
				float centerY = drawingStartY + yGrid * cellHeight + (cellHeight / 2);

				using var path = new System.Drawing.Drawing2D.GraphicsPath();
				path.AddEllipse(centerX - radius, centerY - radius, radius * 2, radius * 2);

				Color coreColor = GetBlockedColor(point);
				
				using var brush = new System.Drawing.Drawing2D.PathGradientBrush(path)
				{
					CenterColor = Color.FromArgb((int)(alpha * 255), coreColor),
					SurroundColors = new[] { Color.FromArgb(0, coreColor) }
				};
				g.FillPath(brush, path);
				
				var cell = (x, yGrid);
				if (!_cellData.ContainsKey(cell))
					_cellData[cell] = point;
			}

			DrawTitle(g);
			DrawGrid(g, minuteRange, credibilityRange, cellWidth, cellHeight, drawingStartX, drawingStartY, drawingWidth, drawingHeight);
			DrawAxes(g, minuteRange, credibilityRange, cellWidth, cellHeight, drawingStartX, drawingStartY);
			DrawVerticalCredibilityLegend(g);
		}
		private void DrawTitle(Graphics g)
		{
			var titleLines = new List<string>
			{
				$"Prefix: {Prefix}",
				$"Active Points: {_activePointsNew.Count}",
				$"Last Refresh: {_lastRefreshTime.ToLocalTime():HH:mm:ss}"
			};

			using var titleFont = new Font(Font.FontFamily, 10);
			using var titleBrush = new SolidBrush(Color.White);
			
			float y = Padding + MaxPointRadius;  // Start inside padding area
			float x = Padding + MaxPointRadius;  // Start inside padding area
			float lineHeight = titleFont.GetHeight() + 4;

			foreach (var line in titleLines)
			{
				g.DrawString(line, titleFont, titleBrush, x, y);
				y += lineHeight;
			}

			// Draw close button in top right corner with "[ ]" symbol
			var closeButtonRect = new Rectangle(Width - Padding - 20, Padding, 20, 20);
			using var buttonPen = new Pen(Color.White, 1);
			
			// Draw the outer square brackets
			g.DrawRectangle(buttonPen, 
				closeButtonRect.X + 4, 
				closeButtonRect.Y + 4, 
				12, 12);
			
			// Draw the inner square (smaller)
			g.DrawRectangle(buttonPen, 
				closeButtonRect.X + 7, 
				closeButtonRect.Y + 7, 
				6, 6);
		}

		private void DrawGrid(Graphics g, int minuteRange, int credibilityRange, float cellWidth, float cellHeight, 
			float startX, float startY, float width, float height)
		{
			using var gridPen = new Pen(Color.FromArgb(40, Color.White));
			
			// Draw vertical grid lines
			for (int x = 0; x <= minuteRange; x++)
			{
				float xLine = startX + (x * cellWidth);
				g.DrawLine(gridPen, xLine, startY, xLine, startY + height);
			}
			
			// Draw horizontal grid lines
			for (int yGridLine = 0; yGridLine <= credibilityRange; yGridLine++)
			{
				float yLine = startY + yGridLine * cellHeight;
				g.DrawLine(gridPen, startX, yLine, startX + width, yLine);
			}
		}

		private void DrawAxes(Graphics g, int minuteRange, int credibilityRange, float cellWidth, float cellHeight,
			float startX, float startY)
		{
			using var axisFont = new Font(Font.FontFamily, 8);
			using var axisTitleFont = new Font(Font.FontFamily, 9, FontStyle.Bold);
			using var axisBrush = new SolidBrush(Color.White);

			// Draw minute labels
			for (int x = 0; x <= minuteRange; x += 120)
			{
				int totalMin = minuteRange - x;
				string label = $"{totalMin}m";
				var size = g.MeasureString(label, axisFont);
				float xPos = startX + (x * cellWidth) + cellWidth / 2;
				float yPos = Height - (Padding + MaxPointRadius) - size.Height;
				g.DrawString(label, axisFont, axisBrush, xPos - size.Width / 2, yPos);
			}

			// Draw credibility labels
			for (int yLabel = 0; yLabel <= credibilityRange; yLabel += 10)
			{
				string label = (100 - yLabel).ToString();
				var size = g.MeasureString(label, axisFont);
				float xPos = Padding + MaxPointRadius - size.Width - 5;
				float yPos = startY + yLabel * cellHeight - size.Height / 2;
				g.DrawString(label, axisFont, axisBrush, xPos, yPos);
			}

			// Draw X axis title
			string xTitle = "Connection Age (minutes)";
			var xTitleSize = g.MeasureString(xTitle, axisTitleFont);
			g.DrawString(xTitle, axisTitleFont, axisBrush,
				(Width - RightExtraPadding) / 2 - xTitleSize.Width / 2,  // Centered horizontally
				Height - (Padding + 10));  // 10px from bottom padding

			// Draw Y axis title
			var state = g.Save();
			g.TranslateTransform(Padding, Height / 2);
			g.RotateTransform(-90);
			string yTitle = "Connection Credibility (%)";
			var yTitleSize = g.MeasureString(yTitle, axisTitleFont);
			g.DrawString(yTitle, axisTitleFont, axisBrush,
				-yTitleSize.Width / 2,  // Center vertically
				0);  // At left edge
			g.Restore(state);
		}

		private void DrawLegend(Graphics g, int x, int y, int width, int height)
		{
			using var redBrush = new SolidBrush(Color.Red);
			using var greenBrush = new SolidBrush(Color.Green);
			g.FillRectangle(greenBrush, x, y, width / 2, height);
			g.FillRectangle(redBrush, x + width / 2, y, width / 2, height);
			using var f = new Font(Font.FontFamily, 7);
			using var bText = new SolidBrush(Color.LightGray);
			g.DrawString("Allowed", f, bText, x, y + height);
			g.DrawString("Blocked", f, bText, x + width / 2 - 10, y + height);
			g.DrawRectangle(Pens.Gray, x, y, width, height);
		}

		private void DrawSizeLegend(Graphics g, int x, int y, double maxTotal)
		{
			float[] testTotals = { 10, (float)maxTotal / 2, (float)maxTotal };
			string[] labels = { "Low", "Medium", "High" };

			for (int i = 0; i < testTotals.Length; i++)
			{
				float radius = 8 + 40;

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
		private void DrawVerticalCredibilityLegend(Graphics g)
		{
			int legendHeight = Height - (Padding + MaxPointRadius) * 2;  // Adjust for padding
			int sectionRed = (int)(legendHeight * 0.2);
			int sectionOrange = (int)(legendHeight * 0.3);
			int sectionGreen = legendHeight - sectionRed - sectionOrange;

			int x = Width - Padding - 60;
			int width = 10;

			int yGreen = Padding + MaxPointRadius;  // Start after padding
			int yOrange = yGreen + sectionGreen;
			int yRed = yOrange + sectionOrange;

			// Draw green section (top)
			using var greenBrush = new SolidBrush(Color.Green);
			g.FillRectangle(greenBrush, x, yGreen, width, sectionGreen);
			DrawLegendLabel(g, "good", x + 26, yGreen, width, sectionGreen);

			// Orange section
			using var orangeBrush = new SolidBrush(Color.Orange);
			g.FillRectangle(orangeBrush, x, yOrange, width, sectionOrange);
			DrawLegendLabel(g, "suspect", x + 32, yOrange, width, sectionOrange);

			// Red section (bottom)
			using var redBrush = new SolidBrush(Color.Red);
			g.FillRectangle(redBrush, x, yRed, width, sectionRed);
			DrawLegendLabel(g, "blocked", x + 32, yRed, width, sectionRed);

			// Divider lines
			using var dividerPen = new Pen(Color.White);
			float lineStartX = Padding + MaxPointRadius;  // Start after padding
			g.DrawLine(dividerPen, lineStartX, yGreen, x + 5 + width, yGreen);                    // Top
			g.DrawLine(dividerPen, lineStartX, yOrange, x + 5 + width, yOrange);                  // Between green & orange
			g.DrawLine(dividerPen, lineStartX, yRed, x + 5 + width, yRed);                        // Between orange & red
			g.DrawLine(dividerPen, lineStartX, yRed + sectionRed, x + 5 + width, yRed + sectionRed); // Bottom
		}

		private void DrawLegendLabel(Graphics g, string text, int x, int y, int width, int height)
		{
			using var f = new Font(Font.FontFamily, 10);
			using var textBrush = new SolidBrush(Color.White);
			var size = g.MeasureString(text, f);
			g.DrawString(text, f, textBrush,
				x + (width - size.Width) / 2,
				y + (height - size.Height) / 2);
		}

		private void GraphControl_MouseClick(object? sender, MouseEventArgs e)
		{
			// Match the close button position from DrawTitle
			Rectangle closeRect = new Rectangle(
				Width - Padding - 20, 
				Padding, 
				20, 20);

			if (closeRect.Contains(e.Location))
			{
				var activeForm = MainForm.ActiveForm;
				if (activeForm == null) return;  // Guard against null ActiveForm

				if (activeForm.FormBorderStyle == FormBorderStyle.None)
				{
					activeForm.FormBorderStyle = FormBorderStyle.Sizable;
				}
				else
				{
					activeForm.FormBorderStyle = FormBorderStyle.None;
					activeForm.WindowState = FormWindowState.Maximized;
				}
			}
		}

		private void GraphControl_MouseMove(object? sender, MouseEventArgs e)
		{
			if (_cellData.Count == 0) return;

			int minMinute = 0;
			int maxMinute = 1440;
			int minuteRange = maxMinute - minMinute + 1;
			int credibilityRange = 100;

			float usableWidth = Width - (Padding * 2) - RightExtraPadding;
			float usableHeight = Height - (Padding * 2);

			float drawingStartX = Padding + MaxPointRadius;
			float drawingStartY = Padding + MaxPointRadius;
			float drawingWidth = usableWidth - (MaxPointRadius * 2);
			float drawingHeight = usableHeight - (MaxPointRadius * 2);

			float cellWidth = drawingWidth / minuteRange;
			float cellHeight = drawingHeight / credibilityRange;

			int xIndex = (int)((e.X - drawingStartX) / cellWidth);
			int yIndex = (int)((e.Y - drawingStartY) / cellHeight);

			string? newTooltipText = null;

			for (int dx = -2; dx <= 2; dx++)
			{
				for (int dy = -2; dy <= 2; dy++)
				{
					var cell = (x: xIndex + dx, y: yIndex + dy);
					if (_cellData.TryGetValue(cell, out var point))
					{
						newTooltipText = $"IP: {point.IpAddress}\n" +
										$"Minutes: {point.TotalMinutes}\n" +
										$"Credibility: {point.Credibility:F1}%\n" +
										$"Total: {point.Total:F0}\n" +
										$"Blocked: {point.Blocked:F0}";
						break;
					}
				}
				if (newTooltipText != null) break;
			}

			// Only update tooltip if text changed or mouse moved significantly
			if (newTooltipText != null)
			{
				if (newTooltipText != _currentTooltipText || 
					Math.Abs(e.Location.X - _lastTooltipLocation.X) > 5 || 
					Math.Abs(e.Location.Y - _lastTooltipLocation.Y) > 5)
				{
					_tooltip.Show(newTooltipText, this, e.Location.X + 10, e.Location.Y + 10, 10000);
					_currentTooltipText = newTooltipText;
					_lastTooltipLocation = e.Location;
				}
			}
			else if (_currentTooltipText != null)
			{
				_tooltip.Hide(this);
				_currentTooltipText = null;
			}
		}

		private Color GetBlockedColor(GraphPoint point)
		{
			// Since we use (100 - credibility) for Y position:
			// Credibility 100% = Good (Green)
			// Credibility 50-80% = Suspect (Orange)
			// Credibility 0-50% = Blocked (Red)
			
			double credibility = 100.0 - point.Credibility;  // Convert to match the graph's Y scale
			
			if (credibility >= 80)
			{
				return Color.Red;
			}
			else if (credibility >= 50)
			{
				return Color.Orange;
			}
			else
			{
				return Color.Green;
			}
		}

		private void DrawEmptyState(Graphics g)
		{
			string message = "No data available";
			using var font = new Font(Font.FontFamily, 14, FontStyle.Bold);
			using var brush = new SolidBrush(Color.FromArgb(128, Color.White));
			
			var size = g.MeasureString(message, font);
			float x = (Width - size.Width) / 2;
			float y = (Height - size.Height) / 2;
			
			g.DrawString(message, font, brush, x, y);
		}

		private class CustomToolTip : ToolTip
		{
			public CustomToolTip()
			{
				this.OwnerDraw = true;
				this.BackColor = Color.FromArgb(40, 40, 40);
				this.ForeColor = Color.White;
				this.Draw += CustomToolTip_Draw;
				this.Popup += CustomToolTip_Popup;
			}

			private void CustomToolTip_Popup(object? sender, PopupEventArgs e)
			{
				if (e == null) return;
				e.ToolTipSize = new Size(200, 110);
			}

			private void CustomToolTip_Draw(object? sender, DrawToolTipEventArgs e)
			{
				if (e == null || e.Graphics == null) return;

				// Draw background with rounded corners
				using (var path = CreateRoundedRectangle(e.Bounds, 6))
				{
					using (var brush = new SolidBrush(Color.FromArgb(40, 40, 40)))
					{
						e.Graphics.FillPath(brush, path);
					}
					using (var pen = new Pen(Color.FromArgb(70, 70, 70)))
					{
						e.Graphics.DrawPath(pen, path);
					}
				}

				// Split the tooltip text into lines
				if (string.IsNullOrEmpty(e.ToolTipText)) return;
				
				var lines = e.ToolTipText.Split('\n');
				using var font = new Font("Segoe UI", 9f);
				using var boldFont = new Font("Segoe UI", 9f, FontStyle.Bold);
				var padding = 8;
				var y = e.Bounds.Y + padding;

				foreach (var line in lines)
				{
					var parts = line.Split(':');
					if (parts.Length == 2)
					{
						// Draw label
						e.Graphics.DrawString(
							parts[0] + ":", 
							boldFont, 
							Brushes.LightGray, 
							e.Bounds.X + padding, 
							y
						);

						// Draw value
						e.Graphics.DrawString(
							parts[1],
							font,
							Brushes.White,
							e.Bounds.X + 80,
							y
						);
					}
					y += 20;
				}
			}

			private GraphicsPath CreateRoundedRectangle(Rectangle bounds, int radius)
			{
				var path = new GraphicsPath();
				var diameter = radius * 2;
				var size = new Size(diameter, diameter);
				var arc = new Rectangle(bounds.Location, size);

				// Top left arc
				path.AddArc(arc, 180, 90);

				// Top right arc
				arc.X = bounds.Right - diameter;
				path.AddArc(arc, 270, 90);

				// Bottom right arc
				arc.Y = bounds.Bottom - diameter;
				path.AddArc(arc, 0, 90);

				// Bottom left arc
				arc.X = bounds.Left;
				path.AddArc(arc, 90, 90);

				path.CloseFigure();
				return path;
			}
		}
	}
}
