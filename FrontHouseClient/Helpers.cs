using System.Security.Cryptography.X509Certificates;

namespace FrontHouseClient
{
	public class Helpers
	{
		// ========== Helpers ==========

		public static void StartPeriodicConfigCheck(ILogger logger)
		{
			Task.Run(async () =>
			{
				while (true)
				{
					try
					{
						var latestConfig = await ProxyConfig.LoadFromApi(EnvHelper.Require("KEY"));
						if (CertLoader.UsingBase64Certificate() && CertLoader.NeedsReload(latestConfig))
						{
							logger.LogInformation("TLS certificate updated. Reloading...");
							CertLoader.LoadCertificate(latestConfig);
						}
					}
					catch (Exception ex)
					{
						logger.LogError(ex, "Error during periodic config check");
					}

					await Task.Delay(TimeSpan.FromMinutes(5));
				}
			});
		}

		public static class CertLoader
		{
			private static X509Certificate2? _currentCertificate;
			private static string? _currentThumbprint;
			private static string? _watchedFilePath;
			private static FileSystemWatcher? _watcher;

			public static void LoadCertificate(ProxyConfig proxyConfig)
			{
				if (proxyConfig.Tls?.CertificateBase64 is { Length: > 0 })
				{
					var certBytes = Convert.FromBase64String(proxyConfig.Tls.CertificateBase64);
					_currentCertificate = new X509Certificate2(certBytes, proxyConfig.Tls.CertificatePassword);
					StopWatchingFile();
				}
				else if (!string.IsNullOrEmpty(proxyConfig.SslCertPath))
				{
					_currentCertificate = new X509Certificate2(proxyConfig.SslCertPath, proxyConfig.SslCertPassword);
					WatchFile(proxyConfig.SslCertPath);
				}
				else
				{
					throw new InvalidOperationException("No TLS or SSL certificate configuration provided.");
				}

				_currentThumbprint = _currentCertificate.Thumbprint;
			}

			public static X509Certificate2? GetCurrentCertificate() => _currentCertificate;

			public static bool NeedsReload(ProxyConfig latestConfig)
			{
				if (latestConfig.Tls?.CertificateBase64 is { Length: > 0 })
				{
					var certBytes = Convert.FromBase64String(latestConfig.Tls.CertificateBase64);
					var tempCert = new X509Certificate2(certBytes, latestConfig.Tls.CertificatePassword);
					return tempCert.Thumbprint != _currentThumbprint;
				}
				else if (!string.IsNullOrEmpty(latestConfig.SslCertPath))
				{
					var tempCert = new X509Certificate2(latestConfig.SslCertPath, latestConfig.SslCertPassword);
					return tempCert.Thumbprint != _currentThumbprint;
				}

				return false;
			}

			public static bool UsingBase64Certificate() => _watchedFilePath == null;

			private static void WatchFile(string path)
			{
				StopWatchingFile();

				var fileInfo = new FileInfo(path);
				if (!fileInfo.Exists)
					throw new FileNotFoundException("Certificate file not found", path);

				_watchedFilePath = path;
				_watcher = new FileSystemWatcher(fileInfo.DirectoryName!, fileInfo.Name)
				{
					NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.CreationTime | NotifyFilters.Size
				};

				_watcher.Changed += (_, _) => OnCertificateFileChanged();
				_watcher.Created += (_, _) => OnCertificateFileChanged();
				_watcher.Renamed += (_, _) => OnCertificateFileChanged();
				_watcher.EnableRaisingEvents = true;
			}

			private static void StopWatchingFile()
			{
				_watcher?.Dispose();
				_watcher = null;
				_watchedFilePath = null;
			}

			private static void OnCertificateFileChanged()
			{
				try
				{
					if (_watchedFilePath == null)
						return;

					Console.WriteLine($"[CertLoader] Certificate file change detected. Reloading: {_watchedFilePath}");
					
					// Wait for the file to be fully written
					Thread.Sleep(2000); // Adjust as necessary

					var tempCert = new X509Certificate2(_watchedFilePath, EnvHelper.Require("SSL_CERT_PASSWORD"));
					_currentCertificate = tempCert;
					_currentThumbprint = tempCert.Thumbprint;
				}
				catch (Exception ex)
				{
					Console.WriteLine($"[CertLoader] Failed to reload certificate: {ex}");
				}
			}
		}
	}
}
