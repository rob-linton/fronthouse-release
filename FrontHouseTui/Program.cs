// Required NuGet packages:
// - Spectre.Console
// - StackExchange.Redis

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Spectre.Console;
using StackExchange.Redis;

class Program
{
	private static ConnectionMultiplexer _redis;
	private static IDatabase _db;
	private static readonly string RedisPrefix = "dev:req:";
	private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(2);

	private static readonly List<int> BlockedHistory = new();
	private static readonly List<int> GoodHistory = new();
	private static readonly List<int> TotalHistory = new();
	private static readonly int HistoryLength = 50;

	static async Task Main(string[] args)
	{
		_redis = await ConnectionMultiplexer.ConnectAsync("localhost");
		_db = _redis.GetDatabase();

		AnsiConsole.Clear();

		AnsiConsole.Write(new FigletText("Connection Stats")
			.Centered()
			.Color(Color.Blue));

		await AnsiConsole.Live(new Panel("Initializing...").Expand())
			.StartAsync(async ctx =>
			{
				while (true)
				{
					var data = await LoadConnectionData();

					int totalSum = data.Sum(x => (int)x.Total);
					int blockedSum = data.Sum(x => (int)x.Blocked);
					int goodSum = totalSum - blockedSum;

					AddHistory(BlockedHistory, blockedSum);
					AddHistory(GoodHistory, goodSum);
					AddHistory(TotalHistory, totalSum);

					var maxBarValue = Math.Max(totalSum, Math.Max(blockedSum, goodSum));

					var blockedWidth = (int)Math.Round((double)blockedSum / maxBarValue * 60);
					var goodWidth = (int)Math.Round((double)goodSum / maxBarValue * 60);
					var totalWidth = (int)Math.Round((double)totalSum / maxBarValue * 60);

					var blockedChart = new BarChart()
						.Width(blockedWidth)
						.Label("[bold red]Blocked[/]")
						.CenterLabel()
						.AddItem("", Math.Round((double)blockedSum / maxBarValue * 100), Color.Red);

					var goodChart = new BarChart()
						.Width(goodWidth)
						.Label("[bold green]Good[/]")
						.CenterLabel()
						.AddItem("", Math.Round((double)goodSum / maxBarValue * 100), Color.Green);

					var totalChart = new BarChart()
						.Width(totalWidth)
						.Label("[bold blue]Total[/]")
						.CenterLabel()
						.AddItem("", Math.Round((double)totalSum / maxBarValue * 100), Color.Blue);

					var charts = new Rows(blockedChart, goodChart, totalChart);

					var table = new Table()
						.AddColumn("[bold]IP[/]")
						.AddColumn("[bold]Blocked[/]")
						.AddColumn("[bold]Total[/]")
						.AddColumn("[bold]Credibility[/]")
						.Border(TableBorder.Rounded)
						.BorderColor(Color.Grey);

					foreach (var item in data)
					{
						table.AddRow(
							item.Ip,
							item.Blocked.ToString(),
							item.Total.ToString(),
							item.Credibility.ToString("F2"));
					}

					var layout = new Rows(
						new Panel(charts).Header("[bold yellow]Connection Overview[/]").Expand(),
						new Rule("[bold yellow]Details[/]").RuleStyle(Style.Parse("yellow")),
						new Panel(table).Expand()
					);

					ctx.UpdateTarget(layout);
					await Task.Delay(RefreshInterval);
				}
			});
	}

	private static void AddHistory(List<int> history, int value)
	{
		if (history.Count >= HistoryLength)
			history.RemoveAt(0);
		history.Add(value);
	}

	private static async Task<List<ConnectionStat>> LoadConnectionData()
	{
		var server = _redis.GetServer(_redis.GetEndPoints().First());
		var keys = server.Keys(pattern: $"{RedisPrefix}total:*").ToArray();

		var stats = new List<ConnectionStat>();

		foreach (var totalKey in keys)
		{
			string ip = totalKey.ToString().Split(':').Last();
			string blockedKey = $"{RedisPrefix}blocked:{ip}";

			var totalVal = await _db.StringGetAsync(totalKey);
			var blockedVal = await _db.StringGetAsync(blockedKey);

			if (long.TryParse(totalVal, out var total) && total > 0)
			{
				long blocked = long.TryParse(blockedVal, out var b) ? b : 0;
				double credibility = 1.0 - (double)blocked / total;
				stats.Add(new ConnectionStat { Ip = ip, Total = total, Blocked = blocked, Credibility = credibility });
			}
		}

		return stats.OrderByDescending(s => s.Total).ToList();
	}

	class ConnectionStat
	{
		public string Ip { get; set; }
		public long Total { get; set; }
		public long Blocked { get; set; }
		public double Credibility { get; set; }
	}
}
