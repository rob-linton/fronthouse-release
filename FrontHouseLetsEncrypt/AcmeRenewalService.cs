using Microsoft.Extensions.Hosting;
using System.Threading;
using System.Threading.Tasks;

public class AcmeRenewalService : BackgroundService
{
    private readonly AcmeCertManager _certManager;

    public AcmeRenewalService(AcmeCertManager certManager)
    {
        _certManager = certManager;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        string Domain = Environment.GetEnvironmentVariable("DOMAIN") ?? throw new InvalidOperationException("Set DOMAIN before issuing certificates.");
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                Console.WriteLine("LetsEncrypt: 🔄 Checking for cert renewal...");
                await _certManager.GetOrRenewCertificateAsync();

                if (File.Exists($"./certs/{Domain}.ok"))
                {
                    Console.WriteLine("LetsEncrypt: Cert is ok, no need to renew.");
                    await Task.Delay(TimeSpan.FromHours(24), stoppingToken);
                }
                else
                {
                    await Task.Delay(TimeSpan.FromMinutes(2), stoppingToken);
                }
            }
            catch (Exception ex)
			{
				Console.WriteLine($"LetsEncrypt: Error renewing certificate: {ex.Message}");
				Console.WriteLine("LetsEncrypt: Waiting 190 minutes (3 and a bit hours) to try again...");
				await Task.Delay(TimeSpan.FromMinutes(190), stoppingToken);
			}
        }
    }
}
