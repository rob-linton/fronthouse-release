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

	static async Task Main(string[] args)
	{
		_redis = await ConnectionMultiplexer.ConnectAsync("localhost");
		_db = _redis.GetDatabase();

		AnsiConsole.Clear();

		await AnsiConsole.Live(new Table()
				.AddColumn("IP")
				.AddColumn("Blocked")
				.AddColumn("Total")
				.AddColumn("Credibility")
				.Border(TableBorder.Rounded)
				.Caption("[grey]Press Ctrl+C to exit[/]")
			)
			.StartAsync(async ctx =>
			{
				while (true)
				{
					var data = await LoadConnectionData();

					var table = new Table()
						.AddColumn("IP")
						.AddColumn("Blocked")
						.AddColumn("Total")
						.AddColumn("Credibility")
						.Border(TableBorder.Rounded);

					foreach (var item in data)
					{
						table.AddRow(
							item.Ip,
							item.Blocked.ToString(),
							item.Total.ToString(),
							item.Credibility.ToString("F2"));
					}

					ctx.UpdateTarget(table);
					await Task.Delay(RefreshInterval);
				}
			});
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
