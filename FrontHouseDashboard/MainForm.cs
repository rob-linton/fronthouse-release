using System;
using System.IO;
using System.Windows.Forms;

namespace RedisGraphViewer
{
	public partial class MainForm : Form
	{
		private AppConfig _config;
		private RedisService _redis;
		private GraphControl _graph;
		private System.Windows.Forms.Timer _refreshTimer;
		private string _configPath;

		public MainForm(string configPath = null)
		{
			//InitializeComponent();

			_graph = new GraphControl { Dock = DockStyle.Fill };
			Controls.Add(_graph);

			_configPath = configPath ?? "config.json";
			LoadConfig();
			InitRedis();

			_refreshTimer = new System.Windows.Forms.Timer { Interval = 10000 };
			_refreshTimer.Tick += async (s, e) => await RefreshData();
			_refreshTimer.Start();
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

		private void InitializeComponent()
		{
			SuspendLayout();
			// 
			// MainForm
			// 
			BackColor = Color.Black;
			ClientSize = new Size(284, 261);
			Name = "MainForm";
			ResumeLayout(false);
		}

		private async Task RefreshData()
		{
			var data = await _redis.GetBlockRatesAsync();
			_graph.UpdateData(data);
		}
	}
}