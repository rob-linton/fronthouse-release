using System;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;


namespace RedisGraphViewer
{
	public partial class MainForm : Form
	{
		private AppConfig _config = null!;
		private RedisService _redis = null!;
		private readonly GraphControl _graph;
		private System.Threading.Timer _refreshTimer = null!;

		private string _configPath = string.Empty;

		public MainForm(string? configPath = null)
		{
			_graph = new GraphControl { Dock = DockStyle.Fill };
			Controls.Add(_graph);

			_configPath = configPath ?? "config.json";
			LoadConfig();
			InitRedis();
			_graph.Prefix = _config.Prefix;

			// Optional: immediate refresh on startup
			_ = RefreshData();

			StartAutoRefresh();

			InitializeComponent();
		}

		public void StartAutoRefresh(int intervalMs = 10000)
		{
			_refreshTimer?.Dispose();

			_refreshTimer = new System.Threading.Timer(_ =>
			{
				_ = Task.Run(async () =>
				{
					try
					{
						await RefreshData();
					}
					catch (Exception ex)
					{
						Console.WriteLine($"RefreshData error: {ex.Message}");
					}
				});
			}, null, 0, intervalMs);
		}

		private void LoadConfig()
		{
			if (File.Exists(_configPath))
			{
				_config = AppConfig.Load(_configPath);
			}
			else
			{
				string conn = Prompt.Show("Enter Redis Connection String:");
				string prefix = Prompt.Show("Enter Prefix:", "CLIENT");
				_config = new AppConfig { RedisConnection = conn, Prefix = prefix };
				_config.Save(_configPath);
			}
		}

		private void InitRedis()
		{
			_redis = new RedisService(_config.RedisConnection, _config.Prefix);
		}

		private async Task RefreshData()
		{
			var data = await _redis.GetBlockRatesAsync();
			_graph.UpdateData(data);
		}

		private void InitializeComponent()
		{
			SuspendLayout();
			// 
			// MainForm
			// 
			BackColor = Color.Black;
			ClientSize = new Size(800, 600);
			//FormBorderStyle = FormBorderStyle.None;
			Name = "MainForm";
			Text = "fronthouse.example.invalid";
			WindowState = FormWindowState.Maximized;
			ResumeLayout(false);
		}
	}
}
