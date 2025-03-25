using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Hosting;
using DotNetEnv;
using Newtonsoft.Json;
using Microsoft.AspNetCore.DataProtection.KeyManagement;

var config = ProxyConfig.Load();
ProxyConfig.WatchConfig();
ProxyConfig.StartHealthChecks();
BlacklistService.InitAsync().Wait();

Host.CreateDefaultBuilder(args)
	.ConfigureWebHostDefaults(webBuilder =>
	{
		webBuilder.ConfigureKestrel(serverOptions =>
		{
			serverOptions.ListenAnyIP(80);
			if (!string.IsNullOrEmpty(config.SslCertPath))
			{
				serverOptions.ListenAnyIP(443, listenOptions =>
				{
					listenOptions.UseHttps(config.SslCertPath, config.SslCertPassword);
				});
			}
		})
		.UseStartup<Startup>();
	})
	.Build()
	.Run();
