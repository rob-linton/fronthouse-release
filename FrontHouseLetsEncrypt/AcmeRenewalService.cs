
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
        while (!stoppingToken.IsCancellationRequested)
        {
            Console.WriteLine("🔄 Checking for cert renewal...");
            await _certManager.GetOrRenewCertificateAsync();
            await Task.Delay(TimeSpan.FromHours(24), stoppingToken);
        }
    }
}
