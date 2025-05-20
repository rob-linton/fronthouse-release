// Required NuGet packages:
// - Spectre.Console
// - StackExchange.Redis

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Spectre.Console;
using StackExchange.Redis;
using FrontHouse.Common;
using System.IO;
using Spectre.Console.Rendering;
using System.Text;
using DotNetEnv;

class Program
{
	private static IConnectionMultiplexer _redis = null!;
	private static IDatabase _db = null!;
	private static string RedisPrefix = "";
	private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(2);

	private static readonly List<int> BlockedHistory = new();
	private static readonly List<int> GoodHistory = new();
	private static readonly List<int> TotalHistory = new();
	private static int HistoryLength = 50;

	static async Task Main(string[] args)
	{
		string envFilePath = ".env";
		string? redisConnectionString = null;
		string? redisPrefix = null;
		
		// Load from .env if it exists
		if (File.Exists(envFilePath))
		{
			Env.Load(envFilePath);
		}

		// Try to get from loaded env or system environment
		redisConnectionString ??= Environment.GetEnvironmentVariable("REDIS_CONNECTION");
		redisPrefix ??= Environment.GetEnvironmentVariable("KEY");

		// Apply default if still not set
		redisConnectionString ??= "redis://localhost:6379";

		if (string.IsNullOrEmpty(redisPrefix))
		{
			Console.WriteLine("Usage: FrontHouseTui <RedisConnectionString> <RedisPrefix>");
			return;
		}


		_redis = RedisConnectionFactory.GetConnection(redisConnectionString);
		_db = _redis.GetDatabase();

		AnsiConsole.Background = Color.Black;
		AnsiConsole.Clear();

		AnsiConsole.Write(new FigletText("Front House")
			.Centered()
			.Color(Color.Blue));

		char[] sortOptions = { 's', 'b', 'c', 'S', 'B', 'C' }; // Change 't' to 's'
		int sortIndex = 0;
		char sortKey = 's'; // Default sorting by total
		bool autoRefresh = true; // Automatic refresh is on by default
		int refreshDelay = 2; // Default refresh delay in seconds
		bool showLineChart = false;

		int dataPageIndex = 0; // <-- Add this for paging
		int dataPageSize = 10; // <-- Will be set dynamically

		await AnsiConsole.Live(new Panel("Initializing...").Expand())
			.StartAsync(async ctx =>
			{
				List<ConnectionStat> currentData = await LoadConnectionData(redisPrefix);
				int elapsedMilliseconds = 0;

				while (true)
				{
					if (Console.KeyAvailable)
					{
						var key = Console.ReadKey(intercept: true).KeyChar;
						if (key == 's')
						{
							sortIndex = (sortIndex + 1) % sortOptions.Length;
							sortKey = sortOptions[sortIndex];
							showLineChart = false; // Switch back to table view
						}
						else if (key == 'c')
						{
							showLineChart = !showLineChart; // Toggle chart view
						}
						else if (char.IsDigit(key))
						{
							int delay = key - '0';
							if (delay == 0)
							{
								autoRefresh = false; // Turn off auto-refresh
							}
							else
							{
								autoRefresh = true;
								refreshDelay = delay; // Set new refresh delay
							}
						}
						else if (key == 'q')
						{
							return; // Exit the application
						}
						// --- Paging controls ---
						else if (key == 'n')
						{
							dataPageIndex++; // Next page
						}
						else if (key == 'p')
						{
							dataPageIndex = Math.Max(0, dataPageIndex - 1); // Previous page
						}
					}

					int totalSum = currentData.Sum(x => (int)x.Total);
					int blockedSum = currentData.Sum(x => (int)x.Blocked);
					int goodSum = totalSum - blockedSum;

					if (autoRefresh && elapsedMilliseconds >= refreshDelay * 1000)
					{
						

						AddHistory(BlockedHistory, blockedSum);
						AddHistory(GoodHistory, goodSum);
						AddHistory(TotalHistory, totalSum);

						//currentData = LoadDummyData();
						currentData = await LoadConnectionData(redisPrefix);

						// Apply sorting immediately after data load
						if (sortKey == 'b')
						{
							currentData = currentData.OrderByDescending(x => x.Blocked).ToList();
						}
						else if (sortKey == 'c')
						{
							currentData = currentData.OrderByDescending(x => x.Credibility).ToList();
						}
						else if (sortKey == 'B')
						{
							currentData = currentData.OrderBy(x => x.Blocked).ThenBy(x => string.IsNullOrEmpty(x.Ip)).ToList();
						}
						else if (sortKey == 'C')
						{
							currentData = currentData.OrderBy(x => x.Credibility).ThenBy(x => string.IsNullOrEmpty(x.Ip)).ToList();
						}
						else if (sortKey == 's')
						{
							currentData = currentData.OrderByDescending(x => x.Total).ToList();
						}
						else if (sortKey == 'S')
						{
							currentData = currentData.OrderBy(x => x.Total).ThenBy(x => string.IsNullOrEmpty(x.Ip)).ToList(); // Reversed sorting by total, blank rows at the end
						}
						elapsedMilliseconds = 0; // Reset elapsed time after data load
					}

					var maxBarValue = Math.Max(totalSum, Math.Max(blockedSum, goodSum));

					int consoleWidth = AnsiConsole.Console.Profile.Width;
					int consoleHeight = AnsiConsole.Console.Profile.Height;
					var containerWidth = consoleWidth - 2; // Adjust for padding
					
					containerWidth = Math.Max(containerWidth, 1);

					var blockedWidth = (int)Math.Round((double)blockedSum / maxBarValue * containerWidth);
					var goodWidth = (int)Math.Round((double)goodSum / maxBarValue * containerWidth);
					var totalWidth = (int)Math.Round((double)totalSum / maxBarValue * containerWidth);

					var breakdownChart = new BreakdownChart()
						.Width((int)containerWidth)
						.AddItem("Good", goodSum, Color.Green)
						.AddItem("Blocked", blockedSum, Color.Red);

					var connectionOverviewPanel = new Panel(breakdownChart)
						.Header("[bold yellow]Connection Overview[/]")
						.Expand();

					var sortOrderText = sortKey switch
					{
						'b' => "Sorting by: Blocked Connections",
						'c' => "Sorting by: Credibility",
						'B' => "Sorting by: Blocked Connections (Reversed)",
						'C' => "Sorting by: Credibility (Reversed)",
						's' => "Sorting by: Total Connections",
						'S' => "Sorting by: Total Connections (Reversed)",
						_ => "Sorting by: Total Connections"
					};
					var refreshStatus = autoRefresh ? $"Auto Refresh: {refreshDelay} sec" : "Auto Refresh: Off";
					string version = VersionInfo.Version;
					var footerContent = new Markup($"[bold yellow on black]{sortOrderText} | {refreshStatus} | Press 's' to toggle sort, '1-9' to set refresh delay, '0' to turn off refresh, 'c' to toggle chart, 'q' to quit | Version: {version}[/]");
					var footerPanel = new Panel(footerContent)
						.BorderColor(Color.White)
						.Expand();

					if (showLineChart)
					{
						int headerFooterHeight = consoleWidth > 120 ? 1 : 2; // Use different header/footer height based on width
																			 // get the termina width and height

						int width = AnsiConsole.Console.Profile.Width - 2;
						int height = AnsiConsole.Console.Profile.Height - headerFooterHeight; 

						
						int canvasWidth = Math.Max(0, consoleWidth - 2); // Full width minus padding
						int canvasHeight = Math.Max(0, consoleHeight - headerFooterHeight);
						canvasWidth = Math.Min(canvasWidth, width); // Ensure canvas width does not exceed specified width
						canvasHeight = Math.Min(canvasHeight, height); // Ensure canvas height does not exceed specified height

						var lineChartCanvas = GenerateLineChartCanvas(GoodHistory, BlockedHistory, TotalHistory, canvasWidth, canvasHeight);
						var lineChartPanel = new Panel(lineChartCanvas)
							.Header("[bold yellow]Line Chart[/]")
							.Expand();

						var layout = new Columns(connectionOverviewPanel, lineChartPanel);

						var fullLayout = new Rows(
							layout,
							footerPanel
						);

						ctx.UpdateTarget(fullLayout);
					}
					else
					{
						// Determine sort symbol
						string sortSymbol = sortKey switch
						{
							'b' => "↓",
							'c' => "↓",
							'B' => "↑",
							'C' => "↑",
							's' => "↓",
							'S' => "↑",
							_ => "↓"
						};

						// Update table headers with sort symbol, ensuring proper markup
						var table = new Table()
							.AddColumn($"[bold]IP[/]")
							.AddColumn($"[bold]Total{((sortKey == 's' || sortKey == 'S') ? " " + sortSymbol : "")}[/]")
							.AddColumn($"[bold]Blocked{((sortKey == 'b' || sortKey == 'B') ? " " + sortSymbol : "")}[/]")
							.AddColumn($"[bold]Credibility{((sortKey == 'c' || sortKey == 'C') ? " " + sortSymbol : "")}[/]")
							.Border(TableBorder.Rounded)
							.BorderColor(Color.Grey)
							.Expand();

						int headerFooterHeight = consoleWidth > 120 ? 20 : 20; // Use different header/footer height based on width
						
						int maxRows = Math.Max(0, AnsiConsole.Console.Profile.Height - headerFooterHeight); // Calculate available rows

						if (currentData.Count < maxRows)
						{
							for (int ii = currentData.Count; ii < maxRows; ii++)
							{
								currentData.Add(new ConnectionStat { Ip = "", Blocked = 0, Total = 0, Credibility = 0 });
							}
						}

						int i = 0;
						foreach (var item in currentData)
						{
							/*
							table.AddRow(
								item.Ip,
								item.Ip == "" ? "" : item.Total.ToString(),
								item.Ip == "" ? "" : item.Blocked.ToString(),
								item.Ip == "" ? "" : item.Credibility.ToString("F2")
							);
							*/

							table.AddRow(
								item.Ip,
								item.Ip == "" ? "" : "*",
								item.Ip == "" ? "" : "*",
								item.Ip == "" ? "" : "*"
							);

							if (i == maxRows - 1) // Adjust for zero-based index
								break;
							i++;
						}

						int colWidth = Math.Max(0, (int)(AnsiConsole.Console.Profile.Width - 74)); // Calculate column width
						
						var dataKeys = _redis.GetServer(_redis.GetEndPoints().First())
							.Keys(pattern: $"{RedisPrefix}*", pageSize: 1000)
							.Where(key => !key.ToString().StartsWith($"{RedisPrefix}:req"))
							.OrderBy(key => IpToLong(key.ToString().Split(':').Last()))
							.ToArray();

						// --- Calculate available rows for paging based on actual console height and layout ---
						int totalHeight = AnsiConsole.Console.Profile.Height;
						int headerHeight = 10; // FigletText and padding (adjust as needed)
						int footerHeight = 3; // Footer panel and padding (adjust as needed)
						int availableHeight = totalHeight - headerHeight - footerHeight;

						int tableOverhead = 3; // Table header and borders
						dataPageSize = Math.Max(1, availableHeight - tableOverhead);

						int totalPages = (dataKeys.Length + dataPageSize - 1) / dataPageSize; // Correct calculation

						// Clamp dataPageIndex to valid range
						if (totalPages == 0) dataPageIndex = 0;
						else if (dataPageIndex > totalPages - 1) dataPageIndex = 0;

						var pagedKeys = dataKeys
							.Skip(dataPageIndex * dataPageSize)
							.Take(dataPageSize)
							.ToArray();

						var dataTable = new Table()
							.AddColumn(new TableColumn("[bold]Key[/]").Width(colWidth))
							.AddColumn("[bold]Value[/]")
							.Border(TableBorder.Rounded)
							.BorderColor(Color.Grey)
							.Expand();

						if (pagedKeys.Length == 0)
						{
							dataTable.AddRow("[grey]No data[/]", "");
						}
						else
						{
							foreach (var key in pagedKeys)
							{
								try
								{
									var value = await _db.StringGetAsync(key);
									dataTable.AddRow(key.ToString(), value.ToString());
								}
								catch { }
							}
						}

						// --- Add paging footer if needed ---
						if (totalPages > 1)
						{
							dataTable.AddRow(
								$"[grey]Page {dataPageIndex + 1} of {totalPages} (n: next, p: prev)[/]",
								""
							);
						}

						var dataPanel = new Panel(dataTable)
							.Header("[bold yellow]Data[/]")
							.Expand();

						// --- Filter details panel to only show IPs on the current data page ---
/*						
						var pagedIps = pagedKeys
							.Select(key => key.ToString().Split(':').Last())
							.ToHashSet();

						var filteredData = currentData
							.Where(stat => pagedIps.Contains(stat.Ip))
							.ToList();
*/
						var rightPanel = new Panel(BuildDetailsTable(currentData, sortKey, sortSymbol, dataPageSize - 4))
							.Header("[bold yellow]Details[/]");

						var bottomLayout = new Columns(dataPanel, rightPanel); // Use natural layout behavior to manage panel sizes

						var layout = new Columns(connectionOverviewPanel);

						var fullLayout = new Rows(
							layout,
							bottomLayout, // Add the new bottom layout
							footerPanel
						);

						ctx.UpdateTarget(fullLayout);
					}

					await Task.Delay(500);
					elapsedMilliseconds += 500;
				}
			});
	}

	private static void AddHistory(List<int> history, int value)
	{
		// historyLength = width of the terminal
		HistoryLength = Math.Max(1, AnsiConsole.Console.Profile.Width - 2); // Adjust for padding

		if (history.Count >= HistoryLength)
			history.RemoveAt(0);
		history.Add(value);
	}

	private static async Task<List<ConnectionStat>> LoadConnectionData(string redisPrefix)
	{
		var server = _redis.GetServer(_redis.GetEndPoints().First());
		var keys = server.Keys(pattern: $"{redisPrefix}:req:total:*").ToArray();

		var stats = new List<ConnectionStat>();

		foreach (var totalKey in keys)
		{
			string ip = totalKey.ToString().Split(':').Last();
			string blockedKey = $"{redisPrefix}:req:blocked:{ip}";

			var totalVal = await _db.StringGetAsync(totalKey);

			// Set blocked to 0 if the value is null or not a valid number
			long blocked = 0;
			try
			{
				var blockedVal = await _db.StringGetAsync(blockedKey);
				if (!blockedVal.IsNullOrEmpty && long.TryParse(blockedVal, out var b))
					blocked = b;
			}
			catch { }

			if (long.TryParse(totalVal, out var total) && total > 0)
			{
				double credibility = Math.Round((1.0 - (double)blocked / total) * 100, 0);
				stats.Add(new ConnectionStat { Ip = ip, Total = total, Blocked = blocked, Credibility = credibility });
			}
		}
		return stats;
		//return stats.OrderByDescending(s => s.Total).ToList();
	}

	private static List<ConnectionStat> LoadDummyData(string dummy)
	{
		var random = new Random();
		var dummyData = new List<ConnectionStat>();

		for (int i = 0; i < 10; i++)
		{
			var total = random.Next(1, 1000);
			var blocked = random.Next(0, total);
			var credibility = Math.Round((1.0 - (double)blocked / total) * 100, 0);

			dummyData.Add(new ConnectionStat
			{
				Ip = $"192.168.1.{i}",
				Total = total,
				Blocked = blocked,
				Credibility = credibility
			});
		}

		return dummyData;
	}

	private static Canvas GenerateLineChartCanvas(List<int> goodHistory, List<int> blockedHistory, List<int> totalHistory, int consoleWidth, int consoleHeight)
	{
		// Define header/footer height based on console width
		int headerFooterHeight = consoleWidth > 120 ? 15 : 16; // Use different header/footer height based on width

		// Calculate canvas dimensions
		int canvasWidth = Math.Max(0, consoleWidth - 2); // Full width minus padding
		int canvasHeight = Math.Max(0, consoleHeight - headerFooterHeight);

		// Create the canvas with the calculated dimensions
		var canvas = new Canvas(canvasWidth, canvasHeight);
		canvas.Scale = false;
		canvas.PixelWidth = 1;

		var max = Math.Max(goodHistory.Max(), Math.Max(blockedHistory.Max(), totalHistory.Max()));

		if (max == 0) return canvas; // Avoid division by zero


		// Plot Good History
		for (int i = 0; i < goodHistory.Count && i < canvasWidth; i++)
		{
			int y = canvasHeight - 1 - (int)((double)goodHistory[i] / max * (canvasHeight - 1));
			canvas.SetPixel(i, y, Color.Green);
		}

		// Plot Blocked History
		for (int i = 0; i < blockedHistory.Count && i < canvasWidth; i++)
		{
			int y = canvasHeight - 1 - (int)((double)blockedHistory[i] / max * (canvasHeight - 1));
			canvas.SetPixel(i, y, Color.Red);
		}

		// Plot Total History
		for (int i = 0; i < totalHistory.Count && i < canvasWidth; i++)
		{
			int y = canvasHeight - 1 - (int)((double)totalHistory[i] / max * (canvasHeight - 1));
			canvas.SetPixel(i, y, Color.Blue);
		}

		return canvas;
	}

	static long IpToLong(string ip)
	{
		var parts = ip.Split('.');
		if (parts.Length != 4) return 0;
		return parts.Select(byte.Parse).Aggregate(0L, (acc, b) => (acc << 8) + b);
	}

	class ConnectionStat
	{
		public string Ip { get; set; } = string.Empty;
		public long Total { get; set; }
		public long Blocked { get; set; }
		public double Credibility { get; set; }
	}

	// Helper to build the details table for the right panel
	private static Table BuildDetailsTable(List<ConnectionStat> data, char sortKey, string sortSymbol, int dataPageSize)
	{
		var table = new Table()
			.AddColumn("[bold]IP[/]")
			.AddColumn($"[bold]Total{((sortKey == 's' || sortKey == 'S') ? " " + sortSymbol : "")}[/]")
			.AddColumn($"[bold]Blocked{((sortKey == 'b' || sortKey == 'B') ? " " + sortSymbol : "")}[/]")
			.AddColumn($"[bold]Credibility{((sortKey == 'c' || sortKey == 'C') ? " " + sortSymbol : "")}[/]")
			.Border(TableBorder.Rounded)
			.BorderColor(Color.Grey)
			.Expand();

		int i = 0;
		foreach (var item in data)
		{
			table.AddRow(
				item.Ip,
				item.Ip == "" ? "" : item.Total.ToString(),
				item.Ip == "" ? "" : item.Blocked.ToString(),
				item.Ip == "" ? "" : item.Credibility.ToString("F2")
			);
			
			if (i >= dataPageSize) // Limit to the number of rows per page
				break;

			i++;
		}
		return table;
	}
}
