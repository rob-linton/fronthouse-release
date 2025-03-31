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
		var dir = Path.GetDirectoryName(CertPath);
		var file = Path.GetFileName(CertPath);

		if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(file))
			throw new InvalidOperationException("Invalid certificate path for watcher.");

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

		// Initial load
		CachedCert = new X509Certificate2(CertPath, CertPassword);
	}
}
