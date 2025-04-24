
using Microsoft.AspNetCore.Http;
using System.Threading.Tasks;

public class AcmeHttpChallengeMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ChallengeStore _store;

    public AcmeHttpChallengeMiddleware(RequestDelegate next, ChallengeStore store)
    {
        _next = next;
        _store = store;
    }

    public async Task Invoke(HttpContext context)
    {
        var path = context.Request.Path.Value;
        if (path != null && path.StartsWith("/.well-known/acme-challenge/"))
        {
            var token = path.Split('/').Last();
            var response = _store.TryGet(token);
            if (response != null)
            {
                context.Response.ContentType = "text/plain";
                await context.Response.WriteAsync(response);
                return;
            }
        }

        await _next(context);
    }
}

public class ChallengeStore
{
    private readonly Dictionary<string, string> _tokens = new();

    public void Save(string token, string keyAuthz) => _tokens[token] = keyAuthz;

    public string? TryGet(string token) =>
        _tokens.TryGetValue(token, out var value) ? value : null;
}
