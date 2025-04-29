using Certes;
using Certes.Acme;
using Certes.Acme.Resource;
using Certes.Pkcs;
using System.IO;
using System.Linq;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Tasks;
using System;

public class AcmeCertManager
{
    private readonly ChallengeStore _store;
    private readonly string Domain = Environment.GetEnvironmentVariable("DOMAIN") ?? "yourdomain.com";
    private readonly string Email = Environment.GetEnvironmentVariable("EMAIL") ?? "admin@example.invalid";

    public AcmeCertManager(ChallengeStore store)
    {
        _store = store;
    }

    public async Task GetOrRenewCertificateAsync()
    {
        Console.WriteLine("Getting cert for " + Domain + "...");
        // show email and domain
        Console.WriteLine("Email: " + Email);

        var certFile = Environment.GetEnvironmentVariable("SSL_CERT_PATH") ?? "./certs/proxy.pfx";
        var certPassword = Environment.GetEnvironmentVariable("SSL_CERT_PASSWORD") ?? throw new InvalidOperationException("Set SSL_CERT_PASSWORD before issuing certificates.");
        if (File.Exists(certFile))
        {
            var certLocal = new X509Certificate2(certFile, certPassword);
            var commonName = certLocal.GetNameInfo(X509NameType.SimpleName, false);

            // show domain values
            Console.WriteLine("Domain: " + Domain);
            Console.WriteLine("Cert Domain: " + commonName);
            Console.WriteLine("Cert NotAfter: " + certLocal.NotAfter);
            Console.WriteLine("Cert NotBefore: " + certLocal.NotBefore);
            Console.WriteLine("Cert Thumbprint: " + certLocal.Thumbprint);
            Console.WriteLine("Cert Subject: " + certLocal.Subject);

            if (certLocal.NotAfter > DateTime.UtcNow.AddDays(7) && commonName == Domain)
            {
                Console.WriteLine("Cert is valid, no need to renew.");
                return;
            }
        }

        var acme = new AcmeContext(WellKnownServers.LetsEncryptV2);
        var account = await acme.NewAccount(Email, true);
        var order = await acme.NewOrder(new[] { Domain });

        var authz = (await order.Authorizations()).First();
        var http = await authz.Http();

        _store.Save(http.Token, http.KeyAuthz);

        Console.WriteLine($"Challenge: http://{Domain}/.well-known/acme-challenge/{http.Token}");

        await http.Validate();
        int count = 0;
        while ((await authz.Resource()).Status != AuthorizationStatus.Valid)
        {
            Console.WriteLine($"Waiting for challenge to be validated {count}/10...");
            await Task.Delay(2000);
            count++;
            if (count > 10)
			{
				Console.WriteLine("Challenge validation timed out, trying again in 2 minutes");
				return;
			}
        }

        Console.WriteLine("Challenge validated!");

		var certKey = KeyFactory.NewKey(KeyAlgorithm.RS256);
		var csrInfo = new CsrInfo
		{
			CommonName = Domain
		};

		var cert = await order.Generate(csrInfo, certKey);

        Console.WriteLine("Certificate generated!");

		// write an empty file called ./certs/{Domain}.ok
        var okFile = $"./certs/{Domain}.ok";
        if (!File.Exists(okFile))
		{
			File.Create(okFile).Close();
		}

		var pfx = cert.ToPfx(certKey);
        File.WriteAllBytes(certFile, pfx.Build(Domain, certPassword));

        return;
    }
}
