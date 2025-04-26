
using Certes;
using Certes.Acme;
using Certes.Acme.Resource;
using Certes.Pkcs;
using System.IO;
using System.Linq;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Tasks;

public class AcmeCertManager
{
    private readonly ChallengeStore _store;
    private const string Domain = "yourdomain.com";
    private const string Email = "admin@example.invalid";

    public AcmeCertManager(ChallengeStore store)
    {
        _store = store;
    }

    public async Task<X509Certificate2> GetOrRenewCertificateAsync()
    {
        var certFile = "cert.pfx";
        if (File.Exists(certFile))
        {
            var certLocal = new X509Certificate2(certFile, "password");
            if (certLocal.NotAfter > DateTime.UtcNow.AddDays(7))
                return certLocal;
        }

        var acme = new AcmeContext(WellKnownServers.LetsEncryptV2);
        var account = await acme.NewAccount(Email, true);
        var order = await acme.NewOrder(new[] { Domain });

        var authz = (await order.Authorizations()).First();
        var http = await authz.Http();

        _store.Save(http.Token, http.KeyAuthz);

        Console.WriteLine($"Challenge: http://{Domain}/.well-known/acme-challenge/{http.Token}");

        await http.Validate();
        while ((await authz.Resource()).Status != AuthorizationStatus.Valid)
            await Task.Delay(2000);

		var certKey = KeyFactory.NewKey(KeyAlgorithm.RS256);
		var csrInfo = new CsrInfo
		{
			CommonName = Domain
		};

		var cert = await order.Generate(csrInfo, certKey);


		var pfx = cert.ToPfx(certKey);
        File.WriteAllBytes(certFile, pfx.Build(Domain, "changeit"));

        return new X509Certificate2(certFile, "changeit", X509KeyStorageFlags.Exportable);
    }
}
