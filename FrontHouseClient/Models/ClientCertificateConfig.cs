using Newtonsoft.Json;
using System.Security.Cryptography.X509Certificates;

public class ClientCertificateConfig
{
	public ClientCertificateConfig()
	{
		CertPath = string.Empty;
		CertPassword = string.Empty;
	}

	public string CertPath { get; set; }
	public string CertPassword { get; set; }

	[JsonIgnore] public X509Certificate2? CachedCert;
	[JsonIgnore] private FileSystemWatcher? _watcher;

	public void StartWatcher()
	{
		if (string.IsNullOrWhiteSpace(CertPath) || !File.Exists(CertPath))
		{
			//Console.WriteLine("[mTLS] Skipping client certificate watcher — no valid cert path configured.");
			return;
		}

		var dir = Path.GetDirectoryName(CertPath);
		var file = Path.GetFileName(CertPath);

		if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(file))
		{
			Console.WriteLine("[mTLS] Skipping certificate watcher — invalid path structure.");
			return;
		}

		try
		{
			CachedCert = new X509Certificate2(CertPath, CertPassword);
			Console.WriteLine($"[mTLS] Loaded certificate: {CertPath}");
		}
		catch (Exception ex)
		{
			Console.WriteLine($"[mTLS] Failed to load certificate: {ex.Message}");
			return;
		}

		_watcher = new FileSystemWatcher(dir, file)
		{
			NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.CreationTime
		};

		_watcher.Changed += (s, e) =>
		{
			try
			{
				CachedCert = new X509Certificate2(CertPath, CertPassword);
				Console.WriteLine($"[mTLS] Reloaded certificate: {CertPath}");
			}
			catch (Exception ex)
			{
				Console.WriteLine($"[mTLS] Reload failed for {CertPath}: {ex.Message}");
			}
		};

		_watcher.EnableRaisingEvents = true;
	}

}
