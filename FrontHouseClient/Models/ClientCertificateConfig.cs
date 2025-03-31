using System.Security.Cryptography.X509Certificates;
using Newtonsoft.Json;

public class ClientCertificateConfig
{
	public ClientCertificateConfig()
	{
		CertPath = string.Empty;
		CertPassword = string.Empty;
	}

	public string CertPath { get; set; }
	public string CertPassword { get; set; }

	[JsonIgnore] public X509Certificate2 CachedCert;
	[JsonIgnore] private FileSystemWatcher _watcher;

	public void StartWatcher()
	{
		var dir = Path.GetDirectoryName(CertPath);
		var file = Path.GetFileName(CertPath);

		if (String.IsNullOrEmpty(CertPath))
		{
			Console.WriteLine("[mTLS] No certificate path specified, skipping mTLS setup");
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
		CachedCert = new X509Certificate2(CertPath, CertPassword);
	}
}
